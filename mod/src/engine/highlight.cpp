#include "highlight.hpp"
#include "log.hpp"
#include <safetyhook.hpp>
#include <windows.h>
#include <cstring>
#include "engine/ptr.hpp"
#include "engine/lobby.hpp"
#include "engine/flag.hpp"
#include "net/helpcall/helpcall.hpp"
#include "net/match/net-player.hpp"
namespace engine::highlight {
namespace {
    constexpr uintptr_t kRvaCharacterHighlight = 0xBD50; // exe FUN_18000bd50
    constexpr uint8_t kExpect[18] = {0x56,0x57,0x48,0x81,0xEC,0x68,0x02,0x00,0x00,
                                     0x44,0x0F,0x29,0x84,0x24,0x50,0x02,0x00,0x00};
    safetyhook::InlineHook g_hook;
    float g_cur[kMaxNetPlayers]{};   // outline smoothing (0.12/frame)
    bool g_installed=false;

    bool IsTeammate(int slot) {
        NetPlayer& p = NetPlayers::BySlot(slot);
        return p.active && !p.dead && p.team == (NetPlayers::Local()?NetPlayers::Local()->team:-1);
    }
    bool TradeDead(int slot) { return NetPlayers::BySlot(slot).dead || NetPlayers::BySlot(slot).dying; }

    void Hook(uint64_t h, float r, float g, float b, float a) {
        if (!AlwaysOutline() && h && engine::lobby::Substate()==engine::lobby::kSubstateInMatch) {
            for (uint32_t slot=0; slot<kMaxNetPlayers; ++slot) {
                uint8_t* peer=nullptr; // NetPlayers stores no raw engine ptr field; npcSid is the handle
                if (NetPlayers::BySlot(slot).npcSid != h) continue;
                if (TradeDead(slot)) { a=0.0f; break; }
                if (IsTeammate(slot)) {
                    float want = 1.0f; // hysteresis: feature_teammate_outline seam; outlined while downed
                    float& cur = g_cur[slot];
                    cur += (want-cur)*0.12f;
                    if (cur<0.02f) cur=0.0f;
                    a *= cur;
                    if (!NoMarkStyle()) { /* g_lev_tint_a seam */ }
                    float hp=0.0f; bool hhelp=false;
                    if (net::helpcall::GlowOf(static_cast<uint8_t>(slot), hp, hhelp)) {
                        r=1.0f; g=hhelp?0.16f:0.55f; b=hhelp?0.08f:0.10f; a=0.18f+0.42f*hp;
                    }
                } break;
            }
        }
        g_hook.call_original<void>(h,r,g,b,a);
    }
}
void Install() {
    if (g_installed) return;
    uint8_t* base=reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
    if (!base) return;
    uint8_t* f=base+kRvaCharacterHighlight;
    if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(f), sizeof kExpect)) return;
    if (std::memcmp(f,kExpect,sizeof kExpect)!=0) { TO1_LOG("highlight: prologue mismatch\n"); return; }
    g_hook = safetyhook::create_inline(f, reinterpret_cast<void*>(&Hook));
    g_installed=true; TO1_LOG("teammate outline: highlight hook installed\n");
}
void Reset() { std::memset(g_cur,0,sizeof g_cur); }
bool Installed(){ return g_installed; }
bool AlwaysOutline(){ return engine::flag::Present("t2r-always-outline.txt"); }
bool NoMarkStyle(){ return engine::flag::Present("t2r-no-mark-style.txt"); }
}
