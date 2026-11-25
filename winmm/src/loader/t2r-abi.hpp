#pragma once

// t2r-ext.dll address table (re/winmm-source-build.md, part 2).
//
// t2r-ext.dll names winmm functions and globals by their address in the original byte-patched v1.08 client
// (`VMA(0x18...)`, preferred image base 0x180000000). This build exports `t2r_abi()`, a table sorted by that
// old address: each entry gives the object's address in THIS image, so the unchanged ext source (built with
// -DT2R_WINMM_ABI, tools/ext/winmm_abi.h) finds the same function / object here.
//
// The entries come from tools/winmm_abi/abi_map.txt (every one with its evidence from the v1.08 binary), generated
// into t2r-abi-map.inc by tools/winmm_abi/gen_abi.py. Each entry is registered by the translation unit that can name
// its symbol (file-local statics included): that TU defines T2R_ABI_TU and includes loader/t2r-abi-tu.inc at its end.
//
// The same module also carries the two sections the ext finds by name:
//   .t2r8     the slot-table descriptor at section start + 0x40000 (was tools/features/slots8.py)
//   .t2rstub  a zero-filled RWX pool for the ext's hook stubs, inside rel32 reach of winmm code (was stubpool.py)

#include <cstddef>
#include <cstdint>
#include <cstring>

namespace t2r::abi {

    // kSlot: a function the ext hooks (loader/t2r-hook.hpp). addr = the pointer winmm calls it through. The entry's
    // oldVma is the function's v1.08 address | kSlotKey: a plain address lookup (Find, the ext's VMA()) never lands on
    // it, and the function's own kFunc entry, if any, keeps its old address.
    enum Kind : uint32_t { kFunc = 1, kData = 2, kSlot = 3 };
    inline constexpr uint64_t kSlotKey = 1ull << 63;

    struct Entry {
        uint64_t oldVma;    // address in the v1.08 client (base 0x180000000)
        uint64_t addr;      // address in this image (absolute, filled at load)
        uint32_t oldSize;   // bytes the object covered in v1.08 (0 = a function: only its entry address maps)
        uint32_t kind;      // Kind
    };
    static_assert(sizeof(Entry) == 24, "t2r_abi entry: 24 bytes (tools/ext/winmm_abi.h)");

    struct Table {
        uint32_t     magic;      // kMagic
        uint32_t     version;    // kVersion
        uint32_t     count;      // entries[]
        uint32_t     entrySize;  // sizeof(Entry)
        const Entry* entries;    // sorted by oldVma
        uint64_t     oldBase;    // 0x180000000
        uint64_t     stubPool;   // .t2rstub start
        uint64_t     stubSize;   // .t2rstub size in bytes
    };
    static_assert(sizeof(Table) == 48, "t2r_abi table header: 48 bytes (tools/ext/winmm_abi.h)");

    inline constexpr uint32_t kMagic   = 0x41523254;   // 'T2RA'
    inline constexpr uint32_t kVersion = 1;
    inline constexpr uint64_t kOldBase = 0x180000000ull;

    struct Part {
        const Entry* entries;
        size_t       count;
        int          tu;
        Part*        next;
    };

    void Register(Part& part);          // static init of every TU that includes t2r-abi-tu.inc
    void Publish();                     // sorts the table and fills the .t2r8 descriptor; before t2r-ext.dll loads
    const Entry* Find(uint64_t oldVma); // the entry that covers oldVma, nullptr if none

    template <class T> uint64_t Addr(T* p) { return reinterpret_cast<uint64_t>(p); }

    // a non-virtual member function of a single-inheritance class: the member pointer's first 8 bytes are the code
    // address (MSVC x64: the whole 8-byte pointer; Itanium, for a syntax probe with g++: ptr word + this-adjust 0)
    template <class C, class F> uint64_t Addr(F C::* m)
    {
        static_assert(sizeof(m) == 8 || sizeof(m) == 16, "single-inheritance member function pointer expected");
        uint64_t a;
        std::memcpy(&a, &m, sizeof(a));
        return a;
    }
}
