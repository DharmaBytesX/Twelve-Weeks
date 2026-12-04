#include "keybind.hpp"

#include "log.hpp"

#include "engine/lobby.hpp"
#include "engine/padinject.hpp"
#include "engine/script.hpp"
#include "engine/text-input.hpp"
#include "engine/window.hpp"
#include "sid/sid.hpp"

#include <cstdio>
#include <cstring>

namespace engine::keybind {

    namespace {

        int      g_ptt = 0;
        int      g_mark = 0;
        uint64_t g_gateUntil = 0;
        uint8_t  g_mdown = 0;
        bool     g_was = false;

        struct KeyNameEntry {
            int         vk;
            const char* name;
        };

        constexpr KeyNameEntry kKeyNames[] = {
            { VK_MBUTTON,     "MOUSE 3"      },
            { VK_XBUTTON1,    "MOUSE 4"      },
            { VK_XBUTTON2,    "MOUSE 5"      },
            { VK_RBUTTON,     "MOUSE 2"      },
            { VK_CAPITAL,     "CAPS LOCK"    },
            { VK_SPACE,       "SPACE"        },
            { VK_RETURN,      "ENTER"        },
            { VK_TAB,         "TAB"          },
            { VK_SHIFT,       "SHIFT"        },
            { VK_LSHIFT,      "LEFT SHIFT"   },
            { VK_RSHIFT,      "RIGHT SHIFT"  },
            { VK_CONTROL,     "CTRL"         },
            { VK_LCONTROL,    "LEFT CTRL"    },
            { VK_RCONTROL,    "RIGHT CTRL"   },
            { VK_MENU,        "ALT"          },
            { VK_LMENU,       "LEFT ALT"     },
            { VK_RMENU,       "RIGHT ALT"    },
            { VK_UP,          "UP"           },
            { VK_DOWN,        "DOWN"         },
            { VK_LEFT,        "LEFT"         },
            { VK_RIGHT,       "RIGHT"        },
            { VK_INSERT,      "INSERT"       },
            { VK_HOME,        "HOME"         },
            { VK_END,         "END"          },
            { VK_PRIOR,       "PAGE UP"      },
            { VK_NEXT,        "PAGE DOWN"    },
            { VK_NUMPAD0,     "NUM 0"        },
            { VK_OEM_3,       "`"            },
            { VK_OEM_MINUS,   "-"            },
            { VK_OEM_PLUS,    "="            },
            { VK_OEM_4,       "["            },
            { VK_OEM_6,       "]"            },
            { VK_OEM_5,       "\\"           },
            { VK_OEM_1,       ";"            },
            { VK_OEM_7,       "'"            },
            { VK_OEM_COMMA,   ","            },
            { VK_OEM_PERIOD,  "."            },
            { VK_OEM_2,       "/"            },
        };

        constexpr const char* kDigitNames[10] = {
            "zero", "one", "two", "three", "four",
            "five", "six", "seven", "eight", "nine"
        };

    } // namespace

    void KeyName(int vk, char* out, int n)
    {
        if (!out || n <= 0) return;

        for (const KeyNameEntry& e : kKeyNames) {
            if (e.vk == vk) {
                std::snprintf(out, static_cast<size_t>(n), "%s", e.name);
                return;
            }
        }

        if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z')) {
            std::snprintf(out, static_cast<size_t>(n), "%c", vk);
            return;
        }

        if (vk >= VK_F1 && vk <= VK_F24) {
            std::snprintf(out, static_cast<size_t>(n), "F%d", vk - VK_F1 + 1);
            return;
        }

        if (vk > VK_NUMPAD0 && vk <= VK_NUMPAD9) {
            std::snprintf(out, static_cast<size_t>(n), "NUM %d", vk - VK_NUMPAD0);
            return;
        }

        char text[48] = "";
        const UINT scan = ::MapVirtualKeyA(static_cast<UINT>(vk), 0 /* MAPVK_VK_TO_VSC */);
        if (scan && ::GetKeyNameTextA(static_cast<LONG>(scan << 16), text, sizeof text) > 0) {
            for (char* p = text; *p; ++p) {
                if (*p >= 'a' && *p <= 'z') *p = static_cast<char>(*p - 32);
            }
            std::snprintf(out, static_cast<size_t>(n), "%s", text);
            return;
        }

        std::snprintf(out, static_cast<size_t>(n), "KEY 0x%02X", vk);
    }

    bool KeyGlyph(int vk, char* out, int n)
    {
        if (!out || n <= 0) return false;

        const char* name = nullptr;
        char one[2] = { 0, 0 };

        // `kb_glyph`; arrows / END / F13+ have no glyph and fall back to key name.
        switch (vk) {
        case VK_SPACE:  name = "space";     break;
        case VK_RETURN: name = "enter";     break;
        case VK_TAB:    name = "tab";       break;
        case VK_ESCAPE: name = "esc";       break;
        case VK_BACK:   name = "backspace"; break;
        default:        break;
        }

        if (!name && vk >= 'A' && vk <= 'Z') {
            one[0] = static_cast<char>(vk - 'A' + 'a');
            name = one;
        }

        if (!name && vk >= '0' && vk <= '9') {
            name = kDigitNames[vk - '0'];
        }

        if (!name) return false;

        std::snprintf(out, static_cast<size_t>(n), "pc/html/pc/%s.svg", name);
        return true;
    }

    int PttVk() { return g_ptt ? g_ptt : VK_SPACE; }
    int MarkVk() { return g_mark; }

    void SetPttVk(int vk) { g_ptt = vk; }
    void SetMarkVk(int vk) { g_mark = vk; }

    bool GateActive(uint64_t now) { return now < g_gateUntil || g_mdown != 0; }
    uint64_t GateUntil() { return g_gateUntil; }

    void NoteGate(uint64_t until)
    {
        if (until > g_gateUntil) g_gateUntil = until;
    }

    bool NoteKeybindMouse(bool gate, uint16_t& flags, uint8_t& mdown, int b)
    {
        const uint16_t down = static_cast<uint16_t>(1u << (2 * b));
        const uint16_t up   = static_cast<uint16_t>(2u << (2 * b));
        bool eat = false;

        if (gate && (flags & down)) {
            flags &= static_cast<uint16_t>(~down);
            mdown |= static_cast<uint8_t>(1u << b);
            eat = true;
        }

        if ((flags & up) && (mdown & static_cast<uint8_t>(1u << b))) {
            flags &= static_cast<uint16_t>(~up);
            mdown &= static_cast<uint8_t>(~(1u << b));
            eat = true;
        }

        return eat;
    }

    void Tick(uint64_t now)
    {
        (void)now;

        // MARK key -> flashlight-toggle ~120 ms, focused, not typing in chat.
        // `engine::padinject` injects the engine command.
        const int vk = MarkVk();
        const bool down = vk
            && engine::window::Focused()
            && engine::text_input::Holder() != engine::text_input::Owner::Chat
            && engine::lobby::Substate() == engine::lobby::kSubstateInMatch
            && (::GetAsyncKeyState(vk) & 0x8000);

        if (down && !g_was) {
            engine::padinject::Press("flashlight-toggle", 120);
        }
        g_was = down;
    }

    void Reset()
    {
        g_ptt = 0;
        g_mark = 0;
        g_gateUntil = 0;
        g_mdown = 0;
        g_was = false;
    }

} // namespace engine::keybind
