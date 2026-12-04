#include "clan-page-data.hpp"

#include "mission.hpp"
#include "net-protocol.hpp"
#include "daemon-rpc.hpp"
#include "net-account.hpp"
#include "log.hpp"
#include "engine/exe_side.hpp"
#include "net/online/clan-state.hpp"

#include <windows.h>

#include <cstdio>
#include <cstring>

namespace net::clan::page {

    namespace {

        constexpr uint8_t kOpReq  = static_cast<uint8_t>(NetDaemonOp::kClanPageReq);
        constexpr uint8_t kOpRep  = static_cast<uint8_t>(NetDaemonOp::kClanPageRep);
        constexpr int     kCap    = 65536;    // ext Cl13Ask's capability byte = 1
        constexpr int     kConnMs = 2500;
        constexpr int     kIoMs   = 3500;
        constexpr int     kReplyMs = 4000;
        constexpr uint64_t kFlagMs = 5000;    // ext re-checks its sidecars every 5 s

        constexpr const char* kSeenFile = "t2r-clan13-seen.txt";

        struct Runtime {
            Data data;
            int  ver[8]{};
            std::uint64_t okAt[8]{};
            std::uint64_t nextAsk = 0;        // one ordinary request at a time
            uint8_t lang = 0;
            long seenJid = 0;
            int  seenDay = 0;
            int  week = 0;                    // section 6's journal week
            Seen seenBase;                    // last value read from / written to disk
            bool seenLoaded = false;

            int tab = -1;                     // -1 = the mod's legacy six-section cycle

            // section 5 / cl13_net_tick's xs_* latch
            int  statsDay = -1;               // 0 = no stats wanted
            bool statsOpen = false;
            bool statsPost = false;           // POST-MATCH SCOREBOARD retry rule
            bool statsGot = true;
            bool statsWait = false;
            int  statsTries = 0;
            std::uint64_t statsT0 = 0;        // xs_t0 (post-match 25 s window)
            std::uint64_t statsNext = 0;      // xs_next
            bool postLatched = false;         // the day from clan-state was latched

            // section 7 / clanend's roll call (ce_enter + ce_ui): reuse ex[6..7]
            // (the seen day slot). First ask at page open, then 600 ms apart
            // while t < 2.6 s, at most four asks, stopping on the first reply.
            bool rollOpen = false;
            int  rollAsks = 0;
            int  rollVer = 0;                 // version seen when the page opened
            std::uint64_t rollAt = 0;
            std::uint64_t rollNext = 0;

            std::uint64_t flagsAt = 0;
            SidecarFlags flags;
        } g;

        bool Ask(int section, char* text, int cap)
        {
            sockaddr_in a{};
            if (!net::daemon::Addr(&a) || !net::account::HaveToken())
                return false;
            const char* tok = net::account::Token();
            if (std::strlen(tok) != 64)
                return false;

            // The ext reuses the "seen raid day" slot for section 5 and the
            // journal week for section 6; no new wire fields are invented.
            const int day = section == 5 ? (g.statsDay < 0 ? 0 : g.statsDay)
                          : section == 6 ? g.week : g.seenDay;
            uint8_t ex[9];
            ex[0] = g.lang;
            ex[1] = static_cast<uint8_t>(section);
            ex[2] = static_cast<uint8_t>(g.seenJid);
            ex[3] = static_cast<uint8_t>(g.seenJid >> 8);
            ex[4] = static_cast<uint8_t>(g.seenJid >> 16);
            ex[5] = static_cast<uint8_t>(g.seenJid >> 24);
            ex[6] = static_cast<uint8_t>(day);
            ex[7] = static_cast<uint8_t>(day >> 8);
            ex[8] = 1;                       // 64 KB reply capability
            uint8_t frame[128];
            const int len = 1 + 64 + static_cast<int>(sizeof ex);
            frame[0] = static_cast<uint8_t>(len);
            frame[1] = static_cast<uint8_t>(len >> 8);
            frame[2] = kOpReq;
            std::memcpy(frame + 3, tok, 64);
            std::memcpy(frame + 3 + 64, ex, sizeof ex);

            static char buf[kCap];
            int sent = 0;
            const int got = net::daemon::Rpc(a, frame, len + 2, buf, sizeof buf,
                                             kConnMs, kIoMs, kReplyMs, &sent);
            if (got < 3)
                return false;
            const int fl = static_cast<uint8_t>(buf[0]) + (static_cast<uint8_t>(buf[1]) << 8);
            if (fl < 1 || fl + 2 > got || static_cast<uint8_t>(buf[2]) != kOpRep)
                return false;
            const int ntext = fl - 1;
            if (ntext < 0 || ntext >= cap)
                return false;
            std::memcpy(text, buf + 3, static_cast<size_t>(ntext));
            text[ntext] = 0;
            return true;
        }

