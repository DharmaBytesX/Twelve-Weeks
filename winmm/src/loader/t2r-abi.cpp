// t2r-ext.dll address table, .t2r8 slot descriptor and .t2rstub pool (see t2r-abi.hpp).
#include "loader/t2r-abi.hpp"

#include <windows.h>

#include "engine/script.hpp"
#include "gameplay/loadout/purchase.hpp"
#include "gameplay/loadout/weapons.hpp"
#include "net/game/net-hooks.hpp"
#include "match.hpp"
#include "net-player.hpp"
#include "net-session.hpp"
#include "net-gui2.hpp"
#include "net-protocol.hpp"

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace t2r::abi {

    namespace {
        constinit Part* s_head = nullptr;              // constant-initialized: safe from any TU's static init
        constexpr size_t kMaxEntries = 2048;
        Entry s_sorted[kMaxEntries];
        constinit Table s_table{};

        // ---- .t2r8: slot-table descriptor -------------------------------------------------------
        // t2r-ext.c s8_init() reads it at section start + 0x40000 (the byte-patched build had its code cave in
        // front): magic 'T2R8', version 2, then the tables as v1.08-base addresses (0x180000000 + RVA here).
        struct T2r8Section {
            uint8_t  cave[0x40000];   // spacing only: nothing runs here in a source build
            uint32_t magic;           // +0   0x38523254
            uint32_t version;         // +4   2
            uint64_t peers;           // +8   net::session g_peers[kMaxNetPlayers]
            uint64_t pa;              // +16  s_replay[kMaxNetPlayers] (PA_SLOT)
            uint64_t players;         // +24  net::match::Match::players
            uint64_t slotState;       // +32  net::match::Match::slotState
            uint32_t n;               // +40  kMaxNetPlayers
            uint32_t protocol;        // +44  kProtocolVersion
            uint64_t stats;           // +48  net::match::Match::stats
            uint32_t featMagic;       // +56  0x46523254 'T2RF' when features is valid (an older winmm leaves anything here)
            uint32_t features;        // +60  kFeat* bits
        };
        // features: bit 0 = every peer of this protocol has the pose ring (net/anim/anim-rx.cpp), which interpolates
        // remote poses at any send rate, so the ext may cap State sends (t2r-net-sendcap.txt, default 30 Hz). Set only
        // for the netpack protocol (72): a 42 / 52 match can hold v1.08 winmm peers, which blend two poses and step at
        // a capped rate.
        constexpr uint32_t kFeatCapOk = 1u << 0;
        static_assert(offsetof(T2r8Section, magic) == 0x40000 && offsetof(T2r8Section, peers) == 0x40008 &&
                      offsetof(T2r8Section, pa) == 0x40010 && offsetof(T2r8Section, players) == 0x40018 &&
                      offsetof(T2r8Section, slotState) == 0x40020 && offsetof(T2r8Section, n) == 0x40028 &&
                      offsetof(T2r8Section, protocol) == 0x4002C && offsetof(T2r8Section, stats) == 0x40030 &&
                      offsetof(T2r8Section, featMagic) == 0x40038 && offsetof(T2r8Section, features) == 0x4003C,
                      ".t2r8 descriptor layout = t2r-ext.c s8_init()");

#pragma section(".t2r8", read, write)
        // volatile: winmm itself never reads it back, and the compiler must not drop the stores (only the ext reads them)
        __declspec(allocate(".t2r8")) volatile T2r8Section s_t2r8 = {};

        // ---- .t2rstub: RWX pool for the ext's hook stubs (t2r-ext.c, "stub pool:"). The linker gives the section
        // execute rights (/SECTION:.t2rstub,RWE in CMakeLists.txt); it is never written by winmm itself.
        constexpr size_t kStubPoolBytes = 4u << 20;
#pragma section(".t2rstub", read, write, execute)
        __declspec(allocate(".t2rstub")) uint8_t s_t2rStub[kStubPoolBytes] = {};

        // ---- .t2rab: the link-time rows of abi_map.txt (pdb: / str: / imp: / sect: exprs), written into the linked
        // DLL by tools/winmm_abi/link_abi.py: symbols no TU can name (anonymous-namespace functions, file-local
        // statics of other TUs, string literals, import slots). Entries carry RVAs; Publish() makes them absolute.
        constexpr uint32_t kLinkMagic = 0x42523254;    // 'T2RB'
        constexpr size_t kLinkCap = 1024;
        struct LinkTable {
            uint32_t magic;           // kLinkMagic
            uint32_t version;         // 1
            uint32_t count;           // rows written by link_abi.py (0 = not linked: those addresses trap in the ext)
            uint32_t capacity;        // kLinkCap
            uint8_t  reserved[16];
            Entry    entries[kLinkCap];   // addr = RVA
        };
        static_assert(offsetof(LinkTable, entries) == 0x20, ".t2rab layout = tools/winmm_abi/link_abi.py");

#pragma section(".t2rab", read, write)
        // volatile: the linker leaves the count 0; link_abi.py fills the file, so the compiler must not fold the reads
        __declspec(allocate(".t2rab")) volatile LinkTable s_t2rab = { kLinkMagic, 1, 0, kLinkCap, {}, {} };

        uint64_t OldVma(const void* p)
        {
            return kOldBase + (reinterpret_cast<uint64_t>(p) - reinterpret_cast<uint64_t>(&__ImageBase));
        }

        uint64_t OldVmaOf(uint64_t oldVma)
        {
            const Entry* e = Find(oldVma);
            return e ? OldVma(reinterpret_cast<const void*>(e->addr + (oldVma - e->oldVma))) : 0;
        }
    }

    void Register(Part& part)
    {
        part.next = s_head;
        s_head = &part;
    }

    void Publish()
    {
        if (s_table.magic) return;

        size_t n = 0;
        for (const Part* p = s_head; p; p = p->next)
            for (size_t i = 0; i < p->count && n < kMaxEntries; i++)
                s_sorted[n++] = p->entries[i];
        const uint64_t base = reinterpret_cast<uint64_t>(&__ImageBase);
        const uint32_t linked = s_t2rab.count < kLinkCap ? s_t2rab.count : static_cast<uint32_t>(kLinkCap);
        for (uint32_t i = 0; i < linked && n < kMaxEntries; i++) {
            const volatile Entry& l = s_t2rab.entries[i];
            s_sorted[n++] = Entry{ l.oldVma, base + l.addr, l.oldSize, l.kind };
        }
        for (size_t i = 1; i < n; i++) {               // insertion sort by old address (a few hundred entries, once)
            Entry e = s_sorted[i];
            size_t j = i;
            for (; j > 0 && s_sorted[j - 1].oldVma > e.oldVma; j--)
                s_sorted[j] = s_sorted[j - 1];
            s_sorted[j] = e;
        }

        s_table.version   = kVersion;
        s_table.count     = static_cast<uint32_t>(n);
        s_table.entrySize = sizeof(Entry);
        s_table.entries   = s_sorted;
        s_table.oldBase   = kOldBase;
        s_table.stubPool  = reinterpret_cast<uint64_t>(s_t2rStub);
        s_table.stubSize  = kStubPoolBytes;

        net::match::Match& m = net::match::Get();
        s_t2r8.peers     = OldVmaOf(0x180167CC0ull);   // abi_map.txt: net::session::g_peers
        s_t2r8.pa        = OldVmaOf(0x18013B2A0ull);   // abi_map.txt: s_replay (PA_SLOT)
        s_t2r8.players   = OldVma(&m.players[0]);
        s_t2r8.slotState = OldVma(&m.slotState[0]);
        s_t2r8.stats     = OldVma(&m.stats[0]);
        s_t2r8.n         = static_cast<uint32_t>(kMaxNetPlayers);
        s_t2r8.protocol  = kProtocolVersion;
        s_t2r8.version   = 2;
        s_t2r8.features  = T2R_NET_PACK ? kFeatCapOk : 0u;
        s_t2r8.featMagic = 0x46523254;                 // 'T2RF'
        s_t2r8.magic     = 0x38523254;                 // 'T2R8', last: the descriptor is complete when it appears

        s_table.magic = kMagic;
    }

    const Entry* Find(uint64_t oldVma)
    {
        size_t lo = 0, hi = s_table.count;              // first entry with oldVma > the address
        while (lo < hi) {
            size_t mid = (lo + hi) / 2;
            if (s_sorted[mid].oldVma <= oldVma) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return nullptr;
        const Entry& e = s_sorted[lo - 1];
        uint64_t span = e.oldSize ? e.oldSize : 1;
        return oldVma - e.oldVma < span ? &e : nullptr;
    }
}

extern "C" __declspec(dllexport) const t2r::abi::Table* t2r_abi()
{
    t2r::abi::Publish();
    return &t2r::abi::s_table;
}

#define T2R_ABI_TU 0
#include "loader/t2r-abi-tu.inc"
