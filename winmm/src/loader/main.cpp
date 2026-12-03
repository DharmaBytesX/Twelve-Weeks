#include "config.hpp"
#include "boot.hpp"
#include "winmm-proxy.hpp"

#include "engine/memory.hpp"
#include "net-patches.hpp"
#include "log.hpp"
#include "exe-build.hpp"

#include <windows.h>
#include <cstdio>

namespace proclimit { void Apply(); }
namespace geoslots { void Apply(); }
namespace actorslots { void Apply(); }
namespace meshpools { void Apply(); }
namespace enginetables { void Apply(); }
#if T2R_LEVEL_HEAP
namespace levelheap { void Apply(); }
#endif

static void OpenConsole() {
#ifdef TO1_DEBUG
	if (!AllocConsole()) return;
	FILE* f{};
	freopen_s(&f, "CONOUT$", "w", stdout);
	freopen_s(&f, "CONOUT$", "w", stderr);
	freopen_s(&f, "CONIN$", "r", stdin);
	SetConsoleTitleA(PROJECT_NAME);
	to1log::Init();
#endif
}

static BOOL Initialize(HMODULE self) {
	HMODULE game = GetModuleHandleA(nullptr);

	// Steam tlou-ii.exe as before (also an unknown build of that name). Every other exe only when exe-l-map.inc has all its addresses
	const std::string name = Utility::memory::get_module_name(game);
	const bool unknown = exebuild::Current() == exebuild::Kind::Unknown;
	if (!(name == GAME_MODULE_NAME && (unknown || exebuild::Ready())) && !(name == GAME_MODULE_NAME_L && exebuild::Ready()))
		return FALSE;

	g_base = reinterpret_cast<uintptr_t>(game);

	OpenConsole();
	TO1_LOG("%s loading... (%s)\n", PROJECT_NAME, exebuild::Name());

	if (!boot::InitCore(game, self))
		return FALSE;

	NetPatch();

	TO1_LOG("%s initialized.\n", PROJECT_NAME);
	return TRUE;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID) {
	if (reason == DLL_PROCESS_ATTACH) {
		DisableThreadLibraryCalls(hModule);
#if T2R_LEVEL_HEAP
		levelheap::Apply();         // before anything of the engine runs (memory map rows; checks the exe itself)
#endif
		geoslots::Apply();          // engine geometry table 5000 -> 8072 slots before the engine makes it (src/loader/geo-slots.cpp)
		actorslots::Apply();        // actor lines per level 512 -> 896 before the engine reads its level list (src/loader/actor-slots.cpp)
		meshpools::Apply();         // skinning models 16384 -> 32768 before the engine makes its mesh pools (src/loader/mesh-pools.cpp)
		enginetables::Apply();      // load list 1194 -> 1450, bounding boxes 1500 -> 3548 before the engine makes them (src/loader/engine-tables.cpp)
		proclimit::Apply();         // engine process limit 10000 -> 16000 before the boot code reads it (src/loader/proc-limit.cpp)
		winmm_proxy::ResolveReal();
		Initialize(hModule);
	}
	return TRUE;
}