        void RefreshSidecars(std::uint64_t now)
        {
            if (g.flagsAt && now - g.flagsAt < kFlagMs)
                return;
            g.flagsAt = now;

            // All five flags are existence checks through exe_side's cached
            // probe; none of them opens, deletes or rewrites a tuning sidecar.
            // t2r-clan-test.txt is the ext's dev-only screenshot switch and is
            // deliberately NOT read here (no native page to switch).
            g.flags.pageOff      = engine::exe_side::Exists("t2r-no-clan13.txt");
            g.flags.portraitsOff = engine::exe_side::Exists("t2r-no-clan-portraits.txt");
            g.flags.flickerOld   = engine::exe_side::Exists("t2r-clan13-flicker-old.txt");
            g.flags.msOld        = engine::exe_side::Exists("t2r-clan-ms-old.txt");
        }

        void LoadSeen()
        {
            if (g.seenLoaded) return;
            g.seenLoaded = true;
            if (!engine::exe_side::Exists(kSeenFile)) return;
            FILE* f = engine::exe_side::Open(kSeenFile, "r");
            if (!f) return;
            char line[64] = {};
            if (std::fgets(line, sizeof line, f)) {
                Seen parsed;
                if (SeenParse(line, parsed)) {
                    g.seenBase = parsed;
                    g.seenJid = parsed.jid;
                    g.seenDay = parsed.day;
                }
            }
            std::fclose(f);
        }

        StatsProgress CurrentStats()
        {
            StatsProgress p;
            p.got = g.statsGot;
            p.wait = g.statsWait;
            p.tries = g.statsTries;
            p.next = g.statsNext;
            return p;
        }

        void ApplyStats(StatsProgress& p)
        {
            g.statsGot = p.got;
            g.statsWait = p.wait;
            g.statsTries = p.tries;
            g.statsNext = p.next;
        }

        // The section-5 reply day check of cl13_net_tick: the asked day or an
        // older daemon's 0 is accepted; a different day is re-asked at once.
        void CheckStatsReply(std::uint64_t now)
        {
            StatsProgress p = CurrentStats();
            AcceptStatsReply(g.statsDay, g.data.xday, g.data.xn, g.statsPost,
                             now, g.statsT0, p);
            ApplyStats(p);
        }

        // Send one 0xB6/0xB7 section and fold the reply into the snapshot.
        // The RPC is synchronous, so unlike the ext's worker/version pair the
        // section-5 day check can run on this reply directly.
        bool DoAsk(int section, std::uint64_t now)
        {
            static char text[kCap];
            if (!Ask(section, text, sizeof text))
                return false;
            if (section == C13_NR) {
                // Roll call: an empty text is an empty (but settled) roll.
                ParseRollCall(g.data, text);
            } else if (Parse(g.data, section, text) < 0)
                return false;
            if (section == 5 && g.statsOpen && g.statsWait)
                CheckStatsReply(now);
            ++g.ver[section];
            g.okAt[section] = now;
            net::daemon::MarkAlive();
            return true;
        }

