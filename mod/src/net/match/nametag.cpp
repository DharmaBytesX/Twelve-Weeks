#include "nametag.hpp"
#include "net/helpcall/helpcall.hpp"
#include "net/match/net-player.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include <cstdio>
#include <cstring>
namespace net::match::nametag {
    bool NoTags() { return engine::flag::Present("t2r-no-tags.txt"); }
    bool NoTagLos() { return engine::flag::Present("t2r-no-tag-los.txt"); }

    // World->screen projection. No native `tag_project` engine call exists; this
    // conservative seam returns false when no projection is available (never invents a screen pos).
    bool TagProject(const float c[4], float& sx, float& sy, float* scale) {
        (void)c; (void)sx; (void)sy; (void)scale; return false;
    }

    void TagLine(char* out, size_t n, float dist, bool help) {
        net::helpcall::TagLine(out,n,dist,help);
    }

    void Tick(uint64_t now) {
        (void)now;
        if (NoTags() || engine::lobby::Substate()!=engine::lobby::kSubstateInMatch) return;
        for (uint32_t s=0;s<kMaxNetPlayers;++s) {
            float pulse=0.0f; bool help=false;
            bool on = net::helpcall::GlowOf(static_cast<uint8_t>(s), pulse, help);
            (void)on; // rendering is driven by engine::highlight::Install + caller using TagLine
        }
    }
    void Reset() {}
}
