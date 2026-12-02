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

	// tlou-ii.exe as before; tlou-ii-l.exe only as the build exe-l-map.inc was made for (stamp 687dfaa4)
	const std::string name = Utility::memory::get_module_name(game);
	if (name != GAME_MODULE_NAME && !(name == GAME_MODULE_NAME_L && exebuild::Current() == exebuild::Kind::NoAvx2))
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
		proclimit::Apply();         // engine process limit 10000 -> 16000 before the boot code reads it (src/loader/proc-limit.cpp)
		winmm_proxy::ResolveReal();
		Initialize(hModule);
	}
	return TRUE;
}