        void LatchPostDay()
        {
            // PostAskDay() is the pure clan-state helper; ClampAskDay keeps the
            // request inside the journal's 1..84 days. The `won` / `map` inputs
            // are latched by net::clan::NotePostResult(), not guessed here.
            if (g.postLatched || !net::clan::PostPending()) return;
            NoteStatsDay(ClampAskDay(net::clan::PostAskDay()));
            g.statsPost = true;
            g.postLatched = true;
        }

        int Pick(std::uint64_t now)
        {
            int order[6], n = 0;
            if (g.tab >= 0) {
                n = AskOrder(g.tab, order, 6);
            } else {
                for (int k = 0; k < 6; ++k) {
                    const int s = kLegacyOrder[k];
                    // With a stats latch, section 5 belongs to the verification
                    // path below, not to the legacy six-section cycle.
                    if (g.statsOpen && s == 5) continue;
                    order[n++] = s;
                }
            }
            return NextSection(order, n, g.data.have, g.okAt, nullptr, now);
        }

    } // namespace

    void Reset()
    {
        // The only native "leaving the page" edge is the existing reset call.
        // Save before clearing the snapshot so the NEW markers survive it; a
        // future page owner may call SaveSeen() at its own close edge.
        SaveSeen();
        g = Runtime{};
        g.statsDay = -1;
        g.tab = -1;
    }

    void Tick()
    {
        const std::uint64_t now = GetTickCount64();
        RefreshSidecars(now);
        LoadSeen();
        if (g.flags.pageOff)
            return;                          // ext t2r-no-clan13.txt disables the page
        LatchPostDay();

        // xs_wait times out after 3000 ms even when no reply arrived.
        if (g.statsWait && now >= g.statsNext)
            g.statsWait = false;

        bool sent = false;
        // The stats path follows xs_next / the 2500 ms post retry, not the
        // ordinary sections' backoff (a mismatched reply is re-asked at once).
        if (g.statsOpen && now >= g.statsNext) {
            StatsProgress p = CurrentStats();
            // There is no native equivalent of the ext's g_loc_probed gate;
            // the pure core keeps that input for a future page owner. Only one
            // stats request is issued per Tick; g.nextAsk gates the ordinary
            // sections so the two paths cannot overlap.
            const StatsAction act = StatsAskAction(true, p, false, true, now);
            if (act == StatsAction::GiveUp) {
                // The ext's 4-try give-up leaves an empty section-5 reply: the
                // scoreboard must see a settled, empty list rather than keep
                // showing LOADING... until its watchdog fires.
                g.data.have[5] = 1;
                g.data.xday = 0;
                g.data.xn = 0;
                p.got = true;
                p.wait = false;
                g.nextAsk = now + AskBackoff(true);
                ApplyStats(p);
                TO1_LOG("clan13: match stats of day %d: no answer after %d tries",
                        g.statsDay, kStatsMaxTries);
            } else if (act == StatsAction::Ask) {
                g.statsWait = true;          // xs_wait is set before the send
                ++g.statsTries;
                g.statsNext = StatsWaitDeadline(now);
                g.nextAsk = g.statsNext;
                if (DoAsk(5, now)) {         // a reply can override statsNext
                    sent = true;
                    TO1_LOG("clan13: asked match stats of day %d (try %d)",
                            g.statsDay, g.statsTries);
                } else {
                    g.statsWait = false;     // ext leaves xs_wait unset on send failure
                    g.statsNext = now + kFirstAskMs;
                    g.nextAsk = g.statsNext;
                }
            }
        }

        // The clan-end page needs the roll call early. It asks immediately on
        // entry, retries at 600 ms while the art has not reached 2.6 s, and
        // stops on the first reply (the owner watches Version(7)).
        if (!sent && g.rollOpen && g.ver[C13_NR] == g.rollVer
            && now - g.rollAt < kRollCallWindowMs && g.rollAsks < kRollCallMaxAsks
            && now >= g.rollNext) {
            ++g.rollAsks;
            g.rollNext = now + kRollCallRetryMs + 1;
            if (DoAsk(C13_NR, now)) {
                sent = true;
                TO1_LOG("clan13: asked roll call of day %d (try %d)",
                        g.seenDay, g.rollAsks);
            } else {
                TO1_LOG("clan13: roll call ask failed (try %d)", g.rollAsks);
            }
            g.nextAsk = g.rollNext;      // one request at a time
        }

        if (!sent && now >= g.nextAsk) {
            const int sec = Pick(now);
            if (sec && !DoAsk(sec, now))
                g.nextAsk = now + kFirstAskMs;
            else if (sec)
                g.nextAsk = now + AskBackoff(g.data.have[sec] != 0);
        }
    }

