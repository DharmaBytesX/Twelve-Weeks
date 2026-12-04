#pragma once
#include <cstdint>
#include <cstddef>
// Native nametag + `hc_draw` consumer of `net::helpcall::GlowOf`. 
// `tag_project` world->screen + plain marker when `t2r-no-tags`. 
namespace net::match::nametag {
    bool TagProject(const float c[4], float& sx, float& sy, float* scale);
    bool NoTags();
    bool NoTagLos();
    void Tick(uint64_t now);
    void Reset();
    void TagLine(char* out, size_t n, float dist, bool help);
}
