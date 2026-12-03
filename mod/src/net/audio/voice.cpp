#include "voice.hpp"

#include <winsock2.h>
#include <windows.h>

#include "voice-core.hpp"
#include "loader/boot.hpp"
#include "engine/exe_side.hpp"
#include "engine/object.hpp"
#include "engine/pcm.hpp"
#include "engine/text-input.hpp"
#include "engine/window.hpp"
#include "log.hpp"
#include "net/game/net-direct.hpp"
#include "net/match/dedicated.hpp"
#include "net/match/match.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net/online/net-transport.hpp"
#include "net/protocol/net-protocol.hpp"
#include "net/ui/net-gui2.hpp"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

namespace net::voice {
namespace {

    namespace core = net::voice::core;

    constexpr int kMaxPeers = kMaxNetPlayers;

    // waveIn (system winmm; loaded explicitly so we never proxy ourselves, like engine::pcm).
    typedef MMRESULT (WINAPI *fn_wi_open)(LPHWAVEIN, UINT, LPCWAVEFORMATEX, DWORD_PTR, DWORD_PTR, DWORD);
    typedef MMRESULT (WINAPI *fn_wi_prep)(HWAVEIN, LPWAVEHDR, UINT);
    typedef MMRESULT (WINAPI *fn_wi_unprep)(HWAVEIN, LPWAVEHDR, UINT);
    typedef MMRESULT (WINAPI *fn_wi_add)(HWAVEIN, LPWAVEHDR, UINT);
    typedef MMRESULT (WINAPI *fn_wi_start)(HWAVEIN);
    typedef MMRESULT (WINAPI *fn_wi_reset)(HWAVEIN);
    typedef MMRESULT (WINAPI *fn_wi_close)(HWAVEIN);
    constexpr int kNCap = 12;             // capture buffers queued with waveIn
    constexpr int kMicDevMax = 8;

    struct TxFrame {
        uint16_t seq = 0;
        bool     end = false;
        uint8_t  a16[core::kFrameBytes16]{};
    };

    // dedicated match voice socket ([05][sid][src][dst][pkt], [06] bind/ack)
    struct VoiceSock {
        SOCKET s = INVALID_SOCKET;
        uint32_t sid = 0;
        uint8_t me = 0xFF;
        char ip[16]{};
        uint16_t port = 0;
        uint64_t nextBindMs = 0, ackMs = 0, openedMs = 0;
        bool logged = false;
        uint32_t tx = 0, rx = 0, bad = 0;
    };

    struct State {
        bool inited = false;
        bool on = true;                 // not off
        bool modeOpen = false;          // open mic vs push to talk
        bool prox = true;               // proximity chat with enemies
        int  vk = 0x56;                 // 'V'
        float vad = 700.0f;
        float gain = 1.0f;
        bool testTone = false;
        std::string testPath;
        bool testlive = false;
        bool lobOpen = false;
        int  lobPort = 7777;
        int  micDev = 0;

        bool offLoaded = false, off = false;

        std::atomic<bool> run{false};
        std::atomic<int>  txWant{0};
        std::atomic<int>  txing{0};
        std::atomic<int>  levelMe{0};
        HANDLE th = nullptr;
        HANDLE ev = nullptr;
        HWAVEIN wi = nullptr;
        fn_wi_open wiOpen = nullptr;
        fn_wi_prep wiPrep = nullptr;
        fn_wi_unprep wiUnprep = nullptr;
        fn_wi_add wiAdd = nullptr;
        fn_wi_start wiStart = nullptr;
        fn_wi_reset wiReset = nullptr;
        fn_wi_close wiClose = nullptr;

        std::atomic<uint32_t> txw{0}, txr{0};
        TxFrame txq[core::kMaxTxQueue];
        uint16_t seq = 0;
        core::Adpcm e16;

        bool agcOn = true;
        core::Agc agc;
        core::SpamDetector spam;
        uint64_t spamCutUntilMs = 0;

        // playback
        std::mutex cs;
        core::Talker talkers[kMaxPeers]{};
        core::Flood flood[kMaxPeers]{};
        uint64_t lastRxMs[kMaxPeers]{};
        float level[kMaxPeers]{};
        bool deadTalker[kMaxPeers]{};

        // mute
        std::vector<std::string> mute;
        uint64_t nextCfgMs = 0;

