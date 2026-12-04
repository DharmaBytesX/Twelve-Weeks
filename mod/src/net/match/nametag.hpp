#pragma once
#include <cstdint>
#include <cstddef>
// Native nametag + `hc_draw` consumer of `net::helpcall::GlowOf`. 
// `tag_project` world->screen + plain marker when `t2r-no-tags`. 
namespace net::match::nametag {
    bool TagProject(const float c[4], float& sx, float& sy, float* scale);
    // `tag_project` + edge clamp + `tag_screen`. 1280x720. `edge` set when pinned.
    bool TagScreen(const float c[4], float& sx, float& sy, bool* edge, float* scale = nullptr);
    bool CamPosDir(float pos[3], float dir[3]);   // `cam_pos_dir` via render_camera
    float FovDeg();
    // one-frame camera lead (`ih_cam_frame` + `ih_lead_point`). `t2r-int-mk-no-lead.txt`.
    void CamFrame();
    void LeadPoint(const float p[3], float q[3]);                               // `camera-get-fov-degrees`
    bool NoTags();
    bool NoTagLos();
    void Tick(uint64_t now);
    void Reset();
    void TagLine(char* out, size_t n, float dist, bool help);
}
