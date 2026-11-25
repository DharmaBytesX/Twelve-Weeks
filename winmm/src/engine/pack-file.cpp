// t2r-data.bin / part1.dat loader (see pack-file.hpp). Step numbers, error codes and messages are the v1.08 cave's
// (tools/features/pack_file.py), so a player's "code SS-EEEEEEEE" means the same on both builds.

#include "engine/pack-file.hpp"
#include "log.hpp"

#include <cstring>
#include <initializer_list>

namespace engine::packfile {

#pragma section(".t2rps", read, write)
	// volatile: winmm reads the stamped config only through this object; the ext and the stamp tool find it by
	// section name, so the optimizer must keep it (and the section) whole.
	__declspec(allocate(".t2rps")) volatile Descriptor g_desc = { kMagic, 2 };

	namespace {

		constexpr uint64_t kHeader = 0x10000;         // payload offset in t2r-data.bin
		constexpr uint64_t kView = 0x10000;           // allocation granularity the views are cut on
		constexpr uint64_t kSample = 4096;
		constexpr uint64_t kSampleStep = 0x4000000;
		constexpr uint32_t kDataMagic = 0x44523254;   // 'T2RD'
		constexpr uint32_t kOkMagic = 0x4B4F3254;     // 'T2OK'
		constexpr uint64_t kFnvOffset = 0xCBF29CE484222325ull;
		constexpr uint64_t kFnvPrime = 0x100000001B3ull;
		constexpr int kMapTries = 8;

		const wchar_t kDataFile[] = L"t2r-maps\\main\\t2r-data.bin";
		const wchar_t kOkFile[] = L"t2r-maps\\main\\t2r-data.ok";
		const wchar_t kSideFile[] = L"t2r-maps\\part1\\part1.dat";

		const char kMsgMissing[] =
			"Twelve Weeks cannot start: the mod data file is missing.\r\n\r\n"
			"t2r-maps\\main\\t2r-data.bin (next to winmm.dll in the game folder)\r\n\r\n"
			"Open the Twelve Weeks launcher and press Play (or Settings > Files > REPAIR INSTALL). The launcher puts the file back.";
		const char kMsgStale[] =
			"Twelve Weeks cannot start: the mod data file does not belong to this winmm.dll (it is from an older or newer update).\r\n\r\n"
			"t2r-maps\\main\\t2r-data.bin\r\n\r\n"
			"Open the Twelve Weeks launcher and press Play (or Settings > Files > REPAIR INSTALL) to update both files.";
		const char kMsgBad[] =
			"Twelve Weeks cannot start: the mod data file could not be read or is damaged.\r\n\r\n"
			"t2r-maps\\main\\t2r-data.bin\r\n\r\n"
			"Open the Twelve Weeks launcher and press Settings > Files > REPAIR INSTALL, then Play again. "
			"If this comes back, check the drive and the antivirus quarantine.";

#pragma pack(push, 1)
		struct OkRecord {                             // t2r-data.ok, 0x30 bytes
			uint32_t magic;
			uint32_t version;
			uint8_t id[16];
			uint64_t fileSize;
			uint64_t writeTime;
			uint64_t fnv;
		};
		struct DataHeader {                           // first bytes of t2r-data.bin (pack_file.data_header)
			uint32_t magic;
			uint32_t version;
			uint64_t size1;
			uint64_t fnv;
			uint8_t id[16];
			uint64_t headerSize;
			uint64_t delta;
		};
#pragma pack(pop)
		static_assert(sizeof(OkRecord) == 0x30, "t2r-data.ok record size");
		static_assert(sizeof(DataHeader) == 0x38, "t2r-data.bin header size");

		Descriptor& D() { return const_cast<Descriptor&>(g_desc); }

		uint64_t FnvQwords(uint64_t h, const uint8_t* p, uint64_t qwords) {
			for (uint64_t i = 0; i < qwords; ++i) {
				uint64_t w;
				memcpy(&w, p + 8 * i, 8);
				h = (h ^ w) * kFnvPrime;
			}
			return h;
		}