        // voice ban
        int vbanLeft = 0;
        uint64_t vbanMs = 0;
        std::string vbanWhy;
        std::vector<std::string> vbanNames;

        bool wasInMatch = false;

        VoiceSock vs;
    } g;

    // ---------------------------------------------------------------- helpers
    bool VoiceOff()
    {
        if (!g.offLoaded) {
            g.offLoaded = true;
            g.off = engine::exe_side::Exists("t2r-no-voice.txt");
        }
        return g.off;
    }

    void LoadMute()
    {
        g.mute.clear();
        if (FILE* f = engine::exe_side::Open("t2r-voice-mute.txt", "r")) {
            char ln[64];
            while (g.mute.size() < 16 && std::fgets(ln, sizeof ln, f)) {
                ln[std::strcspn(ln, "\r\n")] = 0;
                if (ln[0]) g.mute.emplace_back(ln, 0, 23);
            }
            std::fclose(f);
        }
    }

    void LoadConfig()
    {
        // t2r-no-voice.txt
        g.on = !VoiceOff();
        if (VoiceOff()) { g.on = false; return; }
        g.modeOpen = false;
        g.prox = true;
        g.vad = 700.0f;
        g.gain = 1.0f;
        g.vk = 0x56;
        g.testTone = false;
        g.testPath.clear();
        g.testlive = false;
        g.lobOpen = false;
        g.lobPort = 7777;
        g.agcOn = true;

        if (FILE* f = engine::exe_side::Open("t2r-voice.txt", "r")) {
            char ln[600];
            while (std::fgets(ln, sizeof ln, f)) {
                ln[std::strcspn(ln, "\r\n")] = 0;
                char* v = std::strchr(ln, '=');
                if (v) *v++ = 0;
                if (!std::strcmp(ln, "off") || (!std::strcmp(ln, "on") && v && std::atoi(v) == 0))
                    g.on = false;
                else if (!std::strcmp(ln, "mode") && v) g.modeOpen = !std::strcmp(v, "open");
                else if (!std::strcmp(ln, "key") && v) {
                    int k = std::atoi(v);
                    if (!k && v[0]) k = (unsigned char)v[0];
                    if (k > 0 && k < 256) g.vk = k;
                }
                else if (!std::strcmp(ln, "vad") && v) g.vad = (float)std::atof(v);
                else if (!std::strcmp(ln, "gain") && v) g.gain = (float)std::atof(v);
                else if (!std::strcmp(ln, "prox") && v) g.prox = std::atoi(v) != 0;
                else if (!std::strcmp(ln, "test") && v) {
                    if (!std::strcmp(v, "tone")) g.testTone = true; else g.testPath = v;
                }
                else if (!std::strcmp(ln, "testlive") && v) g.testlive = std::atoi(v) != 0;
                else if (!std::strcmp(ln, "agc") && v) g.agcOn = std::atoi(v) != 0;
                else if (!std::strcmp(ln, "lobby") && v) g.lobOpen = !std::strcmp(v, "open");
                else if (!std::strcmp(ln, "helper") && v) { int pt = std::atoi(v); if (pt > 0 && pt < 65536) g.lobPort = pt; }
            }
            std::fclose(f);
        }
    }

    bool NameEq(const std::string& a, const char* b) noexcept
    {
        return _stricmp(a.c_str(), b ? b : "") == 0;
    }

    bool SlotName(uint32_t slot, char* out, int cap)
    {
        if (!out || cap <= 0) return false;
        out[0] = 0;
        if (slot >= static_cast<uint32_t>(kMaxPeers)) return false;
        NetPlayer& p = NetPlayers::BySlot(static_cast<int>(slot));
        if (!p.active) return false;
        std::snprintf(out, static_cast<size_t>(cap), "%s", p.name);
        return out[0] != 0;
    }

    bool InMatchNow()
    {
        return g.on && net::gui2::InMatch() && net::session::Role() != NetRole::None;
    }

    bool SlotActive(int slot)
    {
        if (slot < 0 || slot >= kMaxPeers) return false;
        if (slot == net::session::MySlot()) return false;
        NetPlayer& p = NetPlayers::BySlot(slot);
        return p.active && !p.isLocal;
    }

    bool Teammate(int slot) { return NetPlayers::SlotIsFriendly(slot); }

    bool SelfDead()
    {
        NetPlayer* local = NetPlayers::Local();
        return local && local->dead;
    }

