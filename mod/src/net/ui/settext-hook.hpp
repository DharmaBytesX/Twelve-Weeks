#pragma once

#include <cstdint>

// Native twin of the ext's pinned settext hooks (t2r-ext.c install_settext_twin
// + install_hudtext_twin). Both setters are detoured with safetyhook only when
// the ext is absent and the exact build-1.6.10721 prologue is present; a game
// update fails closed. The menu hook routes every write through the shared
// engine::widget text observers first (SEARCHING rows), then applies the
// ext's 0 LP / requeue / lobby-header swaps and its localisation pass. The HUD
// hook applies localisation (the native scoreboard/HUD owner already writes its
// own double-buffered text, so the ext's hidden-twin routing is not copied) and
// honours the ext's t2r-no-hud-settext-twin.txt opt-out.
//
// Install() is called once per frame after NetTick() so ExtLoaded() has settled;
// it is idempotent. Missing widgets / assets stay inert.

namespace net::ui::settext_hook {

    void Install();
    void Reset();

    // friends13 publishes the lobby header here instead of writing winmm's
    // per-frame "n / 8" handle directly: the hook swaps every write to this
    // widget while a persistent lobby owns the search.
    void SetLobbyCount(uint64_t widget, const char* text);
    void ClearLobbyCount();

} // namespace net::ui::settext_hook
