#pragma once

// Pure core of tools/ext/clanperk.h: the daemon's 0xE1 "pk=" perk tail, the
// spawn help rules, the report labels and the card / gear-up wording. No engine
// calls, no Windows: mod/tests/clanperk_core_test.cpp builds this standalone.
// The native owner (clanperk.cpp) supplies inventory, widgets, sound and time.

#include <cctype>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace net::clan::perk::core {

    constexpr int kN = 5;   // clan_perks.PERKS order = the wire category 1..5
    enum Kind { kMedkit = 0, kClip, kParts, kStamina, kBleed };

    struct Perk {
        int cat = 0, cap = 0, female = 0, look = 0, role = 0;
        char name[24]{};
        char pic[24]{};
    };
    struct State {
        int n = 0;         // number of granted entries
        int streak = 0;    // ext pks: the clan's loss streak, clamped 0..9
        Perk p[kN];        // p[cat - 1]; cat 0 = not granted
    };

    constexpr int kCapMax[kN] = { 2, 3, 2, 1, 2 };

    // "pk=3 pkc0=1 pkn0=2 pkg0=1 pkl0=1 pkr0=3 ... pkm0=Lila_B" anywhere in
    // the state text. An old daemon sends none; unknown tokens are skipped.
    inline void ParseTail(const char* t, State& o)
    {
        o = State{};
        if (!t) return;
        int cat[kN] = {}, cap[kN] = {}, fem[kN] = {}, look[kN] = {}, role[kN] = {};
        int cnt = 0, streak = 0;
        char nm[kN][24]{}, pc[kN][24]{};
        while (*t) {
            while (*t == ' ') ++t;
            const char* e = t;
            while (*e && *e != ' ') ++e;
            const std::size_t len = static_cast<std::size_t>(e - t);
            if (len > 0 && len < 64) {
                char tok[64];
                std::memcpy(tok, t, len);
                tok[len] = 0;
                char* eq = std::strchr(tok, '=');
                if (eq && tok[0] == 'p' && tok[1] == 'k') {
                    *eq++ = 0;
                    const char* k = tok + 2;
                    if (!*k) {
                        cnt = std::atoi(eq);
                    } else if (k[0] == 's' && !k[1]) {
                        streak = std::atoi(eq);
                    } else if ((k[0] == 'c' || k[0] == 'n' || k[0] == 'g' || k[0] == 'l'
                             || k[0] == 'r' || k[0] == 'm' || k[0] == 'p')
                               && k[1] >= '0' && k[1] < '0' + kN && !k[2]) {
                        const int i = k[1] - '0';
                        const int v = std::atoi(eq);
                        switch (k[0]) {
                        case 'c': cat[i] = v; break;
                        case 'n': cap[i] = v; break;
                        case 'g': fem[i] = v != 0; break;
                        case 'l': look[i] = v & 3; break;
                        case 'r': role[i] = v; break;
                        case 'p':
                            for (int q = 0; q < 23 && eq[q]; ++q) {
                                const unsigned char c = static_cast<unsigned char>(eq[q]);
                                pc[i][q] = (std::isalnum(c) || eq[q] == '_' || eq[q] == '-')
                                         ? eq[q] : '_';
                            }
                            break;
                        default:
                            for (int q = 0; q < 23 && eq[q]; ++q)
                                nm[i][q] = eq[q] == '_' ? ' ' : eq[q];
                            break;
                        }
                    }
                }
            }
            t = e;
        }
        o.streak = streak < 0 ? 0 : streak > 9 ? 9 : streak;
        if (cnt < 0) cnt = 0;
        if (cnt > kN) cnt = kN;
        for (int i = 0; i < cnt; ++i) {
            if (cat[i] < 1 || cat[i] > kN || cap[i] < 1) continue;
            Perk& p = o.p[cat[i] - 1];
            p.cat = cat[i];
            p.cap = cap[i] > kCapMax[cat[i] - 1] ? kCapMax[cat[i] - 1] : cap[i];
            p.female = fem[i];
            p.look = look[i];
            p.role = role[i];
            std::memcpy(p.name, nm[i], sizeof p.name);
            std::memcpy(p.pic, pc[i], sizeof p.pic);
            if (!p.name[0]) std::strcpy(p.name, "Your clan");
            ++o.n;
        }
    }

    // Why the help comes: 1 = two lives lost in a row, 2 = one life lost while
    // behind / on a loss streak, 3 = three clan losses and this is spawn one.
    enum Why { kWhyNone = 0, kBad2, kBehind, kStreak };
    inline int Struggling(int bad, int gap, int streak, int spawnNo)
    {
        if (bad >= 2) return kBad2;
        if (bad >= 1 && (gap >= 4 || streak >= 2)) return kBehind;
        if (streak >= 3 && spawnNo == 1) return kStreak;
        return kWhyNone;
    }

    constexpr std::uint64_t kGrantGapMs = 90000;
    constexpr int kNItem = 3;    // medkit / clip / parts; stamina and bleed are passive
    inline int PickItem(const State& s, const int used[kN], unsigned ok)
    {
        static const int order[kNItem] = { kMedkit, kClip, kParts };
        int best = -1;
        for (int k = 0; k < kNItem; ++k) {
            const int i = order[k];
            if (!s.p[i].cat || !(ok & (1u << i)) || used[i] >= s.p[i].cap) continue;
            if (best < 0 || used[i] < used[best]) best = i;
        }
        return best;
    }

    inline bool GrantDue(int armed, std::uint64_t now, std::uint64_t last)
    {
        return armed && (!last || now - last >= kGrantGapMs);
    }

    // One clip (the magazine, six when unknown), never above the 2013 reserve
    // cap (cap 0 = no known pool -> no grant).
    inline int ClipExtra(int mag, int have, int cap)
    {
        int x = mag > 0 ? mag : 6;
        if (cap > 0 && have + x > cap) x = cap - have;
        return x > 0 ? x : 0;
    }

    // 0xE2 report labels 31 / 32: med | ammo << 4 | mat << 8, food | water << 4.
    inline void PackUses(const int used[kN], int& l31, int& l32)
    {
        int u[kN];
        for (int i = 0; i < kN; ++i)
            u[i] = used[i] < 0 ? 0 : used[i] > 15 ? 15 : used[i];
        l31 = u[0] | (u[1] << 4) | (u[2] << 8);
        l32 = u[3] | (u[4] << 4);
    }

    // ext cp_report_labels(): append the two non-zero labels at pl[10 + 3*nl],
    // never past the 48-byte / 12-label report payload. The owner clears its
    // match counters once the report has been accepted.
    inline int AppendUses(uint8_t* pl, int nl, const int used[kN])
    {
        int l31 = 0, l32 = 0;
        PackUses(used, l31, l32);
        const int lab[2] = { l31, l32 };
        for (int k = 0; k < 2; ++k) {
            if (lab[k] <= 0 || nl >= 12)
                continue;
            pl[10 + 3 * nl] = static_cast<uint8_t>(31 + k);
            const uint16_t count = static_cast<uint16_t>(lab[k]);
            std::memcpy(pl + 11 + 3 * nl, &count, 2);
            ++nl;
        }
        return nl;
    }

    inline void CardText(char* out, std::size_t n, const char* name, int cat,
                         int female, bool polish)
    {
        static const char* const en[kN] = {
            "PROVIDED YOU WITH A MEDKIT", "PROVIDED YOU WITH A SPARE CLIP",
            "PROVIDED YOU WITH CRAFTING SUPPLIES", "KEEPS YOU RUNNING", "BOUGHT YOU TIME"
        };
        static const char* const plm[kN] = {
            "PRZYSLAL CI APTECZKE", "PRZYSLAL CI ZAPASOWY MAGAZYNEK",
            "PRZYSLAL CI SKLADNIKI DO SKLADANIA", "DODAJE CI SIL W BIEGU", "DAJE CI WIECEJ CZASU"
        };
        static const char* const plf[kN] = {
            "PRZYSLALA CI APTECZKE", "PRZYSLALA CI ZAPASOWY MAGAZYNEK",
            "PRZYSLALA CI SKLADNIKI DO SKLADANIA", "DODAJE CI SIL W BIEGU", "DAJE CI WIECEJ CZASU"
        };
        const int i = cat - 1;
        char up[32];
        std::size_t q = 0;
        const char* src = name && name[0] ? name : "Your clan";
        for (; *src && q + 1 < sizeof up; ++src)
            up[q++] = static_cast<char>(std::toupper(static_cast<unsigned char>(*src)));
        up[q] = 0;
        if (i < 0 || i >= kN) {
            std::snprintf(out, n, "%s", up);
            return;
        }
        std::snprintf(out, n, "%s %s", up, polish ? (female ? plf[i] : plm[i]) : en[i]);
    }

    inline void Summary(char* out, std::size_t n, const State& s, bool polish)
    {
        static const char* const en[kN] = {
            "medkit", "clip", "crafting set", "sprint recovery", "bleed-out time"
        };
        static const char* const pl[kN] = {
            "apteczka", "magazynek", "zestaw do skladania", "sila w biegu", "czas wykrwawienia"
        };
        if (!n) return;
        out[0] = 0;
        std::size_t o = 0;
        for (int i = 0; i < kN; ++i) {
            if (!s.p[i].cat) continue;
            const int w = std::snprintf(out + o, o < n ? n - o : 0, "%s%s x%d (%s)",
                o ? ", " : "", polish ? pl[i] : en[i], s.p[i].cap, s.p[i].name);
            if (w < 0 || static_cast<std::size_t>(w) >= n - o) break;
            o += static_cast<std::size_t>(w);
        }
    }

    inline bool VoiceDue(std::uint64_t now, std::uint64_t last)
    {
        return !last || now - last >= 20000;
    }

    // Passive effects (ext cp_stamina_on / cp_bleed_mul): the mod keeps the
    // numbers here so a sprint / downed owner can consume them without guessing.
    constexpr float kSprintRegenMul = 1.15f;
    constexpr float kSprintDelayMul = 0.85f;
    constexpr float kBleedMul = 1.25f;

} // namespace net::clan::perk::core
