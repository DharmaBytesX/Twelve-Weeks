#pragma once

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

// Pure core of tools/ext/modepick.c.
namespace net::ui::modepick::core {

    inline constexpr int kModeN = 2;             // SUPPLY RAID, INTERROGATION
    inline constexpr int kMkN = kModeN + 2;      // + QUICK MATCH, PRIVATE MATCH
    inline constexpr int kMkPriv = kModeN + 1;
    inline constexpr int kMkAny = 255;           // QUICK MATCH daemon mode
    inline constexpr int kMkOp = 0xBC;
    inline constexpr int kMkRep = 0xBD;
    inline constexpr uint64_t kMkFadeMs = 90;
    inline constexpr uint64_t kPollMs = 1500;
    inline constexpr uint64_t kAckMs = 2500;
    inline constexpr uint64_t kSfxFloorMs = 150;

    struct Mode { const char* key; const char* label; };
    inline constexpr Mode kModes[kModeN] = { {"supply-raid","SUPPLY RAID"}, {"interrogation","INTERROGATION"} };

    // "q0=<n> q1=<n> .. mode=<m> forced=<0|1> any=<0|1> qa=<n> mm=<m>"
    struct Reply {
        int q[kModeN]{}; int mode = 0, forced = 0, have = 0, any = 0, qa = 0, mm = -1;
    };

    inline void ParseReply(const char* t, Reply& out) noexcept
    {
        out = Reply{};
        if (!t) return;
        int q[kModeN]{}; int m=0,f=0,got=0,ao=0,qa=0,mm=-1; char k[16]; int v,n;
        const char* p = t;
        while (std::sscanf(p, " %15[^= ]=%d%n", k, &v, &n) == 2) {
            if (k[0]=='q' && k[1]>='0' && k[1]<='9') { int i=std::atoi(k+1); if (i>=0 && i<kModeN) { q[i]=v; got++; } }
            else if (!std::strcmp(k,"mode")) m=v;
            else if (!std::strcmp(k,"forced")) f=v;
            else if (!std::strcmp(k,"any")) ao=v;
            else if (!std::strcmp(k,"qa")) qa=v;
            else if (!std::strcmp(k,"mm")) mm=v;
            p += n;
        }
        if (mm>=0 && mm<kModeN) out.mm=mm;
        if (got) { std::memcpy(out.q,q,sizeof q); out.mode=m; out.any=ao; out.qa=qa; out.forced=f; out.have=1; }
    }

    [[nodiscard]] inline float EaseOut(float t) noexcept
    { if (t<=0)return 0; if (t>=1)return 1; float u=1-t; return 1-u*u*u; }

} // namespace net::ui::modepick::core
