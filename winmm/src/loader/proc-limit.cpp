// Engine process limit 10000 -> 16000, set at winmm's DLL_PROCESS_ATTACH before the engine boots.
//
// Why: the engine asserts 'We have more than 10000 Processes!' (int3 at exe+0x144afc0) when its process slot pool is empty.
// The controls pages cost about +2450 processes (OPTIONS +194, controls +961, remap +1297, view +265) on top of a lobby that
// already sits at 8400-9500 and a match at 7000-9000, so the ext had to close those pages ("Restart the game to change the
// controls" / "Controls can be changed in the main menu"). With room above the count, the ext's gate stays open.
//
// What: the engine boot code (exe+0x2AD12A on tlou-ii.exe, same bytes on tlou-ii-l.exe at another RVA) builds the process
// manager's parameter block with
//     c7 85 54 04 00 00 50 02 00 00    mov dword [rbp+0x454], 0x250    (hash bucket count, unchanged)
//     c7 85 50 04 00 00 10 27 00 00    mov dword [rbp+0x450], 0x2710   (the limit)
// ProcessMgr init (exe+0x1448a30) copies it to exe+0x366F1B0 and sizes every pool from it:
//   - slot allocator (N slots of 0xb0) and two 8*(N+1) arrays from the general heap;
//   - two block pools of N * 0x60 bytes, carved from memory map regions 0x70 (136 MB) and 0x71 (33 MB); exe+0x12a0b70 asserts
//     at boot when N * 0x60 exceeds the region (read live from a running client: region 0x70 0x8200000, region 0x71 0x2100000).
//     At 16000 a pool needs 1.5 MB, far below both.
// No handle packing limits N (keys are 64-bit, hashed by modulo; re/ctlprocs-1130.md).
//
// The 20 bytes are searched in a window around the expected RVA (both exe builds), and written only when they are exactly the
// stock bytes. t2r-proc-limit-old.txt next to the exe = stock 10000. The ext reads the result from exe+0x366F1B0 after boot.

#include <Windows.h>
#include <cstdint>
#include <cstring>
#include <cwchar>

#include "exe-build.hpp"

namespace proclimit {

	constexpr uint32_t kLimit = 16000;
	constexpr uint32_t kScanLo = 0x290000, kScanHi = 0x2D0000;   // tlou-ii.exe 0x2AD12A, tlou-ii-l.exe 0x2AD1BA

#pragma pack(push, 1)
	struct Section {
		uint32_t magic;     // 'T2PL'
		uint32_t version;   // 1
		uint32_t status;    // 0 not run, 1 patched, 2 bytes not found, 3 VirtualProtect failed, 4 no exe, 5 opt-out file, 6 unknown exe
		uint32_t rva;       // where the limit immediate was written (0 if not)
		uint32_t limit;     // the value written
	};
#pragma pack(pop)

#pragma section(".t2rpl", read, write)
	__declspec(allocate(".t2rpl")) volatile Section g_section = { 0x4C503254, 1, 0, 0, 0 };

	static const uint8_t kStock[20] = {
		0xc7, 0x85, 0x54, 0x04, 0x00, 0x00, 0x50, 0x02, 0x00, 0x00,
		0xc7, 0x85, 0x50, 0x04, 0x00, 0x00, 0x10, 0x27, 0x00, 0x00,
	};

	void Apply() {
		volatile Section& s = g_section;
		s.status = 4;
		auto* exe = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
		if (!exe) return;
		// only inside tlou-ii.exe / tlou-ii-l.exe 1.6.10721 (winmm also loads into crs-handler.exe and the other exes)
		s.status = 6;
		if (exebuild::Current() == exebuild::Kind::Unknown) return;
		if (exebuild::ImageSize() < kScanHi + 0x1000) return;
		wchar_t path[MAX_PATH];
		DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
		if (n && n < MAX_PATH) {
			wchar_t* sl = wcsrchr(path, L'\\');
			if (sl && (sl - path) + 32 < MAX_PATH) {
				wcscpy_s(sl + 1, MAX_PATH - (sl + 1 - path), L"t2r-proc-limit-old.txt");
				if (GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES) { s.status = 5; return; }
			}
		}
		s.status = 2;
		uint8_t* hit = nullptr;
		for (uint32_t r = kScanLo; r + sizeof kStock <= kScanHi; r++) {
			if (exe[r] != 0xc7 || memcmp(exe + r, kStock, sizeof kStock) != 0) continue;
			if (hit) return;                                  // more than one: leave it stock
			hit = exe + r;
		}
		if (!hit) return;
		uint8_t* imm = hit + 16;
		DWORD old = 0, tmp = 0;
		s.status = 3;
		if (!VirtualProtect(imm, 4, PAGE_EXECUTE_READWRITE, &old)) return;
		*reinterpret_cast<uint32_t*>(imm) = kLimit;
		VirtualProtect(imm, 4, old, &tmp);
		FlushInstructionCache(GetCurrentProcess(), imm, 4);
		s.rva = static_cast<uint32_t>(imm - exe);
		s.limit = kLimit;
		s.status = 1;
	}
}
