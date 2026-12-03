// Skinning models: 16384 -> 32768, set at winmm's DLL_PROCESS_ATTACH before the engine makes its mesh pools.
//
// Why: every skinned mesh part of a loaded pak takes one entry of the skinning model pool. With the whole CUSTOMIZE set loaded the pool
// is full ("Out of space in ArrayAllocator<T> allocating 1 element (16384/16384 allocated)"), the game stops while the menu loads.
//
// What: the pools are made at boot from one function, each with its size as a constant. Initialize allocates the elements (72 bytes
// each) and both bitmaps from that size and nothing else knows it, so this is one constant and 1.2 MB of memory.
// mesh-pools-sites.inc holds its place in the four game exes, written by tools/winmm_abi/mesh_pools_sites.py.
// t2r-mesh-pools-old.txt next to the exe = the stock size.

#include <Windows.h>
#include <cstdint>
#include <cstring>
#include <cwchar>

#include "exe-build.hpp"

namespace meshpools {

#include "mesh-pools-sites.inc"

#pragma pack(push, 1)
	struct Section {
		uint32_t magic;     // 'T2MP'
		uint32_t version;   // 1
		uint32_t status;    // 0 not run, 1 patched, 2 the site is not stock, 3 VirtualProtect failed, 4 no exe, 5 opt-out file, 6 unknown exe
		uint32_t skinning;  // skinning models (16384 when not patched)
	};
#pragma pack(pop)

#pragma section(".t2rmp", read, write)
	__declspec(allocate(".t2rmp")) volatile Section g_section = { 0x504D3254, 1, 0, kSkinStock };

	static bool OptOut() {
		wchar_t path[MAX_PATH];
		const DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
		if (!n || n >= MAX_PATH) return false;
		wchar_t* sl = wcsrchr(path, L'\\');
		if (!sl || (sl - path) + 32 >= MAX_PATH) return false;
		wcscpy_s(sl + 1, MAX_PATH - (sl + 1 - path), L"t2r-mesh-pools-old.txt");
		return GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES;
	}

	void Apply() {
		volatile Section& s = g_section;
		s.status = 4;
		auto* exe = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
		if (!exe) return;
		s.status = 6;   // only inside the four game exes of 1.6.10721
		uint32_t site = 0;
		switch (exebuild::Current()) {
		case exebuild::Kind::Steam: site = kSiteSteam; break;
		case exebuild::Kind::NoAvx2: site = kSiteL; break;
		case exebuild::Kind::Epic: site = kSiteEpic; break;
		case exebuild::Kind::EpicNoAvx2: site = kSiteEpicL; break;
		default: return;
		}
		s.status = 5;
		if (OptOut()) return;
		s.status = 2;
		const uint32_t from = kSkinStock, to = kSkin;
		if (site + 4 > exebuild::ImageSize() || memcmp(exe + site, &from, 4) != 0) return;
		s.status = 3;
		DWORD old = 0, tmp = 0;
		if (!VirtualProtect(exe + site, 4, PAGE_EXECUTE_READWRITE, &old)) return;
		memcpy(exe + site, &to, 4);
		VirtualProtect(exe + site, 4, old, &tmp);
		FlushInstructionCache(GetCurrentProcess(), exe + site, 4);
		s.skinning = kSkin;
		s.status = 1;
	}
}
