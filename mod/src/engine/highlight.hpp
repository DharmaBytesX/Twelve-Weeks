#pragma once
#include <cstdint>
// Native `highlight_hook`: hook character-highlight (FUN_18000bd50) and apply
// helpcall glow / teammate outline. `engine::highlight`.
namespace engine::highlight {
    void Install();
    void Reset();
    bool Installed();
    // `t2r-always-outline`, `t2r-no-mark-style`, `t2r-no-tags`.
    bool AlwaysOutline();
    bool NoMarkStyle();
}