		uint64_t FnvFull(const uint8_t* p, uint64_t n) {
			uint64_t h = FnvQwords(kFnvOffset, p, n / 8);
			for (uint64_t i = n & ~7ull; i < n; ++i)
				h = (h ^ p[i]) * kFnvPrime;
			return h;
		}

		uint64_t FnvSampled(const uint8_t* p, uint64_t n) {
			uint64_t h = kFnvOffset;
			for (uint64_t o = 0; o + kSample <= n; o += kSampleStep)
				h = FnvQwords(h, p + o, kSample / 8);
			return FnvQwords(h, p + n - kSample, kSample / 8);
		}

		[[noreturn]] void Fatal(uint32_t step, uint32_t err, const char* msg) {
			Descriptor& d = D();
			d.mainStep = step;
			d.err = err;
			d.mainStatus = 3;
			char title[] = "Twelve Weeks - code 00-00000000";
			const char* hex = "0123456789ABCDEF";
			title[20] = hex[(step >> 4) & 15];
			title[21] = hex[step & 15];
			for (int i = 0; i < 8; ++i)
				title[23 + i] = hex[(err >> (28 - 4 * i)) & 15];
			TO1_LOG("[pack] FATAL step %u err %08X\n", step, err);
			MessageBoxA(nullptr, msg, title, MB_OK | MB_ICONERROR | MB_SETFOREGROUND | MB_TOPMOST);
			TerminateProcess(GetCurrentProcess(), 0x7E);
			for (;;) Sleep(INFINITE);
		}

		[[noreturn]] void FatalLastError(uint32_t step) { Fatal(step, GetLastError(), kMsgBad); }

		HANDLE OpenRead(const wchar_t* path) {
			return CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
				OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
		}

		struct Ctx {
			wchar_t path[520]{};
			size_t dirLen = 0;
			HANDLE hData = INVALID_HANDLE_VALUE, hSide = INVALID_HANDLE_VALUE;
			HANDLE mapData = nullptr, mapSide = nullptr;
			uint64_t size1 = 0, size2 = 0, delta = 0, view1Len = 0, total = 0, dataFileSize = 0;
			uint8_t* view1 = nullptr;

			const wchar_t* Name(const wchar_t* rel) {
				size_t n = wcslen(rel);
				memcpy(path + dirLen, rel, (n + 1) * sizeof(wchar_t));
				return path;
			}
			void Close() {
				for (HANDLE* h : { &hData, &hSide })
					if (*h != INVALID_HANDLE_VALUE) { CloseHandle(*h); *h = INVALID_HANDLE_VALUE; }
				for (HANDLE* h : { &mapData, &mapSide })
					if (*h) { CloseHandle(*h); *h = nullptr; }
			}
			uint8_t* MapView1(void* at) {
				return static_cast<uint8_t*>(MapViewOfFileEx(mapData, FILE_MAP_READ, 0, static_cast<DWORD>(kHeader), view1Len, at));
			}
		};

		void* ReserveHole(uint64_t len) {
			void* p = VirtualAlloc(nullptr, len, MEM_RESERVE, PAGE_NOACCESS);
			if (p) VirtualFree(p, 0, MEM_RELEASE);
			return p;
		}

