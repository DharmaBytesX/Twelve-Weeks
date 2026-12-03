// Two engine tables that are full with the whole CUSTOMIZE set loaded, set at winmm's DLL_PROCESS_ATTACH before the engine makes them.
//
// Load list: every LevelMgr::Update builds the list of levels to load from two registries. It holds 106 + 1088 = 1194 entries of 40
// bytes and nothing checks that when it is filled. The multiplayer level, the menu worlds and a map are 1206 and more: the entries
// behind the end overwrite the DependentProcessNode pool, loads hang and the game crashes soon after. Both users of the setting
// (LoadRegistry::Initialize, LevelMgr::Init) allocate from the sum, so one constant makes it 1450.
//
// Bounding boxes: the resource table holds 1500 of 32 bytes, with a bitmap and a hash map in one heap object. A login with none free
// only writes an error line, the box is then missing. -> 3548. Only numbers change, no code moves; the object grows by 0x10100 bytes.
//
// engine-tables-sites.inc holds the sites of the four game exes, written by tools/winmm_abi/engine_tables_sites.py.
// All or nothing: every site must hold the stock value before the first write, and a failed write puts everything back.
// t2r-engine-tables-old.txt next to the exe = the stock tables.

#include <Windows.h>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cwchar>

#include "exe-build.hpp"

namespace enginetables {

	struct Kind { uint32_t from, to; uint8_t width; };   // width: bytes of the constant, 1 or 4
	struct Site { uint32_t rva; uint8_t kind; };

#include "engine-tables-sites.inc"

#pragma pack(push, 1)
	struct Section {
		uint32_t magic;     // 'T2ET'
		uint32_t version;   // 1
		uint32_t status;    // 0 not run, 1 patched, 2 a site is not stock, 3 VirtualProtect failed (all put back), 4 no exe,
		                    // 5 opt-out file, 6 unknown exe, 7 VirtualProtect failed and a site could not be put back
		uint32_t list;      // entries of the load list (1194 when not patched)
		uint32_t boxes;     // bounding boxes (1500 when not patched)
		uint32_t sites;     // sites written
		uint32_t badRva;    // first site that was not stock / not writable
	};
#pragma pack(pop)

#pragma section(".t2ret", read, write)
	__declspec(allocate(".t2ret")) volatile Section g_section = { 0x54453254, 1, 0, kListStock + 106, kBoxesStock, 0, 0 };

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
		if (!sl || (sl - path) + 40 >= MAX_PATH) return false;
		wcscpy_s(sl + 1, MAX_PATH - (sl + 1 - path), L"t2r-engine-tables-old.txt");
		return GetFileAttributesW(path) != INVALID_FILE_ATTRIBUTES;
	}

	void Apply() {
		volatile Section& s = g_section;
		s.status = 4;
		auto* exe = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
		if (!exe) return;
		// only inside tlou-ii.exe / tlou-ii-l.exe 1.6.10721 (winmm also loads into the other exes of the game folder)
		s.status = 6;
		const exebuild::Kind build = exebuild::Current();
		if (build == exebuild::Kind::Unknown) return;
		const Site* sites = nullptr;
		size_t count = 0;
		uint32_t list = 0;
		switch (build) {
		case exebuild::Kind::Steam: sites = kBoxSitesSteam; count = sizeof kBoxSitesSteam / sizeof kBoxSitesSteam[0]; list = kListSteam; break;
		case exebuild::Kind::NoAvx2: sites = kBoxSitesL; count = sizeof kBoxSitesL / sizeof kBoxSitesL[0]; list = kListL; break;
		case exebuild::Kind::Epic: sites = kBoxSitesEpic; count = sizeof kBoxSitesEpic / sizeof kBoxSitesEpic[0]; list = kListEpic; break;
		case exebuild::Kind::EpicNoAvx2: sites = kBoxSitesEpicL; count = sizeof kBoxSitesEpicL / sizeof kBoxSitesEpicL[0]; list = kListEpicL; break;
		default: return;
		}
		s.status = 5;
		if (OptOut()) return;
		s.status = 2;
		s.badRva = list;
		if (list + 4 > exebuild::ImageSize() || !Holds(exe + list, kListStock, 4)) return;
		s.badRva = 0;
		for (size_t i = 0; i < count; i++) {
			const Kind& k = kKinds[sites[i].kind];
			if (sites[i].rva + k.width <= exebuild::ImageSize() && Holds(exe + sites[i].rva, k.from, k.width)) continue;
			s.badRva = sites[i].rva;
			return;
		}
		if (!Put(exe + list, kList, 4)) { s.badRva = list; s.status = 3; return; }
		for (size_t i = 0; i < count; i++) {
			const Kind& k = kKinds[sites[i].kind];
			if (Put(exe + sites[i].rva, k.to, k.width)) continue;
			s.badRva = sites[i].rva;
			s.status = 3;
			if (!Put(exe + list, kListStock, 4)) s.status = 7;
			while (i--) {
				const Kind& b = kKinds[sites[i].kind];
				if (!Put(exe + sites[i].rva, b.from, b.width)) s.status = 7;
			}
			FlushInstructionCache(GetCurrentProcess(), nullptr, 0);
			return;
		}
		FlushInstructionCache(GetCurrentProcess(), nullptr, 0);
		s.sites = static_cast<uint32_t>(count) + 1;
		s.list = kList + 106;
		s.boxes = kBoxes;
		s.status = 1;
	}
}
