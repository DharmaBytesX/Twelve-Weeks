#pragma once

#include <windows.h>

namespace boot {
	bool InitCore(HMODULE gameModule, HMODULE selfModule);
	void TickExt();   // t2r-ext.dll loader + per-frame t2r_tick() (called from net::gui2::UpdateMenu)
}

extern bool s_debugMenuOpen;
extern int  g_forcePlayerSkel;