		// Part I usable: view1 + view2 back to back. Returns false (status set) when it is not.
		bool MapWithSide(Ctx& c) {
			Descriptor& d = D();
			d.status = 3;
			HANDLE h = OpenRead(c.Name(kSideFile));
			if (h == INVALID_HANDLE_VALUE) {
				const DWORD e = GetLastError();
				d.err = e;
				d.step = 5;
				if (e == ERROR_FILE_NOT_FOUND || e == ERROR_PATH_NOT_FOUND) d.status = 2;
				return false;
			}
			c.hSide = h;
			LARGE_INTEGER sz{};
			if (!GetFileSizeEx(h, &sz)) { d.step = 6; d.err = GetLastError(); return false; }
			d.actual = static_cast<uint64_t>(sz.QuadPart);
			if (static_cast<uint64_t>(sz.QuadPart) - 16 != c.size2) { d.step = 6; d.err = 0xFFFF0003; return false; }
			c.mapSide = CreateFileMappingW(h, nullptr, PAGE_READONLY, 0, 0, nullptr);
			if (!c.mapSide) { d.step = 7; d.err = GetLastError(); return false; }
			for (int i = 0; i < kMapTries; ++i) {
				auto* at = static_cast<uint8_t*>(ReserveHole(c.total));
				if (!at) { d.step = 8; d.err = GetLastError(); return false; }
				uint8_t* v1 = c.MapView1(at);
				if (!v1) continue;
				auto* v2 = static_cast<uint8_t*>(MapViewOfFileEx(c.mapSide, FILE_MAP_READ, 0, 0, 0, at + c.view1Len));
				if (!v2) { UnmapViewOfFile(v1); continue; }
				if (memcmp(v2 + c.size2, const_cast<const uint8_t*>(d.cfgId), 16) != 0) {   // trailer = this build's id
					UnmapViewOfFile(v2);
					UnmapViewOfFile(v1);
					d.step = 7;
					d.err = 0xFFFF0004;
					return false;
				}
				c.view1 = v1;
				d.layout = 3;
				d.status = 1;
				return true;
			}
			d.step = 8;
			d.err = GetLastError();
			return false;
		}

		// Part I not usable: view1 mapped, the hole behind it RESERVED (a read there faults; the ext keeps the Part I maps off).
		void MapWithHole(Ctx& c) {
			for (int i = 0; i < kMapTries; ++i) {
				auto* at = static_cast<uint8_t*>(ReserveHole(c.total));
				if (!at) FatalLastError(8);
				uint8_t* v1 = c.MapView1(at);
				if (!v1) continue;
				if (VirtualAlloc(v1 + c.view1Len, c.total - c.view1Len, MEM_RESERVE, PAGE_NOACCESS)) {
					c.view1 = v1;
					D().layout = 1;
					return;
				}
				UnmapViewOfFile(v1);
			}
			FatalLastError(8);
		}

		// 5b: the cache record says this exact file (id, size, write time) passed the full check before.
		bool CacheHit(Ctx& c, uint64_t writeTime) {
			HANDLE h = OpenRead(c.Name(kOkFile));
			if (h == INVALID_HANDLE_VALUE) return false;
			OkRecord r{};
			DWORD got = 0;
			const BOOL ok = ReadFile(h, &r, sizeof r, &got, nullptr);
			CloseHandle(h);
			const Descriptor& d = D();
			return ok && got == sizeof r && r.magic == kOkMagic && r.version == 1 &&
				memcmp(r.id, const_cast<const uint8_t*>(d.cfgId), 16) == 0 && r.fileSize == c.dataFileSize &&
				r.writeTime != 0 && r.writeTime == writeTime && r.fnv == d.cfgFnv;
		}

		void WriteRecord(Ctx& c, uint64_t writeTime) {
			Descriptor& d = D();
			d.cache = 3;
			if (!writeTime) return;
			OkRecord r{ kOkMagic, 1 };
			memcpy(r.id, const_cast<const uint8_t*>(d.cfgId), 16);
			r.fileSize = c.dataFileSize;
			r.writeTime = writeTime;
			r.fnv = d.cfgFnv;
			HANDLE h = CreateFileW(c.Name(kOkFile), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
			if (h == INVALID_HANDLE_VALUE) return;   // read-only folder: the next boot does the full check again
			DWORD put = 0;
			if (WriteFile(h, &r, sizeof r, &put, nullptr)) d.cache = 2;
			CloseHandle(h);
		}
	}

