// Bigger engine geometry table (ResourceTable): 5000 -> 8072 slots, set at winmm's DLL_PROCESS_ATTACH before the engine boots.
//
// Why: every model part ("geo.<part>" and each LOD) of every resident pak takes one slot of a fixed table. With no slot free,
// LoginGeometry (exe+29118b0) writes far out of range and the game ends (exe+29119f0). The multiplayer level plus a map sits
// close to 5000, so no room is left for more models.
//
// What: the table is one heap object made in ResourceTable::Initialize (0x31070 bytes):
//     +0x00020  5000 entries of 40 bytes
//     +0x30d60  used bitmap, 78 qwords + one last byte
//     +0x30fd8  hash buckets, node pool, counters
// Its size, the field offsets behind the entries, and the bitmap word counts are constants in the code of the functions that
// use the table. All of them keep their width with the new values, so the patch only changes numbers: no code moves. The word
// count is a one-byte immediate, 126 words are the round number below its limit of 127: 126 * 64 + 8 = 8072 slots. The bucket
// count (5008) stays, the chains get a little longer. The object grows by 0x1e180 bytes.
//
// geo-slots-sites.inc holds the sites of the four game exes (Steam and Epic, tlou-ii.exe and tlou-ii-l.exe), written by tools/winmm_abi/geo_slots_sites.py.
// All or nothing: every site must hold the stock value before the first write, and a failed write puts everything back.
// t2r-geo-slots-old.txt next to the exe = the stock table.

#include <Windows.h>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <cwchar>

#include "exe-build.hpp"

namespace geoslots {

	struct Kind { uint32_t from, to; uint8_t width; };   // width: bytes of the constant, 1 or 4
	struct Site { uint32_t rva; uint8_t kind; };

#include "geo-slots-sites.inc"

#pragma pack(push, 1)
	struct Section {
		uint32_t magic;     // 'T2GS'
		uint32_t version;   // 1
		uint32_t status;    // 0 not run, 1 patched, 2 a site is not stock, 3 VirtualProtect failed (all put back), 4 no exe,
		                    // 5 opt-out file, 6 unknown exe, 7 VirtualProtect failed and a site could not be put back
		uint32_t slots;     // slots of the table after boot (5000 when not patched)
		uint32_t sites;     // sites written
		uint32_t badRva;    // first site that was not stock / not writable
	};
#pragma pack(pop)

#pragma section(".t2rgs", read, write)
	__declspec(allocate(".t2rgs")) volatile Section g_section = { 0x53473254, 1, 0, kSlotsStock, 0, 0 };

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
		wcscpy_s(sl + 1, MAX_PATH - (sl + 1 - path), L"t2r-geo-slots-old.txt");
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
		switch (build) {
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
		s.slots = kSlots;
		s.status = 1;
	}
}
