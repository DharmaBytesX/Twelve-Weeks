#include "exe-build.hpp"

#include "log.hpp"

#include <windows.h>
#include <atomic>

namespace exebuild {

	namespace {

		struct Row { uint32_t steam, l; };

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

		constexpr uint32_t kSteamStamp = 0x687DF976, kSteamSize = 0x9A68000;
		constexpr uint32_t kLStamp = 0x687DFAA4, kLSize = 0x9AA0000;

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
			if (stamp == kSteamStamp && size == kSteamSize) return Kind::Steam;
			if (stamp == kLStamp && size == kLSize) return Kind::NoAvx2;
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
		default: return "unknown";
		}
	}

	uint32_t ImageSize() {
		Current();
		return s_size.load(std::memory_order_relaxed);
	}

	uint32_t Rva(uint32_t steamRva) {
		if (Current() != Kind::NoAvx2) return steamRva;
		size_t lo = 0, hi = sizeof(kRowsL) / sizeof(kRowsL[0]);
		while (lo < hi) {
			const size_t mid = (lo + hi) / 2;
			if (kRowsL[mid].steam < steamRva) lo = mid + 1;
			else hi = mid;
		}
		if (lo < sizeof(kRowsL) / sizeof(kRowsL[0]) && kRowsL[lo].steam == steamRva) return kRowsL[lo].l;
		if (!s_missLogged.exchange(true))
			TO1_LOG("[exebuild] tlou-ii-l.exe: no row for tlou-ii.exe RVA 0x%x (exe-l-map.inc)\n", steamRva);
		return 0;
	}

	uint32_t RowCount() { return static_cast<uint32_t>(sizeof(kRowsL) / sizeof(kRowsL[0])); }
}
