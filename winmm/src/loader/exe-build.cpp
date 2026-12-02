#include "exe-build.hpp"

#include "log.hpp"

#include <windows.h>
#include <atomic>

namespace exebuild {

	namespace {

		struct Row { uint32_t steam, l, epic, epicL; };      // 0 = no address in that exe yet

		// sorted by .steam (exe_l_rva.py checks the order)
		constexpr Row kRowsL[] = {
#include "exe-l-map.inc"
		};

		constexpr bool SortedUnique() {
			for (size_t i = 1; i < sizeof(kRowsL) / sizeof(kRowsL[0]); ++i)
				if (kRowsL[i - 1].steam >= kRowsL[i].steam) return false;
			return true;
		}
		static_assert(SortedUnique(), "exe-l-map.inc: rows must be sorted by the tlou-ii.exe RVA, no repeats");

		constexpr uint32_t kStamp = 0x687DF976, kLStamp = 0x687DFAA4;      // both stores
		constexpr uint32_t kSteamSize = 0x9A68000, kSteamLSize = 0x9AA0000, kEpicSize = 0x9A6A000, kEpicLSize = 0x9AA1000;

		constexpr bool Full(uint32_t Row::* col) {
			for (const Row& r : kRowsL)
				if (!(r.*col)) return false;
			return true;
		}
		static_assert(Full(&Row::l), "exe-l-map.inc: the Steam tlou-ii-l.exe column must be complete");
		constexpr bool kEpicFull = Full(&Row::epic), kEpicLFull = Full(&Row::epicL);

		// 0 = not read yet, else Kind + 1
		std::atomic<uint8_t> s_kind{ 0 };
		std::atomic<uint32_t> s_size{ 0 };
		std::atomic<bool> s_missLogged{ false };

		Kind Read() {
			const auto* exe = reinterpret_cast<const uint8_t*>(GetModuleHandleW(nullptr));
			if (!exe) return Kind::Unknown;
			const uint32_t lfanew = *reinterpret_cast<const uint32_t*>(exe + 0x3C);
			if (lfanew > 0x1000) return Kind::Unknown;
			const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(exe + lfanew);
			const uint32_t stamp = nt->FileHeader.TimeDateStamp, size = nt->OptionalHeader.SizeOfImage;
			s_size.store(size, std::memory_order_relaxed);
			if (stamp == kStamp && size == kSteamSize) return Kind::Steam;
			if (stamp == kLStamp && size == kSteamLSize) return Kind::NoAvx2;
			if (stamp == kStamp && size == kEpicSize) return Kind::Epic;
			if (stamp == kLStamp && size == kEpicLSize) return Kind::EpicNoAvx2;
			return Kind::Unknown;
		}
	}

	Kind Current() {
		uint8_t k = s_kind.load(std::memory_order_relaxed);
		if (!k) {
			k = static_cast<uint8_t>(Read()) + 1;
			s_kind.store(k, std::memory_order_relaxed);
		}
		return static_cast<Kind>(k - 1);
	}

	const char* Name() {
		switch (Current()) {
		case Kind::Steam: return "tlou-ii.exe 687df976";
		case Kind::NoAvx2: return "tlou-ii-l.exe 687dfaa4";
		case Kind::Epic: return "Epic tlou-ii.exe 687df976";
		case Kind::EpicNoAvx2: return "Epic tlou-ii-l.exe 687dfaa4";
		default: return "unknown";
		}
	}

	uint32_t ImageSize() {
		Current();
		return s_size.load(std::memory_order_relaxed);
	}

	bool Ready() {
		switch (Current()) {
		case Kind::Steam:
		case Kind::NoAvx2: return true;
		case Kind::Epic: return kEpicFull;
		case Kind::EpicNoAvx2: return kEpicLFull;
		default: return false;
		}
	}

	uint32_t Rva(uint32_t steamRva) {
		const Kind kind = Current();
		if (kind == Kind::Steam || kind == Kind::Unknown) return steamRva;
		size_t lo = 0, hi = sizeof(kRowsL) / sizeof(kRowsL[0]);
		while (lo < hi) {
			const size_t mid = (lo + hi) / 2;
			if (kRowsL[mid].steam < steamRva) lo = mid + 1;
			else hi = mid;
		}
		uint32_t rva = 0;
		if (lo < sizeof(kRowsL) / sizeof(kRowsL[0]) && kRowsL[lo].steam == steamRva)
			rva = kind == Kind::NoAvx2 ? kRowsL[lo].l : kind == Kind::Epic ? kRowsL[lo].epic : kRowsL[lo].epicL;
		if (!rva && !s_missLogged.exchange(true))
			TO1_LOG("[exebuild] %s: no row for tlou-ii.exe RVA 0x%x (exe-l-map.inc)\n", Name(), steamRva);
		return rva;
	}

	uint32_t RowCount() { return static_cast<uint32_t>(sizeof(kRowsL) / sizeof(kRowsL[0])); }
}
