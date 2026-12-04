#include "nametag.hpp"

#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/render-camera.hpp"
#include "engine/script.hpp"
#include "net/helpcall/helpcall.hpp"
#include "net/match/net-player.hpp"
#include "sid/sid.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::match::nametag {

    inline constexpr float kScreenW = 1280.0f, kScreenH = 720.0f;

    bool NoTags() { return engine::flag::Present("t2r-no-tags.txt"); }
    bool NoTagLos() { return engine::flag::Present("t2r-no-tag-los.txt"); }

    bool CamPosDir(float pos[3], float dir[3])
    {
        if (!pos || !dir) return false;
        return engine::render_camera::Get(pos, dir);
    }

    float FovDeg()
    {
        float fov = 90.0f;
        uint64_t bits = DC::Call<"camera-get-fov-degrees">();
        if (bits != ~0ULL) std::memcpy(&fov, &bits, 4);   // boxed float seam
        if (!(fov > 1.0f && fov < 179.0f)) fov = 90.0f;
        return fov;
    }

    namespace {
        struct CamLead { uint64_t fr=0; bool ok=false; float cp[3]{0,0,0},cd[3]{0,0,1},pp[3]{0,0,0},pd[3]{0,0,1}; } g_lead;
    }

    void CamFrame()
    {
        float cp[3], cd[3];
        bool have = CamPosDir(cp, cd);
        if (have) { const float l=std::sqrt(cd[0]*cd[0]+cd[1]*cd[1]+cd[2]*cd[2]); if(l<1e-4f)have=false; else for(int i=0;i<3;++i)cd[i]/=l; }
        const uint64_t fr = engine::frame::Count();
        bool consec = g_lead.fr && fr - g_lead.fr == 1 && have;
        if (consec) {
            const float c=cd[0]*g_lead.cd[0]+cd[1]*g_lead.cd[1]+cd[2]*g_lead.cd[2];
            const float dx=cp[0]-g_lead.cp[0],dy=cp[1]-g_lead.cp[1],dz=cp[2]-g_lead.cp[2];
            if (c < 0.906f || dx*dx+dy*dy+dz*dz > 4.0f) consec = false;
        }
        if (consec) {
            float pd[3], l=0;
            for (int i=0;i<3;++i){g_lead.pp[i]=2.0f*cp[i]-g_lead.cp[i];pd[i]=2.0f*cd[i]-g_lead.cd[i];l+=pd[i]*pd[i];}
            l=std::sqrt(l);
            if (l>1e-4f){for(int i=0;i<3;++i)g_lead.pd[i]=pd[i]/l;}else consec=false;
        }
        g_lead.ok = consec && !engine::flag::Present("t2r-int-mk-no-lead.txt");
        if (have){std::memcpy(g_lead.cp,cp,12);std::memcpy(g_lead.cd,cd,12);g_lead.fr=fr;}else g_lead.fr=0;
    }

    void LeadPoint(const float p[3], float q[3])
    {
        std::memcpy(q,p,12);
        if(!g_lead.ok)return;
        const float*a=g_lead.pd;const float*b=g_lead.cd;
        float v[3]={p[0]-g_lead.pp[0],p[1]-g_lead.pp[1],p[2]-g_lead.pp[2]};
        float k[3]={a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]};
        const float c=a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
        float sn=std::sqrt(k[0]*k[0]+k[1]*k[1]+k[2]*k[2]); float r[3];
        if(sn>1e-6f){for(int i=0;i<3;++i)k[i]/=sn;const float kv=k[0]*v[0]+k[1]*v[1]+k[2]*v[2];float kx[3]={k[1]*v[2]-k[2]*v[1],k[2]*v[0]-k[0]*v[2],k[0]*v[1]-k[1]*v[0]};for(int i=0;i<3;++i)r[i]=v[i]*c+kx[i]*sn+k[i]*kv*(1.0f-c);}else std::memcpy(r,v,12);
        for(int i=0;i<3;++i)q[i]=g_lead.cp[i]+r[i];
    }

    // `tag_project`: world c -> screen sx/sy (1280x720). `scale` ~ pixels/metre.
    // Conservative: false if no live camera / degenerate projection.
    bool TagProject(const float c[4], float& sx, float& sy, float* scale)
    {
        if (!c) return false;
        float camPos[3], camDir[3];
        if (!CamPosDir(camPos, camDir)) return false;

        // camera forward = +Z; build a minimal right/up basis.
        float fwd[3] = { camDir[0], camDir[1], camDir[2] };
        const float fl = std::sqrt(fwd[0]*fwd[0] + fwd[1]*fwd[1] + fwd[2]*fwd[2]);
        if (fl < 1e-4f) return false;
        for (int i = 0; i < 3; ++i) fwd[i] /= fl;

        float worldUp[3] = { 0.0f, 1.0f, 0.0f };
        float right[3] = { fwd[1]*worldUp[2]-fwd[2]*worldUp[1],
                           fwd[2]*worldUp[0]-fwd[0]*worldUp[2],
                           fwd[0]*worldUp[1]-fwd[1]*worldUp[0] };
        float rl = std::sqrt(right[0]*right[0] + right[1]*right[1] + right[2]*right[2]);
        if (rl < 1e-4f) { right[0] = 1; right[1] = 0; right[2] = 0; rl = 1; }
        for (int i = 0; i < 3; ++i) right[i] /= rl;
        float up[3] = { right[1]*fwd[2]-right[2]*fwd[1],
                        right[2]*fwd[0]-right[0]*fwd[2],
                        right[0]*fwd[1]-right[1]*fwd[0] };

        const float rel[3] = { c[0]-camPos[0], c[1]-camPos[1], c[2]-camPos[2] };
        const float x = rel[0]*right[0] + rel[1]*right[1] + rel[2]*right[2];
        const float y = rel[0]*up[0]    + rel[1]*up[1]    + rel[2]*up[2];
        const float z = rel[0]*fwd[0]   + rel[1]*fwd[1]   + rel[2]*fwd[2];
        if (z < 0.01f) return false;                         // behind camera

        const float fovRad = FovDeg() * 3.14159265358979f / 180.0f;
        const float tanHalf = std::tan(fovRad * 0.5f);
        if (tanHalf < 1e-4f) return false;

        sx = kScreenW * 0.5f + (x / z) * (kScreenW * 0.5f) / tanHalf;
        sy = kScreenH * 0.5f - (y / z) * (kScreenH * 0.5f) / tanHalf;

        if (scale) *scale = (kScreenH * 0.5f) / (z * tanHalf);
        return std::isfinite(sx) && std::isfinite(sy);
    }

    bool TagScreen(const float c[4], float& sx, float& sy, bool* edge, float* scale)
    {
        if (!TagProject(c, sx, sy, scale)) return false;
        bool pinned = sx < 0.0f || sx > kScreenW || sy < 0.0f || sy > kScreenH;
        if (pinned) {
            if (sx < 0.0f) sx = 0.0f; else if (sx > kScreenW) sx = kScreenW;
            if (sy < 0.0f) sy = 0.0f; else if (sy > kScreenH) sy = kScreenH;
        }
        if (edge) *edge = pinned;
        return true;
    }

    void TagLine(char* out, size_t n, float dist, bool help)
    {
        net::helpcall::TagLine(out, n, dist, help);
    }

    void Tick(uint64_t now)
    {
        (void)now;
        if (NoTags() || engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return;
        for (uint32_t s = 0; s < kMaxNetPlayers; ++s) {
            float pulse = 0.0f; bool help = false;
            (void)net::helpcall::GlowOf(static_cast<uint8_t>(s), pulse, help);
        }
    }

    void Reset() {}

} // namespace net::match::nametag