    bool PeerDead(int slot)
    {
        NetPlayer& p = NetPlayers::BySlot(slot);
        return p.dead;
    }

    bool SlotPlayerPos(int slot, float out[3])
    {
        if (slot < 0 || slot >= kMaxPeers) return false;
        NetPlayer& p = NetPlayers::BySlot(slot);
        if (!p.active || !p.hasState) return false;
        out[0] = p.stateNew.posX; out[1] = p.stateNew.posY; out[2] = p.stateNew.posZ;
        return true;
    }

    bool SelfPos(float out[3])
    {
        float w[8];
        if (engine::object::LocalPlayerWorld(w)) { out[0] = w[0]; out[1] = w[1]; out[2] = w[2]; return true; }
        if (NetPlayer* l = NetPlayers::Local(); l && l->hasState) {
            out[0] = l->stateNew.posX; out[1] = l->stateNew.posY; out[2] = l->stateNew.posZ; return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- capture
    void FrameIn(int16_t* pcm, int forced)
    {
        // push to talk held (window focused, not typing in chat) or open mic (energy gate, 400 ms hang)
        const float gn = g.gain * 0.2f;             // no separate MICROPHONE VOLUME seam; gain= knob
        if (gn != 1.0f) {
            for (int i = 0; i < core::kFrameSamples16; ++i) {
                const float v = pcm[i] * gn;
                pcm[i] = static_cast<int16_t>(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
            }
        }
        const float rms = core::Rms(pcm, core::kFrameSamples16);
        bool want = forced > 0;
        if (!forced) {
            if (g.modeOpen && !g.lobOpen) {
                // open mic with a simple hang; we approximate with current rms each frame
                want = g.txWant.load() && rms >= g.vad;
            }
            else want = g.txWant.load() != 0;
        }
        if (!forced) {
            const bool spamHit = g.spam.Push(want, rms, ::GetTickCount64());
            if (spamHit) {
                g.spamCutUntilMs = ::GetTickCount64() + 60000;
                g.spam.ResetClock();
                TO1_LOG("voice: mic spam - mic cut for 60 s\n");
            }
        }
        const uint32_t w = g.txw.load();
        if (w - g.txr.load() >= core::kMaxTxQueue) return;   // game thread stalls (load): drop
        TxFrame* f = &g.txq[w % core::kMaxTxQueue];
        if (!want) {
            if (g.txing.load()) { f->end = true; f->seq = g.seq; g.txw.store(w + 1); }
            g.txing.store(0);
            g.levelMe.store(0);
            return;
        }
        // reset codec at spurt start
        if (!g.txing.load()) { g.e16 = core::Adpcm{}; }
        if (g.agcOn) {
            const float ag = g.agc.Push(rms);
            for (int i = 0; i < core::kFrameSamples16; ++i)
                pcm[i] = core::Agc::ApplyKnee(pcm[i] * ag);
        }
        g.txing.store(1);
        g.levelMe.store(static_cast<int>(rms * 1000.0f / 6000.0f));
        f->seq = g.seq++;
        f->end = false;
        core::Encode(g.e16, pcm, core::kFrameSamples16, f->a16);
        g.txw.store(w + 1);
    }

    void SysWinmmLoad()
    {
        static HMODULE m = nullptr;
        if (m) return;
        char dir[MAX_PATH];
        if (!::GetSystemDirectoryA(dir, MAX_PATH)) return;
        std::strcat(dir, "\\winmm.dll");
        m = ::LoadLibraryA(dir);
        if (!m) return;
        g.wiOpen   = (fn_wi_open)::GetProcAddress(m, "waveInOpen");
        g.wiPrep   = (fn_wi_prep)::GetProcAddress(m, "waveInPrepareHeader");
        g.wiUnprep = (fn_wi_unprep)::GetProcAddress(m, "waveInUnprepareHeader");
        g.wiAdd    = (fn_wi_add)::GetProcAddress(m, "waveInAddBuffer");
        g.wiStart  = (fn_wi_start)::GetProcAddress(m, "waveInStart");
        g.wiReset  = (fn_wi_reset)::GetProcAddress(m, "waveInReset");
        g.wiClose  = (fn_wi_close)::GetProcAddress(m, "waveInClose");
        if (!g.wiOpen || !g.wiPrep || !g.wiUnprep || !g.wiAdd || !g.wiStart || !g.wiReset || !g.wiClose) {
            g.wiOpen = nullptr;
            TO1_LOG("voice: waveIn not found\n");
        }
    }

    DWORD WINAPI CapThread(LPVOID)
    {
        WAVEFORMATEX wf{};
        wf.wFormatTag = WAVE_FORMAT_PCM;
        wf.nChannels = 1;
        wf.nSamplesPerSec = core::kRateIn;
        wf.nAvgBytesPerSec = core::kRateIn * 2;
        wf.nBlockAlign = 2;
        wf.wBitsPerSample = 16;
        SysWinmmLoad();
        if (!g.wiOpen) { g.run.store(false); return 0; }

        int16_t cbuf[kNCap][core::kFrameSamples16];
        WAVEHDR hdr[kNCap];
        const UINT dev = g.micDev > 0 ? static_cast<UINT>(g.micDev - 1) : WAVE_MAPPER;
        MMRESULT r = g.wiOpen(&g.wi, dev, &wf, reinterpret_cast<DWORD_PTR>(g.ev), 0, CALLBACK_EVENT);
        if (r && dev != WAVE_MAPPER) r = g.wiOpen(&g.wi, WAVE_MAPPER, &wf, reinterpret_cast<DWORD_PTR>(g.ev), 0, CALLBACK_EVENT);
        if (r) {
            TO1_LOG("voice: no microphone (waveInOpen %u) - voice out off, voice in still plays\n", (unsigned)r);
            g.run.store(false);
            return 0;
        }
        for (int i = 0; i < kNCap; ++i) {
            std::memset(&hdr[i], 0, sizeof hdr[i]);
            hdr[i].lpData = reinterpret_cast<LPSTR>(cbuf[i]);
            hdr[i].dwBufferLength = core::kFrameSamples16 * 2;
            g.wiPrep(g.wi, &hdr[i], sizeof hdr[i]);
            g.wiAdd(g.wi, &hdr[i], sizeof hdr[i]);
        }
        g.wiStart(g.wi);
        TO1_LOG("voice: microphone open (16 kHz mono, %s)\n", g.modeOpen ? "open mic" : "push to talk");
        int next = 0;
        while (g.run.load()) {
            ::WaitForSingleObject(g.ev, 100);
            for (int k = 0; k < kNCap && (hdr[next].dwFlags & WHDR_DONE); ++k) {
                WAVEHDR* h = &hdr[next];
                if (h->dwBytesRecorded >= core::kFrameSamples16 * 2)
                    FrameIn(cbuf[next], 0);
                h->dwFlags &= ~WHDR_DONE;
                h->dwBytesRecorded = 0;
                if (g.run.load()) g.wiAdd(g.wi, h, sizeof *h);
                next = (next + 1) % kNCap;
            }
        }
        g.wiReset(g.wi);
        for (int i = 0; i < kNCap; ++i) g.wiUnprep(g.wi, &hdr[i], sizeof hdr[i]);
        g.wiClose(g.wi);
        g.wi = nullptr;
        TO1_LOG("voice: microphone closed\n");
        return 0;
    }

    void CapStart()
    {
        if (g.th) return;
        SysWinmmLoad();
        if (!g.wiOpen) return;
        if (!g.ev) g.ev = ::CreateEventA(nullptr, FALSE, FALSE, nullptr);
        g.txw.store(0); g.txr.store(0);
        g.run.store(true);
        g.th = ::CreateThread(nullptr, 0, CapThread, nullptr, 0, nullptr);
        if (g.th) ::SetThreadPriority(g.th, THREAD_PRIORITY_ABOVE_NORMAL);
    }

    void CapStop()
    {
        if (!g.th) return;
        g.run.store(false);
        if (g.ev) ::SetEvent(g.ev);
        ::WaitForSingleObject(g.th, 2000);
        ::CloseHandle(g.th);
        g.th = nullptr;
        g.txing.store(0);
    }

    // ---------------------------------------------------------------- transport
    bool VsOk(uint64_t nowMs)
    {
        return g.vs.s != INVALID_SOCKET && g.vs.ackMs != 0 && nowMs - g.vs.ackMs < 3000;
    }

    void VsClose()
    {
        if (g.vs.s != INVALID_SOCKET) {
            ::closesocket(g.vs.s);
            TO1_LOG("voice: match server voice socket closed (sent %u, got %u, refused %u)\n",
                g.vs.tx, g.vs.rx, g.vs.bad);
        }
        g.vs = VoiceSock{};
    }

    void VsSend(uint8_t dst, const uint8_t* pl, int plen)
    {
        uint8_t m[620];
        if (g.vs.s == INVALID_SOCKET || plen < 0 || plen > static_cast<int>(sizeof m) - 7) return;
        m[0] = 0x05;
        std::memcpy(m + 1, &g.vs.sid, 4);
        m[5] = g.vs.me;
        m[6] = dst;
        if (plen) std::memcpy(m + 7, pl, static_cast<size_t>(plen));
        ::send(g.vs.s, reinterpret_cast<const char*>(m), 7 + plen, 0);
        if (dst != 0xFF) ++g.vs.tx;
    }

    void VsOpen()
    {
        unsigned b0 = 0, b1 = 0, b2 = 0, b3 = 0;
        if (std::sscanf(g.vs.ip, "%u.%u.%u.%u", &b0, &b1, &b2, &b3) != 4) return;
        net::EnsureWinsock();
        SOCKET s = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        if (s == INVALID_SOCKET) return;
        sockaddr_in a{};
        a.sin_family = AF_INET;
        a.sin_port = ::htons(g.vs.port);
        a.sin_addr.s_addr = b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
        unsigned long nb = 1;
        if (::connect(s, reinterpret_cast<const sockaddr*>(&a), sizeof a) == SOCKET_ERROR
            || ::ioctlsocket(s, FIONBIO, &nb) != 0) {
            ::closesocket(s);
            return;
        }
        g.vs.s = s;
        g.vs.openedMs = ::GetTickCount64();
        TO1_LOG("voice: match server voice socket to %s:%u (session %08x, slot %u)\n",
            g.vs.ip, (unsigned)g.vs.port, (unsigned)g.vs.sid, (unsigned)g.vs.me);
    }

    void VsTick(uint64_t now)
    {
        // only in a dedicated match while we are a client of the match server
        uint32_t sid = 0;
        uint8_t me = 0xFF;
        char ip[16]{};
        uint16_t port = 0;
        if (net::match::dedicated::IsDedicated() && net::session::Role() == NetRole::Client) {
            const net::match::MatchInfo& info = net::match::Get().info;
            std::memcpy(ip, info.relayIp, 15);
            port = info.relayPort;
            sid = info.sessionId;
            me = static_cast<uint8_t>(net::session::MySlot());
        }
        if (sid == 0 || me >= kMaxPeers) { if (g.vs.s != INVALID_SOCKET) VsClose(); return; }
        if (g.vs.s != INVALID_SOCKET &&
            (g.vs.sid != sid || g.vs.me != me || g.vs.port != port || std::strcmp(g.vs.ip, ip)))
            VsClose();
        if (g.vs.s == INVALID_SOCKET) {
            if (now < g.vs.nextBindMs) return;
            g.vs = VoiceSock{};
            g.vs.sid = sid; g.vs.me = me; g.vs.port = port;
            std::memcpy(g.vs.ip, ip, sizeof ip);
            VsOpen();
            if (g.vs.s == INVALID_SOCKET) { g.vs.nextBindMs = now + 5000; return; }
        }
        if (now >= g.vs.nextBindMs) { g.vs.nextBindMs = now + 1000; VsSend(0xFF, nullptr, 0); }
        for (int k = 0; k < 128; ++k) {
            uint8_t b[700];
            const int n = ::recv(g.vs.s, reinterpret_cast<char*>(b), sizeof b, 0);
            if (n <= 0) break;
            if (b[0] == 0x06) {
                if (!g.vs.ackMs && !g.vs.logged) {
                    g.vs.logged = true;
                    TO1_LOG("voice: match server voice socket up after %llu ms - dedicated match voice goes through it\n",
                        (unsigned long long)(now - g.vs.openedMs));
                }
                g.vs.ackMs = now;
                continue;
            }
            uint32_t ps = 0;
            if (n >= 7) std::memcpy(&ps, b + 1, 4);
            if (b[0] != 0x05 || n < 12 || ps != g.vs.sid || b[6] != g.vs.me || b[5] >= kMaxPeers) { ++g.vs.bad; continue; }
            ++g.vs.rx;
            Receive(b[5], b + 7, n - 7, 3);
        }
        if (g.vs.openedMs && !g.vs.ackMs && !g.vs.logged && now - g.vs.openedMs > 5000) {
            g.vs.logged = true;
            TO1_LOG("voice: the match server does not answer the voice socket (an older matchd) - the direct Steam path stays\n");
        }
    }

    // ---------------------------------------------------------------- send
    void SendPkt(const TxFrame* fr, int nf, bool end)
    {
        uint8_t p16[core::kHeaderLen + core::kPerPacket * core::kFrameBytes16];
        const uint16_t seq = nf ? fr[0].seq : 0;
        uint8_t frames[core::kPerPacket * core::kFrameBytes16]{};
        for (int k = 0; k < nf; ++k) std::memcpy(frames + k * core::kFrameBytes16, fr[k].a16, core::kFrameBytes16);
        const int plen = core::BuildPacket(core::kCodec16, seq, static_cast<uint8_t>(nf),
            end ? core::kFlagEnd : 0, frames, p16, sizeof p16);
        if (plen <= 0) return;

        const uint64_t now = ::GetTickCount64();
        const bool vs = VsOk(now);
        const int me = net::session::MySlot();
        float selfPos[3];
        const bool haveSelf = SelfPos(selfPos);

        // send to active slots; teammates always, enemies when proximity + in range; not match server reliable
        for (int s = 0; s < kMaxPeers; ++s) {
            if (s == me || !SlotActive(s)) continue;
            if (!Teammate(s)) {
                if (!g.prox) continue;
                float d = -1.0f;
                float pp[3];
                if (haveSelf && SlotPlayerPos(s, pp)) d = core::Distance(selfPos, pp);
                if (!core::InProxRange(d)) continue;
            }
            if (vs) VsSend(static_cast<uint8_t>(s), p16, plen);
            else if (net::direct::VoiceDirectOk(static_cast<uint8_t>(s)))
                net::direct::SendVoice(static_cast<uint8_t>(s), p16, plen);
            else
                net::session::SendEventRaw(NEVT_VOICE, p16, static_cast<uint8_t>(plen), static_cast<uint8_t>(s));
        }
    }

    void DrainTx()
    {
        TxFrame pend[core::kPerPacket];
        int np = 0;
        while (g.txr.load() != g.txw.load()) {
            TxFrame* f = &g.txq[g.txr.load() % core::kMaxTxQueue];
            if (f->end) {
                if (np) SendPkt(pend, np, true); else SendPkt(nullptr, 0, true);
                np = 0;
            }
            else {
                pend[np++] = *f;
                if (np == core::kPerPacket) { SendPkt(pend, np, false); np = 0; }
            }
            g.txr.fetch_add(1);
        }
    }

    // ---------------------------------------------------------------- playback
    void ResetTalkers()
    {
        std::lock_guard<std::mutex> lk(g.cs);
        for (int s = 0; s < kMaxPeers; ++s) {
            g.talkers[s] = core::Talker{};
            g.flood[s].Reset();
            g.lastRxMs[s] = 0;
            g.level[s] = 0.0f;
        }
    }

    void PlayChunks()
    {
        // streaming callback has no native seam: drain complete 20 ms blocks as finite chunks.
        engine::pcm::Start();
        for (int s = 0; s < kMaxPeers; ++s) {
            int16_t chunk[core::kOutSamples];
            uint32_t buffered;
            float gain;
            {
                std::lock_guard<std::mutex> lk(g.cs);
                core::Talker& t = g.talkers[s];
                if (g.deadTalker[s]) { t.r = t.w; continue; }
                buffered = core::Buffered(t);
                if (buffered < static_cast<uint32_t>(core::kOutSamples)) continue;
                core::Pop(t, chunk, core::kOutSamples);
                gain = g.level[s];
            }
            (void)buffered; (void)gain;
            engine::pcm::PlayRaw(chunk, core::kOutSamples, 1.0f, 48000);
        }
    }

    // ---------------------------------------------------------------- receive
    void PushInto(core::Talker& t, const core::PacketView& v, bool muted, uint64_t now, uint64_t lastRx)
    {
        (void)core::PushPacket(t, v, muted, now, lastRx);
    }

} // namespace

    bool Enabled() { return g.on && !VoiceOff(); }
    bool TalkingSelf() { return g.txing.load() != 0; }
    bool InMatch() { return InMatchNow(); }
    int  LevelSelf() { return g.levelMe.load(); }

    bool Talking(uint32_t slot)
    {
        if (slot >= static_cast<uint32_t>(kMaxPeers)) return false;
        std::lock_guard<std::mutex> lk(g.cs);
        return g.lastRxMs[slot] && ::GetTickCount64() - g.lastRxMs[slot] < 300;
    }

    int Level(uint32_t slot)
    {
        if (slot >= static_cast<uint32_t>(kMaxPeers)) return 0;
        std::lock_guard<std::mutex> lk(g.cs);
        const bool talk = g.lastRxMs[slot] && ::GetTickCount64() - g.lastRxMs[slot] < 300;
        if (!talk) return 0;
        return g.level[slot] > 0.30f ? 3 : g.level[slot] > 0.12f ? 2 : 1;
    }

    bool Muted(uint32_t slot)
    {
        char nm[32];
        if (!SlotName(slot, nm, sizeof nm)) return false;
        return MutedName(nm);
    }

    bool MutedName(const char* name)
    {
        if (!name) return false;
        for (const std::string& m : g.mute) if (NameEq(m, name)) return true;
        for (const std::string& b : g.vbanNames) if (NameEq(b, name)) return true;
        return false;
    }

    bool VoiceBannedSlot(uint32_t slot)
    {
        char nm[32];
        if (!SlotName(slot, nm, sizeof nm)) return false;
        for (const std::string& b : g.vbanNames) if (NameEq(b, nm)) return true;
        return false;
    }

    int Icon(uint32_t slot)
    {
        if (!Enabled() || slot >= static_cast<uint32_t>(kMaxPeers)) return 0;
        if (static_cast<int>(slot) == net::session::MySlot()) {
            if (!g.txing.load()) return 0;
            const int l = g.levelMe.load();
            return l > 300 ? 3 : l > 120 ? 2 : 1;
        }
        bool talk;
        float lv;
        {
            std::lock_guard<std::mutex> lk(g.cs);
            talk = g.lastRxMs[slot] && ::GetTickCount64() - g.lastRxMs[slot] < 300;
            lv = g.level[slot];
        }
        if (Muted(slot)) return talk ? 4 : 5;
        if (!talk) return 0;
        return lv > 0.30f ? 3 : lv > 0.12f ? 2 : 1;
    }

    int MuteToggleName(const char* name)
    {
        if (!name || !name[0]) return 0;
        int found = -1;
        for (size_t i = 0; i < g.mute.size(); ++i) if (NameEq(g.mute[i], name)) found = static_cast<int>(i);
        if (found >= 0) g.mute.erase(g.mute.begin() + found);
        else if (g.mute.size() < 16) g.mute.emplace_back(name, 0, 23);
        else { g.mute.erase(g.mute.begin()); g.mute.emplace_back(name, 0, 23); }
        if (FILE* f = engine::exe_side::Open("t2r-voice-mute.txt", "w")) {
            for (const std::string& n : g.mute) std::fprintf(f, "%s\n", n.c_str());
            std::fclose(f);
            engine::exe_side::Forget("t2r-voice-mute.txt");
        }
        TO1_LOG("voice: %s %s\n", name, found >= 0 ? "unmuted" : "muted");
        return found < 0;
    }

    int MuteToggle(uint32_t slot)
    {
        char nm[32];
        return SlotName(slot, nm, sizeof nm) ? MuteToggleName(nm) : 0;
    }

    void VbanSet(int left, const char* why, const char* const* names, int nameCount)
    {
        const bool was = g.vbanLeft != 0;
        const bool is = left != 0;
        if (was != is)
            TO1_LOG("voice: %s by the server%s%s\n", is ? "VOICE BANNED" : "voice ban over",
                is && why && why[0] ? ": " : "", is && why ? why : "");
        g.vbanLeft = left;
        g.vbanMs = ::GetTickCount64();
        g.vbanWhy = is && why ? why : "";
        g.vbanNames.clear();
        for (int i = 0; i < nameCount && i < 12 && names; ++i) g.vbanNames.emplace_back(names[i]);
    }

    int VbanLeft()
    {
        if (g.vbanLeft <= 0) return g.vbanLeft;
        const int64_t left = static_cast<int64_t>(g.vbanLeft)
            - static_cast<int64_t>((::GetTickCount64() - g.vbanMs) / 1000);
        return left > 0 ? static_cast<int>(left) : 0;
    }

    // ---------------------------------------------------------------- receive
    void Receive(uint32_t src, const uint8_t* b, int n, int path)
    {
        if (!Enabled() || src >= static_cast<uint32_t>(kMaxPeers)) return;
        core::PacketView v;
        if (!core::ParsePacket(b, n, v)) return;
        const uint64_t now = ::GetTickCount64();
        const int s = static_cast<int>(src);
        // flood cap: honest talker sends 50 frames/s; > 80 frames/s dropped
        if (!g.flood[s].Admit(v.nf, now, core::kFloodPerSecond)) return;
        bool muted;
        {
            std::lock_guard<std::mutex> lk(g.cs);
            muted = Muted(src) || g.deadTalker[s];
        }
        std::lock_guard<std::mutex> lk(g.cs);
        const uint64_t lastRx = g.lastRxMs[s];
        PushInto(g.talkers[s], v, muted, now, lastRx);
        // level
        if (!muted) {
            // approximate level from buffered presence
            g.level[s] = g.level[s] * 0.8f + 0.2f;
        }
        g.lastRxMs[s] = now;
        (void)path;
    }

    void ReceiveEvent(uint32_t slot, const uint8_t* buf, uint8_t size)
    {
        if (!buf || size < core::kHeaderLen || size >= 1024) return;
        Receive(slot, buf, size, 2);
    }

    // ---------------------------------------------------------------- frame
    void Tick()
    {
        if (boot::ExtLoaded()) { Reset(); net::direct::SetVoiceSink(nullptr); return; }
        const uint64_t now = ::GetTickCount64();
        if (!g.inited) {
            g.inited = true;
            LoadConfig();
            LoadMute();
            TO1_LOG("voice: %s, %s, proximity %s\n",
                g.on ? "on" : "OFF", g.modeOpen ? "open mic" : "push to talk", g.prox ? "on" : "off");
            net::direct::SetVoiceSink(&Receive);
        }
        if (now >= g.nextCfgMs) {
            g.nextCfgMs = now + 2000;
            LoadConfig();
            LoadMute();
        }
        if (!g.on) { /* voice out off; still drain nothing */ }

        VsTick(now);

        const bool inMatch = InMatchNow();
        if (!inMatch) {
            if (g.wasInMatch) { g.wasInMatch = false; ResetTalkers(); CapStop(); VsClose(); }
            if (g.th) CapStop();
            return;
        }
        if (!g.wasInMatch) { g.wasInMatch = true; ResetTalkers(); }

        // transmit gate
        const bool test = g.testTone || !g.testPath.empty();
        const bool real = !test || g.testlive;
        bool key = test || g.modeOpen ||
            (engine::window::Focused() && (::GetAsyncKeyState(g.vk) & 0x8000) && !engine::text_input::Active());
        if (key && real && VbanLeft()) key = false;                  // voice banned: nothing is sent
        if (key && real && now < g.spamCutUntilMs) key = false;     // mic-spam cut
        if (SelfDead()) key = false;                                // dead: silent until respawn
        g.txWant.store(key ? 1 : 0);

        if (!g.th) CapStart();
        DrainTx();

        // dead-talker cut
        for (int s = 0; s < kMaxPeers; ++s) {
            const bool d = PeerDead(s);
            std::lock_guard<std::mutex> lk(g.cs);
            if (d && !g.deadTalker[s]) {
                g.deadTalker[s] = true;
                g.talkers[s].r = g.talkers[s].w;
                g.level[s] = 0.0f;
                g.lastRxMs[s] = 0;
            }
            else if (!d) g.deadTalker[s] = false;
        }
        // ignore dead incoming for self muting too
        (void)SelfDead();

        PlayChunks();

        // decay idle levels
        for (int s = 0; s < kMaxPeers; ++s) {
            std::lock_guard<std::mutex> lk(g.cs);
            if (!g.lastRxMs[s] || now - g.lastRxMs[s] > 300) g.level[s] *= 0.9f;
        }
    }

    void Reset()
    {
        CapStop();
        ResetTalkers();
        VsClose();
        {
            std::lock_guard<std::mutex> lk(g.cs);
            for (int s = 0; s < kMaxPeers; ++s) g.deadTalker[s] = false;
        }
        g.txw.store(0); g.txr.store(0);
        g.txing.store(0);
        g.levelMe.store(0);
        g.wasInMatch = false;
        g.spamCutUntilMs = 0;
    }

} // namespace net::voice