	bool Map(HMODULE self, const uint8_t** payload, uint64_t* size) {
		Descriptor& d = D();
		Ctx c;
		if (d.stampMagic != kStampMagic || d.cfgSize1 < kSample) {
			// a winmm that was never stamped with its data build: refuse like a stale data file
			TO1_LOG("[pack] winmm.dll carries no data build stamp (tools/winmm_abi/stamp_pack.py)\n");
			Fatal(7, 0xFFFF0007, kMsgStale);
		}
		c.size1 = d.size1 = d.cfgSize1;
		c.size2 = d.size2 = d.cfgSize2;
		c.delta = d.delta = d.cfgDelta;
		c.view1Len = c.delta + c.size1;
		c.total = c.view1Len + ((c.size2 + 16 + 0xFFFF) & ~0xFFFFull);
		d.mainStatus = 3;

		// 2. winmm.dll path -> its directory
		const DWORD n = GetModuleFileNameW(self, c.path, 520);
		if (n == 0 || n >= 440) FatalLastError(2);
		size_t k = n;
		while (k && c.path[k - 1] != L'\\') --k;
		if (!k) FatalLastError(2);
		c.dirLen = k;

		// 3. the data file: present, right size, header of this build
		c.hData = OpenRead(c.Name(kDataFile));
		if (c.hData == INVALID_HANDLE_VALUE) {
			const DWORD e = GetLastError();
			Fatal(3, e, (e == ERROR_FILE_NOT_FOUND || e == ERROR_PATH_NOT_FOUND) ? kMsgMissing : kMsgBad);
		}
		LARGE_INTEGER sz{};
		if (!GetFileSizeEx(c.hData, &sz)) FatalLastError(6);
		if (static_cast<uint64_t>(sz.QuadPart) != c.view1Len + kHeader + 16) Fatal(6, 0xFFFF0003, kMsgStale);
		c.dataFileSize = static_cast<uint64_t>(sz.QuadPart);
		c.mapData = CreateFileMappingW(c.hData, nullptr, PAGE_READONLY, 0, 0, nullptr);
		if (!c.mapData) FatalLastError(4);
		{
			const auto* h = static_cast<const DataHeader*>(MapViewOfFile(c.mapData, FILE_MAP_READ, 0, 0, 0x1000));
			if (!h) FatalLastError(4);
			const bool same = h->magic == kDataMagic && h->version == 1 && h->size1 == c.size1 && h->delta == c.delta &&
				h->fnv == d.cfgFnv && memcmp(h->id, const_cast<const uint8_t*>(d.cfgId), 16) == 0;
			UnmapViewOfFile(h);
			if (!same) Fatal(7, 0xFFFF0004, kMsgStale);
		}

		// 4. views
		if (c.size2 == 0) {
			c.view1 = c.MapView1(nullptr);
			if (!c.view1) FatalLastError(8);
			d.layout = 3;
		} else {
			if (c.view1Len & 0xFFFF) Fatal(9, 0xFFFF0002, kMsgBad);   // view2 starts on a 64 KiB boundary behind view1
			if (!MapWithSide(c)) {
				if (c.hSide != INVALID_HANDLE_VALUE) { CloseHandle(c.hSide); c.hSide = INVALID_HANDLE_VALUE; }
				if (c.mapSide) { CloseHandle(c.mapSide); c.mapSide = nullptr; }
				MapWithHole(c);
			}
		}
		const uint8_t* body = c.view1 + c.delta;

		// 5a. every boot: sampled FNV
		if (FnvSampled(body, c.size1) != d.cfgSampledFnv) Fatal(10, 0xFFFF0006, kMsgBad);

		// 5b / 5c. full FNV unless the cache record matches this file
		FILETIME wt{};
		GetFileTime(c.hData, nullptr, nullptr, &wt);
		const uint64_t writeTime = (static_cast<uint64_t>(wt.dwHighDateTime) << 32) | wt.dwLowDateTime;
		if (CacheHit(c, writeTime)) {
			d.cache = 1;
		} else {
			if (FnvFull(body, c.size1) != d.cfgFnv) Fatal(10, 0xFFFF0005, kMsgBad);
			// the full pass made every payload page resident: drop them from the working set again (they stay in the
			// file cache), so only what a level load reads becomes resident, like on a cache-hit boot
			VirtualUnlock(c.view1, c.view1Len);
			WriteRecord(c, writeTime);
		}

		d.base = reinterpret_cast<uint64_t>(c.view1);
		d.ptr = reinterpret_cast<uint64_t>(body);
		d.mainStatus = 1;
		c.Close();
		*payload = body;
		*size = c.size1 + c.size2;
		TO1_LOG("[pack] t2r-data.bin mapped: %llu + %llu bytes, Part I status %u, cache %u\n",
			c.size1, c.size2, d.status, d.cache);
		return true;
	}
}