    const Data& Snapshot() { return g.data; }
    bool Have(int section) { return section >= 1 && section <= C13_NR && g.data.have[section] != 0; }
    int  Version(int section) { return section >= 1 && section <= C13_NR ? g.ver[section] : 0; }
    bool Busy()
    {
        const uint64_t now = GetTickCount64();
        return now < g.nextAsk || (g.statsWait && now < g.statsNext)
            || (g.rollOpen && now < g.rollNext);
    }
    bool StatsDone()
    {
        return g.statsOpen && g.statsPost && g.statsGot && !g.statsWait
            && g.data.have[5] && g.data.xn == 0;
    }

    void SetTab(int tab)
    {
        // 0..4 selects the ext order; anything else restores the legacy cycle.
        const int next = tab >= 0 && tab < C13_NTAB ? tab : -1;
        if (next != g.tab) {
            g.tab = next;
            g.nextAsk = 0;                   // ask the newly focused sections now
            TO1_LOG("clan13: native asker tab %d", next);
        }
    }

    int Tab() { return g.tab; }

    void NoteStatsDay(int day)
    {
        g.statsDay = day;
        g.statsOpen = day > 0;           // 0 = no stats wanted (old daemon / no list)
        g.statsPost = false;
        g.statsGot = !g.statsOpen;
        g.statsWait = false;
        g.statsTries = 0;
        g.statsT0 = GetTickCount64();
        g.statsNext = g.statsT0;
        if (day < 0) g.postLatched = false;
    }

    void NoteJournalWeek(int week){ g.week = week; }

    void NoteRollCall(bool open)
    {
        const std::uint64_t now = GetTickCount64();
        if (!open) {
            g.rollOpen = false;
            return;
        }
        g.rollOpen = true;
        g.rollAt = now;
        g.rollNext = now;           // the first ask goes out on the next Tick
        g.rollAsks = 0;
        g.rollVer = g.ver[C13_NR];
        g.data.roll = RollCall{};   // ce_enter() drops the previous page's faces
        g.data.have[C13_NR] = 0;
        g.nextAsk = 0;
    }

    bool RollCallOpen() { return g.rollOpen; }

    int  MissionRunningCount() { return net::clan::mission::RunningMissionCount(); }
    bool MissionPickDue()      { return net::clan::mission::PickDue(); }
    bool MissionPickLocked(int rows, bool chosen)
    {
        return net::clan::mission::PickLocked(rows, chosen);
    }
    bool MissionHaveMeta()     { return net::clan::mission::HaveMeta(); }

    namespace {

