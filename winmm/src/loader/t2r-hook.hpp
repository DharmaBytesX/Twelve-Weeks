#pragma once

// Functions t2r-ext.dll hooks at their entry (re/winmm-source-build.md, part 2, "Code sites").
//
// On the byte-patched v1.08 winmm the ext checked a function's first bytes, copied them into a trampoline and wrote a
// jmp to its own hook there. A winmm built from source has other bytes at the entry (another compiler, other
// inlining), so the ext cannot patch it. Instead, winmm calls each such function through a pointer:
//
//     static bool PuppetFrozenForExecutionImpl(int slot) { ...the body... }
//     T2R_HOOK_ENTRY bool PuppetFrozenForExecution(int slot) { return T2R_HOOKABLE(&PuppetFrozenForExecutionImpl)(slot); }
//
// The pointer (Slot<Impl>::fn, initially Impl) is published in the t2r_abi table as a kSlot entry under the function's
// v1.08 address (tools/winmm_abi/abi_map.txt, kind SLOT). The ext swaps in its hook (tools/ext/winmm_abi.h,
// t2r_abi_hook) and keeps the old value, Impl, as its "trampoline": the hook calls it exactly as it called the copied
// prologue. Every caller goes through the wrapper, so the hook also sees calls the compiler would have inlined.
//
// The wrapper keeps the v1.08 signature (the ext's hook types were written against it): same parameters, same
// return type. A member function gets a free Impl taking the object pointer first (the x64 `this` register).

#include <type_traits>

namespace t2r::hook {

    template <auto Impl>
    struct Slot {
        static_assert(std::is_pointer_v<decltype(Impl)> && std::is_function_v<std::remove_pointer_t<decltype(Impl)>>,
                      "T2R_HOOKABLE takes the address of a free function");
        static inline decltype(Impl) volatile fn = Impl;   // the ext swaps it with one aligned pointer store
    };

    // A call site the ext redirects: on v1.08 it rewrote the rel32 of one `call Callee` inside some function. Here that
    // call goes through a pointer of its own, keyed by the v1.08 address of the call instruction, so the other callers
    // of Callee stay direct. Callee's signature is the hook's; the ext keeps the old value (Callee) and calls it back.
    template <unsigned long long OldSite, auto Callee>
    struct SiteSlot {
        static_assert(std::is_pointer_v<decltype(Callee)> && std::is_function_v<std::remove_pointer_t<decltype(Callee)>>,
                      "T2R_SITE takes the address of a free function");
        static inline decltype(Callee) volatile fn = Callee;
    };

}

// On the wrapper: it stays a real function, as each of these was in v1.08. The ext also calls some of them by their old
// address (a kFunc entry, e.g. `pressed`), and a wrapper inlined into every caller has no address to give.
#define T2R_HOOK_ENTRY __declspec(noinline)
#define T2R_HOOKABLE(impl) (*::t2r::hook::Slot<impl>::fn)
#define T2R_SLOT(impl) (&::t2r::hook::Slot<impl>::fn)       // abi_map.txt expr of a SLOT row

// A redirected call site: `T2R_SITE(0x180012345, &Callee)(args)` in place of `Callee(args)`. The abi_map.txt SLOT row
// for 0x180012345 names T2R_SITE_SLOT(0x180012345, &Callee); the table keys it like an entry slot (old | kSlotKey).
#define T2R_SITE(old, callee) (*::t2r::hook::SiteSlot<old##ull, callee>::fn)
#define T2R_SITE_SLOT(old, callee) (&::t2r::hook::SiteSlot<old##ull, callee>::fn)

// An operand the ext rewrote inside a v1.08 instruction (a compare limit, a jump it turned into a NOP): here a variable
// the code reads each time, published as an IMM row under the operand's old address and with its old width, so the ext
// writes the value where it wrote the byte. It stays volatile: the compiler must not fold it back into an immediate.
#define T2R_TUNABLE volatile
