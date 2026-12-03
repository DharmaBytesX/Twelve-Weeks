// Bigger main level heap and render buffer heap for tlou-ii.exe 1.6.10721, set at winmm's DLL_PROCESS_ATTACH before
// the engine starts. Source port of the byte-patched client's entry cave (tools/features/level_heap2.py, v3); the
// section .t2rlh keeps its layout, so tools/ext/loadheap.c reports it unchanged.
//
// The engine sizes its pools from the memory map table (.rdata exe+0x2c3ea80, 32-byte rows {u32 id, u32 context,
// u64 size, ...}) and asserts at boot that the rows of each context add up exactly to their budget row. So every
// growth moves a budget too:
//   main level heap  row 0x55 (context 6) +1024 MB: 512 MB from row 0x59 (the PSO pre-loading heap, same context, which
//                    stays empty: 0 of 512 pages in every player log) and 512 MB with row 0x02 (the context-6 budget, a
//                    context-2 row) +512 MB. Both heaps are committed whole at boot, so the 512 MB that move cost nothing;
//   render buffer    row 0xcb (context 8) +1024 MB, with row 0x05 (the context-8 budget, a context-2 row) +1024 MB;
//   the context-2 budget (imm64 of `mov rax, 13894 MB` at exe+0x8b54dd) grows by both.
// Any byte that is not the expected original leaves everything as it is (status 2) and the game runs stock.

#include <Windows.h>
#include <cstddef>
#include <cstdint>

#include "exe-build.hpp"

#if T2R_LEVEL_HEAP

namespace levelheap {

#pragma pack(push, 1)
	struct Row {
		uint32_t rva, id, context, zero;
		uint64_t original, size;
	};
	struct Section {
		uint32_t magic;        // +0x00 'T2LH'
		uint32_t version;      // +0x04 4
		uint32_t status;       // +0x08 0 not run, 1 patched, 2 exe bytes differ, 3 VirtualProtect failed, 4 no exe module,
		                       //       5 budget written, rows not
		uint32_t entryRva;     // +0x0C (the cave's original entry; 0 here)
		uint64_t levelBytes;   // +0x10 main level heap bytes added
		uint64_t renderBytes;  // +0x18 render buffer bytes added
		uint8_t pad20[0x20];
		Row rows[4];           // +0x40
		uint64_t budgetOriginal, budgetNew;
		Row pso;               // (v4) the row that gives kPsoMove
	};
#pragma pack(pop)
	static_assert(offsetof(Section, rows) == 0x40, ".t2rlh table offset");

	constexpr uint64_t kMove = 512ull << 20;       // new memory for the main level heap, whole 2 MB pages
	constexpr uint64_t kPsoMove = 512ull << 20;    // and what the PSO pre-loading heap gives it
	constexpr uint64_t kRbMove = 1024ull << 20;    // whole 64 MB render buffer chunks
	constexpr uint32_t kBudgetRva = 0x8B54DF;
	constexpr uint64_t kBudget = 0x364600000ull;
	constexpr uint32_t kTabLo = 0x2C3EAA0, kTabHiRow = 0x2C401C0;   // tlou-ii.exe RVAs (T2R_RVA at use)

#pragma section(".t2rlh", read, write)
	__declspec(allocate(".t2rlh")) volatile Section g_section = {
		0x484C3254, 4, 0, 0, kMove + kPsoMove, kRbMove, {},
		{
			{ 0x2C3EAA0, 0x02, 2, 0, 0x171200000ull, 0x171200000ull + kMove },   // ALLOCATION_APP_CPU_LARGE_PAGE_MEMORY
			{ 0x2C3ECE0, 0x55, 6, 0, 0x7F000000ull, 0x7F000000ull + kMove + kPsoMove },     // ALLOCATION_LOADING_HEAP
			{ 0x2C3EB00, 0x05, 2, 0, 0x61E00000ull, 0x61E00000ull + kRbMove },   // ALLOCATION_GPU_MEMORY
			{ 0x2C401C0, 0xCB, 8, 0, 0x4C000000ull, 0x4C000000ull + kRbMove },   // ALLOCATION_RENDER_BUFFER
		},
		kBudget, kBudget + kMove + kRbMove,
		{ 0x2C3ED60, 0x59, 6, 0, 0x40000000ull, 0x40000000ull - kPsoMove },      // ALLOCATION_PSO_PRE_LOADING_HEAP
	};

	static bool Put64(uint8_t* at, uint64_t v, DWORD prot) {
		DWORD old = 0, tmp = 0;
		if (!VirtualProtect(at, 8, prot, &old)) return false;
		*reinterpret_cast<uint64_t*>(at) = v;
		VirtualProtect(at, 8, old, &tmp);
		return true;
	}

	void Apply() {
		volatile Section& s = g_section;
		s.status = 4;
		auto* exe = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
		if (!exe) return;
		s.status = 2;
		// ONLY inside tlou-ii.exe 1.6.10721: winmm also loads into crs-handler.exe and the other exes of the game
		// folder, where these RVAs are something else (builds 192 / 193 faulted there)
		const uint32_t lfanew = *reinterpret_cast<const uint32_t*>(exe + 0x3C);
		if (lfanew > 0x1000) return;
		// the Steam exe, or another supported build (exe-build.hpp; same rows and values, other RVAs: the section then
		// reports that exe's RVAs, as the byte-patched winmm-l did)
		if (!exebuild::Ready()) return;
		if (exebuild::Current() != exebuild::Kind::Steam && s.rows[0].rva == 0x2C3EAA0)
		{
			for (auto& r : s.rows) r.rva = T2R_RVA(r.rva);
			s.pso.rva = T2R_RVA(s.pso.rva);
		}
		const uint32_t budgetRva = T2R_RVA(kBudgetRva), tabLo = T2R_RVA(kTabLo), tabHi = T2R_RVA(kTabHiRow) + 32;
		if (!budgetRva || !tabLo || tabHi == 32) return;
		const auto isStock = [exe](const Row& r) {
			const uint8_t* row = exe + r.rva;
			return r.rva && *reinterpret_cast<const uint32_t*>(row) == r.id && *reinterpret_cast<const uint32_t*>(row + 4) == r.context &&
				*reinterpret_cast<const uint64_t*>(row + 8) == r.original;
		};
		const Section& c = const_cast<const Section&>(s);
		for (const auto& r : c.rows)
			if (!isStock(r)) return;
		if (!isStock(c.pso)) return;
		uint8_t* budget = exe + budgetRva;
		if (*reinterpret_cast<const uint64_t*>(budget) != s.budgetOriginal) return;
		s.status = 3;
		if (!Put64(budget, s.budgetNew, PAGE_EXECUTE_READWRITE)) return;   // budget first (code page)
		s.status = 5;
		DWORD old = 0, tmp = 0;
		if (!VirtualProtect(exe + tabLo, tabHi - tabLo, PAGE_READWRITE, &old)) {
			// rows not writable: put the budget back (the sums must stay matched)
			if (Put64(budget, s.budgetOriginal, PAGE_EXECUTE_READWRITE)) s.status = 3;
			return;
		}
		for (const auto& r : c.rows)
			*reinterpret_cast<uint64_t*>(exe + r.rva + 8) = r.size;
		*reinterpret_cast<uint64_t*>(exe + c.pso.rva + 8) = c.pso.size;
		VirtualProtect(exe + tabLo, tabHi - tabLo, old, &tmp);
		s.status = 1;
	}
}

#endif