        // One bounded [u16 len][op][64B token][payload] daemon exchange for the
        // mission ops; `sent` reports the request went out even if the reply was
        // lost. Fails closed without daemon address / a 64-byte token.
        bool MissionRpc(uint8_t op, const uint8_t* payload, int plen,
                        uint8_t expectedReply, char* reply, int cap, bool* sent)
        {
            sockaddr_in a{};
            if (!net::daemon::Addr(&a) || !net::account::HaveToken())
                return false;
            const char* tok = net::account::Token();
            if (!tok || std::strlen(tok) != 64 || plen < 0)
                return false;
            constexpr int kTokenLen = 64;
            uint8_t frame[192];
            const int wire = 1 + kTokenLen + plen;   // op + token + payload
            frame[0] = static_cast<uint8_t>(wire);
            frame[1] = static_cast<uint8_t>(wire >> 8);
            frame[2] = op;
            std::memcpy(frame + 3, tok, kTokenLen);
            if (plen > 0)
                std::memcpy(frame + 3 + kTokenLen, payload, static_cast<size_t>(plen));
            const int sendLen = wire + 2;            // + u16 length prefix
            char buf[4096];
            int sentRaw = 0;
            const int got = net::daemon::Rpc(a, frame, sendLen, buf, sizeof buf,
                                             kConnMs, kIoMs, kReplyMs, &sentRaw);
            if (sent) *sent = sentRaw != 0;
            if (got < 3 || !sentRaw) return false;
            const int len = static_cast<uint8_t>(buf[0])
                + (static_cast<uint8_t>(buf[1]) << 8);
            if (len < 1 || len + 2 > got) return false;
            if (static_cast<uint8_t>(buf[2]) != expectedReply) return false;
            const int ntext = len - 1;
            if (!reply || cap < 1 || ntext < 0 || ntext >= cap) return false;
            std::memcpy(reply, buf + 3, static_cast<size_t>(ntext));
            reply[ntext] = 0;
            net::daemon::MarkAlive();
            return true;
        }

    } // namespace

    bool PollMissionMeta()
    {
        char text[4096];
        bool sent = false;
        const uint8_t kOpMetaRead  = static_cast<uint8_t>(NetDaemonOp::kMetaRead);
        const uint8_t kOpMetaReply = static_cast<uint8_t>(NetDaemonOp::kMetaReply);
        if (!MissionRpc(kOpMetaRead, nullptr, 0, kOpMetaReply, text, sizeof text, &sent))
            return false;
        net::ui::mfnr::core::Meta meta;
        if (!net::ui::mfnr::core::ParseMeta(meta, text)) return false;
        net::clan::mission::NoteMeta(meta);
        return true;
    }

    bool SendMissionPick(int id)
    {
        if (id <= 0 || id >= net::ui::mfnr::core::kMisN) return false;
        const uint8_t idByte = static_cast<uint8_t>(id);
        const uint8_t kOpPick    = static_cast<uint8_t>(NetDaemonOp::kMissionPick);
        const uint8_t kOpMetaRep = static_cast<uint8_t>(NetDaemonOp::kMetaReply);
        char text[4096];
        bool sent = false;
        // The server answers with meta; a lost reply is not re-sent here. The
        // caller retries after 6 s (ext cl13_pick_send / ms_tries).
        MissionRpc(kOpPick, &idByte, 1, kOpMetaRep, text, sizeof text, &sent);
        return sent;
    }

    void NoteSeen(long journalId, int day) { g.seenJid = journalId; g.seenDay = day; }
    void SetLang(uint8_t lang)   { g.lang = lang ? 1 : 0; }

    void SaveSeen()
    {
        if (!g.seenLoaded) return;           // never opened the sidecar: do not create it
        const Seen cur = FoldSeen(g.data, Seen{g.seenJid, g.seenDay});
        if (SeenEqual(cur, g.seenBase)) return;
        FILE* f = engine::exe_side::Open(kSeenFile, "w");
        if (!f) return;
        char line[64];
        FormatSeen(line, sizeof line, cur);
        std::fputs(line, f);
        std::fclose(f);
        g.seenBase = cur;
        g.seenJid = cur.jid;
        g.seenDay = cur.day;
    }

    void NoteScoreboardClosed()
    {
        if (!g.statsOpen && !g.statsPost)
            return;
        SaveSeen();
        g.statsOpen = false;
        g.statsPost = false;
        g.statsWait = false;
        // Keep the day latch CLOSED: PostPending() stays true until the supply
        // counter closes, and an open latch would re-arm the 0xB6 ask on the
        // next Tick. A new report clears it through NoteStatsDay(-1).
        g.postLatched = true;
    }

    SidecarFlags Flags() { return g.flags; }

} // namespace net::clan::page
