#pragma once

// Which game exe this process runs. Steam ships two builds of 1.6.10721 from the same source:
//   tlou-ii.exe    PE stamp 0x687DF976, SizeOfImage 0x9A68000 (AVX2)
//   tlou-ii-l.exe  PE stamp 0x687DFAA4, SizeOfImage 0x9AA0000 (no AVX2 / BMI2 / FMA; Steam starts it on CPUs without AVX2)
// Same code, but every function and global sits somewhere else. Every exe RVA in this source is a tlou-ii.exe one,
// written as T2R_RVA(0x...): on tlou-ii-l.exe it is looked up in exe-l-map.inc (tools/winmm_abi/exe_l_rva.py writes
// it from exe_l_rva.tsv and checks that every T2R_RVA literal of the source has a row). Scan patterns need no table:
// engine/patterns.hpp wildcards the bytes that differ between the two builds.

#include <cstdint>

namespace exebuild {

	enum class Kind : uint8_t { Steam, NoAvx2, Unknown };

	// from the PE header of the process exe; cheap after the first call (safe at DLL_PROCESS_ATTACH)
	Kind Current();
	const char* Name();                 // "tlou-ii.exe 687df976" / "tlou-ii-l.exe 687dfaa4" / "unknown"
	uint32_t ImageSize();               // SizeOfImage of the running exe

	// tlou-ii.exe RVA -> RVA in the running exe. Steam and unknown builds get the value back unchanged (the
	// behaviour before this table existed). A tlou-ii-l.exe RVA without a row is logged once and returns 0.
	uint32_t Rva(uint32_t steamRva);

	// rows of the -l table that the source uses (for the boot log / tests)
	uint32_t RowCount();
}

#define T2R_RVA(x) (::exebuild::Rva(static_cast<uint32_t>(x)))
