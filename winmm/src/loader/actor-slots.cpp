// Actor lines per level: 512 -> 768, set at winmm's DLL_PROCESS_ATTACH before the engine reads the level list.
//
// Why: LevelDef::ReadTxtFile (exe+1ff2030) reads pak68.txt and stops the game at boot when one level lists more than 512 actors
// ("Level %s references too many actor packs"). All additions of the mod are in one level, which is full.
//
// What: the limit belongs to the reader alone. It collects a level's actors in two arrays of 512 on its stack and then makes the
// level's own list in its exact size. LevelMgr, LoadRegistry and Level walk that list by its count; their tables hold 1194 levels and
// actors together (106 + 1088), the package table 3000.
// The two arrays move into a gap of the stack frame: rsp goes down by 0x3080 more, rbp and everything that hangs on it stays, so the
// new room lies between the rsp locals and the rbp locals. 12 constants of the code and 2 of its unwind data change, no code moves.
//
// actor-slots-sites.inc holds the sites of the four game exes, written by tools/winmm_abi/actor_slots_sites.py.
// All or nothing: every site must hold the stock value before the first write, and a failed write puts everything back.
// t2r-actor-slots-old.txt next to the exe = the stock limit.

#include <Windows.h>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cwchar>

#include "exe-build.hpp"

namespace actorslots {

	struct Kind { uint32_t from, to; uint8_t width; };   // width: bytes of the constant, 2 or 4
	struct Site { uint32_t rva; uint8_t kind; };

#include "actor-slots-sites.inc"

#pragma pack(push, 1)
	struct Section {
		uint32_t magic;     // 'T2AS'
		uint32_t version;   // 1
		uint32_t status;    // 0 not run, 1 patched, 2 a site is not stock, 3 VirtualProtect failed (all put back), 4 no exe,
		                    // 5 opt-out file, 6 unknown exe, 7 VirtualProtect failed and a site could not be put back
		uint32_t actors;    // actors one level may list (512 when not patched)
		uint32_t sites;     // sites written
		uint32_t badRva;    // first site that was not stock / not writable
	};
#pragma pack(pop)

#pragma section(".t2ras", read, write)
	__declspec(allocate(".t2ras")) volatile Section g_section = { 0x53413254, 1, 0, kActorsStock, 0, 0 };

	static bool Holds(const uint8_t* at, uint32_t v, uint8_t width) { return memcmp(at, &v, width) == 0; }

	static bool Put(uint8_t* at, uint32_t v, uint8_t width) {
		DWORD old = 0, tmp = 0;
		if (!VirtualProtect(at, width, PAGE_EXECUTE_READWRITE, &old)) return false;
		memcpy(at, &v, width);
		VirtualProtect(at, width, old, &tmp);
		return true;
	}

	static bool OptOut() {
		wchar_t path[MAX_PATH];
		const DWORD n = GetModuleFileNameW(nullptr, path, MAX_PATH);
		if (!n || n >= MAX_PATH) return false;
		wchar_t* sl = wcsrchr(path, L'\\');
		if (!sl || (sl - path) + 32 >= MAX_PATH) return false;
		wcscpy_s(sl + 1, MAX_PATH - (sl + 1 - path), L"t2r-actor-slots-old.txt");
		return GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES;
	}

	void Apply() {
		volatile Section& s = g_section;
		s.status = 4;
		auto* exe = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
		if (!exe) return;
		// only inside the four game exes of 1.6.10721 (winmm also loads into the other exes of the game folder)
		s.status = 6;
		const Site* sites = nullptr;
		size_t count = 0;
		switch (exebuild::Current()) {
		case exebuild::Kind::Steam: sites = kSitesSteam; count = sizeof kSitesSteam / sizeof kSitesSteam[0]; break;
		case exebuild::Kind::NoAvx2: sites = kSitesL; count = sizeof kSitesL / sizeof kSitesL[0]; break;
		case exebuild::Kind::Epic: sites = kSitesEpic; count = sizeof kSitesEpic / sizeof kSitesEpic[0]; break;
		case exebuild::Kind::EpicNoAvx2: sites = kSitesEpicL; count = sizeof kSitesEpicL / sizeof kSitesEpicL[0]; break;
		default: return;
		}
		s.status = 5;
		if (OptOut()) return;
		s.status = 2;
		for (size_t i = 0; i < count; i++) {
			const Kind& k = kKinds[sites[i].kind];
			if (sites[i].rva + k.width <= exebuild::ImageSize() && Holds(exe + sites[i].rva, k.from, k.width)) continue;
			s.badRva = sites[i].rva;
			return;
		}
		for (size_t i = 0; i < count; i++) {
			const Kind& k = kKinds[sites[i].kind];
			if (Put(exe + sites[i].rva, k.to, k.width)) continue;
			s.badRva = sites[i].rva;
			s.status = 3;
			while (i--) {
				const Kind& b = kKinds[sites[i].kind];
				if (!Put(exe + sites[i].rva, b.from, b.width)) s.status = 7;
			}
			FlushInstructionCache(GetCurrentProcess(), nullptr, 0);
			return;
		}
		FlushInstructionCache(GetCurrentProcess(), nullptr, 0);
		s.sites = static_cast<uint32_t>(count);
		s.actors = kActors;
		s.status = 1;
	}
}
