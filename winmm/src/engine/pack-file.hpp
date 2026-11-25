#pragma once

// The mod data pack in a file beside winmm.dll (t2r-maps/main/t2r-data.bin) instead of inside the image, plus the
// Part I side data (t2r-maps/part1/part1.dat) mapped contiguously behind it. Source port of the byte-patched
// client's loader cave (tools/features/pack_file.py, section .t2rps v2); same files, checks, messages and
// descriptor, so tools/ext/p1side.h and the launcher work unchanged.
//
// The build stamps the data build's values (payload size, FNV, sampled FNV, build id, Part I size) into the
// descriptor's config block after linking (tools/winmm_abi/stamp_pack.py): a winmm only accepts the data file of
// its own build.

#include <Windows.h>
#include <cstdint>

namespace engine::packfile {

#pragma pack(push, 1)
	// Section .t2rps. Offsets are the v1.08 cave's (pack_file.py OFF_*); the ext reads +0x00 .. +0x4C.
	struct Descriptor {
		uint32_t magic;          // +0x00 'P1SD'
		uint32_t version;        // +0x04 2
		uint32_t status;         // +0x08 Part I: 0 none baked, 1 mapped, 2 absent, 3 failed
		uint32_t layout;         // +0x0C 1 view1 + reserved hole, 3 full map
		uint32_t step;           // +0x10 Part I failure step
		uint32_t err;            // +0x14 GetLastError or 0xFFFF000n
		uint64_t size1;          // +0x18 main payload bytes
		uint64_t size2;          // +0x20 Part I bytes (baked)
		uint64_t base;           // +0x28 view base
		uint64_t ptr;            // +0x30 payload pointer handed to the archive
		uint64_t delta;          // +0x38 payload offset inside its first 64 KiB view
		uint64_t actual;         // +0x40 part1.dat size on disk
		uint32_t mainStatus;     // +0x48 0 not run, 1 mapped, 3 failed
		uint32_t mainStep;       // +0x4C main failure step
		uint32_t cache;          // +0x50 t2r-data.ok: 1 hit, 2 full check + record written, 3 full check, record not written
		uint32_t pad54;
		uint64_t pad58;
		uint64_t cfgSize2;       // +0x60 config: Part I bytes (0 = no Part I data in this build)
		uint8_t  cfgId[16];      // +0x68 config: build id (sha256(payload)[:16]) of t2r-data.bin and part1.dat
		uint8_t  pad78[0x28];
		uint64_t cfgSize1;       // +0xA0 config: main payload bytes (0 = not stamped)
		uint64_t cfgFnv;         // +0xA8 config: FNV-1a-64 of the payload
		uint64_t cfgDelta;       // +0xB0 config: payload offset inside its first 64 KiB view
		uint64_t cfgSampledFnv;  // +0xB8 config: FNV over 4 KiB samples (one per 64 MiB + the last 4 KiB)
		uint32_t stampMagic;     // +0xC0 'T2PS' once tools/winmm_abi/stamp_pack.py wrote the config
		uint32_t stampVersion;   // +0xC4 1
	};
#pragma pack(pop)
	static_assert(sizeof(Descriptor) == 0xC8, ".t2rps descriptor size");

	constexpr uint32_t kMagic = 0x44533150;       // 'P1SD'
	constexpr uint32_t kStampMagic = 0x53503254;  // 'T2PS'

	// Maps the data file (and Part I) and checks it against the stamped config. On success: *payload = first payload
	// byte (encrypted, as the T2ME payload was), *size = main + Part I bytes. Any failure of the main file shows the
	// "update with the launcher" box and ends the process (as the cave did); a Part I failure only leaves the hole
	// behind the main view reserved and the status for the ext.
	bool Map(HMODULE self, const uint8_t** payload, uint64_t* size);
}
