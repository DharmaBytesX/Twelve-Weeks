// Native owner of the authored downed camera (tools/ext/downcam.c + the xcam
// render filter's down-camera branch). See down-cam.hpp for the ownership /
// cutover rules. Every rule number here comes from the ext; no private track
// data or ext source is required to compile this file.

#include "down-cam.hpp"

#include "down-cam-core.hpp"
#include "down-cam-tracks.hpp"

#include "engine/flag.hpp"
#include "engine/object.hpp"
#include "engine/raycast.hpp"
#include "log.hpp"
#include "engine/script.hpp"
#include "loader/boot.hpp"
#include "net/game/player-status.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/net-player.hpp"
#include "net/protocol/net-protocol.hpp"

#include <safetyhook.hpp>
#include <windows.h>

#include <atomic>
#include <cmath>
#include <cstring>
#include <array>
#include <iterator>
#include <vector>

namespace engine::down_cam {
namespace {

    namespace core = engine::down_cam::core;

    // Pinned to the ext's verified build (t2r-ext.c install_intro_cam_hook).
    constexpr uintptr_t kRvaRenderSet = 0x1477750;   // FUN_141477750(RenderCamera*, CameraLocation*, ...)
    constexpr uintptr_t kRvaCallSite  = 0x1B26D10;   // lea rcx,[rdi+130h]; call FUN_141477750
    constexpr uintptr_t kManagerSlot  = 0x92B6C10;
    constexpr uintptr_t kManagerGen   = 0x92B6C18;
    constexpr uintptr_t kMainCamera   = 0x130;       // main view dst offset in the manager
    constexpr uintptr_t kManagerSize  = 0x1300;
    constexpr float     kDownCutS     = 0.7f;        // ext's default g_down_cut

    // The ext's 15-byte prologue. We refuse to install when the exe differs,
    // and we never patch it ourselves (safetyhook owns our own mid-hook site).
    constexpr uint8_t kPrologue[15] = {
        0x48, 0x8b, 0xc4, 0x48, 0x89, 0x58, 0x18, 0x48,
        0x89, 0x68, 0x20, 0x56, 0x57, 0x41, 0x56
    };
    constexpr uint8_t kCallSite[8] = { 0x48, 0x8d, 0x8f, 0x30, 0x01, 0x00, 0x00, 0xe8 };

    safetyhook::MidHook g_hook;
    bool g_installed = false;

    // Camera block published on the gameplay thread, consumed on the render
    // thread. [0..2] position, [4..7] quaternion xyzw, +Z is the view axis.
    alignas(16) float g_outBlock[32] = {};
    std::atomic<uint32_t> g_outSeq{ 0 };
    std::atomic<bool>     g_outReady{ false };

    // The RAW engine camera at this frame (read before our override), kept
    // separate from engine::render_camera's observer so the blend target is
    // never our own previous frame.
    float g_rawBlock[8] = {};
    std::atomic<uint32_t> g_rawSeq{ 0 };

    // ---- owning state ------------------------------------------------------
    struct State {
        core::State st = core::State::Off;
        core::Variant variant = core::Variant::Front;
        const core::Track* cand[core::kMaxCandidates] = {};
        const core::Track* trk = nullptr;
        uint64_t job[core::kMaxCandidates][2] = {};
        int rayState = 0;
        uint64_t ray = 0;
        float rayLen = 0.0f;

        float root0[3] = {};
        float fwd[2] = { 0.0f, 1.0f };
        float left[2] = { 1.0f, 0.0f };
        float fov0 = core::kDefaultGameFov;
        float fovT = core::kDefaultGameFov;
        double ms0 = 0.0, msb = 0.0, blendS = 0.0;
        bool abort = false;

        float look[3] = {}, lookV[3] = {};
        float pos[3] = {}, posV[3] = {};
        float O[3] = {}, T[3] = {}, Tv[3] = {};
        float shake[3] = {};
        float arm = 1.0f, armTarget = 1.0f;
        bool init = false, oinit = false;

        uint8_t downer = 0;
        float peakSpeed = 0.0f;
        float vel[2] = {};
    } g;

    struct SpeedSample { uint64_t ms; float x, z; };
    SpeedSample g_speed[16] = {};
    int g_speedN = 0;

    // ---- small helpers -----------------------------------------------------
    bool Finite3(const float p[3]) noexcept
    {
        return std::fabs(p[0]) < 1e6f && std::fabs(p[1]) < 1e6f && std::fabs(p[2]) < 1e6f;
    }

    uint8_t* IcamManager(uint8_t* base)
    {
        uint8_t* slot = *reinterpret_cast<uint8_t**>(base + kManagerSlot);
        const int gen = *reinterpret_cast<int*>(base + kManagerGen);
        if (!slot || !gen || IsBadReadPtr(slot, 16))
            return nullptr;
        uint8_t* m = *reinterpret_cast<uint8_t**>(slot + 8);
        if (!m || IsBadReadPtr(m, kManagerSize) || *reinterpret_cast<int*>(m + 0x94) != gen)
            return nullptr;
        return m;
    }

    // q from the camera basis X,Y,Z (columns), ext q_from_basis.
    void QuatFromBasis(const float X[3], const float Y[3], const float Z[3], float q[4])
    {
        const float m00 = X[0], m10 = X[1], m20 = X[2];
        const float m01 = Y[0], m11 = Y[1], m21 = Y[2];
        const float m02 = Z[0], m12 = Z[1], m22 = Z[2];
        const float tr = m00 + m11 + m22;
        float s = 0.0f;
        if (tr > 0.0f) {
            s = std::sqrt(tr + 1.0f) * 2.0f;
            q[3] = 0.25f * s;
            q[0] = (m21 - m12) / s; q[1] = (m02 - m20) / s; q[2] = (m10 - m01) / s;
        } else if (m00 > m11 && m00 > m22) {
            s = std::sqrt(1.0f + m00 - m11 - m22) * 2.0f;
            q[3] = (m21 - m12) / s; q[0] = 0.25f * s;
            q[1] = (m01 + m10) / s; q[2] = (m02 + m20) / s;
        } else if (m11 > m22) {
            s = std::sqrt(1.0f + m11 - m00 - m22) * 2.0f;
            q[3] = (m02 - m20) / s; q[0] = (m01 + m10) / s;
            q[1] = 0.25f * s; q[2] = (m12 + m21) / s;
        } else {
            s = std::sqrt(1.0f + m22 - m00 - m11) * 2.0f;
            q[3] = (m10 - m01) / s; q[0] = (m02 + m20) / s;
            q[1] = (m12 + m21) / s; q[2] = 0.25f * s;
        }
        const float n = std::sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
        if (n > 1e-4f)
            for (int i = 0; i < 4; ++i) q[i] /= n;
    }

    void BasisFromForward(const float f[3], float fwd[3], float up[3], float right[3])
    {
        float n = std::sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]);
        if (n < 1e-4f) { fwd[0] = 0; fwd[1] = 0; fwd[2] = 1; n = 1.0f; }
        else for (int i = 0; i < 3; ++i) fwd[i] = f[i] / n;
        up[0] = -fwd[1] * fwd[0];
        up[1] = 1.0f - fwd[1] * fwd[1];
        up[2] = -fwd[1] * fwd[2];
        n = std::sqrt(up[0] * up[0] + up[1] * up[1] + up[2] * up[2]);
        if (n < 1e-3f) { up[0] = 0; up[1] = 1; up[2] = 0; n = 1.0f; }
        else for (int i = 0; i < 3; ++i) up[i] /= n;
        right[0] = up[1] * fwd[2] - up[2] * fwd[1];
        right[1] = up[2] * fwd[0] - up[0] * fwd[2];
        right[2] = up[0] * fwd[1] - up[1] * fwd[0];
    }

    void RotateRodrigues(float v[3], const float axis[3], float rad)
    {
        const float c = std::cos(rad), s = std::sin(rad);
        const float k[3] = {
            axis[1] * v[2] - axis[2] * v[1],
            axis[2] * v[0] - axis[0] * v[2],
            axis[0] * v[1] - axis[1] * v[0]
        };
        const float d = axis[0] * v[0] + axis[1] * v[1] + axis[2] * v[2];
        for (int i = 0; i < 3; ++i)
            v[i] = v[i] * c + k[i] * s + axis[i] * d * (1.0f - c);
    }

    // The ext's camera-shake rotations about Maya's right / up / back axes.
    void ApplyShake(float fwd[3], float up[3], const float shake[3])
    {
        if (shake[0] == 0.0f && shake[1] == 0.0f && shake[2] == 0.0f)
            return;
        float right[3];
        BasisFromForward(fwd, fwd, up, right);   // re-derive right from the current basis
        const float back[3] = { -fwd[0], -fwd[1], -fwd[2] };
        const float axes[3][3] = { {right[0], right[1], right[2]}, {up[0], up[1], up[2]}, {back[0], back[1], back[2]} };
        for (int a = 0; a < 3; ++a) {
            const float rad = shake[a] * core::kDegToRad;
            if (rad == 0.0f) continue;
            RotateRodrigues(fwd, axes[a], rad);
            RotateRodrigues(up, axes[a], rad);
        }
        const float d = up[0] * fwd[0] + up[1] * fwd[1] + up[2] * fwd[2];
        for (int i = 0; i < 3; ++i) up[i] -= fwd[i] * d;
        const float n = std::sqrt(up[0] * up[0] + up[1] * up[1] + up[2] * up[2]);
        if (n > 1e-4f) for (int i = 0; i < 3; ++i) up[i] /= n;
    }

    // xv_body: pelvis / spined chest / headb with the ext's locator fallbacks.
    bool BodyPoints(float pel[3], float chest[3], float head[3])
    {
        float loc[8];
        if (!engine::object::LocalPlayerWorld(loc) || !Finite3(loc))
            return false;
        if (!engine::object::JointLocator(SID("player"), "pelvis", pel, nullptr)
            || !Finite3(pel)
            || (pel[0] - loc[0]) * (pel[0] - loc[0]) + (pel[2] - loc[2]) * (pel[2] - loc[2]) > 2.5f * 2.5f) {
            pel[0] = loc[0]; pel[1] = loc[1] + 0.5f; pel[2] = loc[2];
        }
        if (!engine::object::JointLocator(SID("player"), "spined", chest, nullptr)
            || !Finite3(chest)
            || std::fabs(chest[0] - pel[0]) + std::fabs(chest[2] - pel[2]) > 1.5f) {
            chest[0] = pel[0]; chest[1] = pel[1] + 0.3f; chest[2] = pel[2];
        }
        if (!engine::object::JointLocator(SID("player"), "headb", head, nullptr)
            || !Finite3(head)
            || std::fabs(head[0] - pel[0]) + std::fabs(head[2] - pel[2]) > 1.8f) {
            head[0] = chest[0]; head[1] = chest[1] + 0.3f; head[2] = chest[2];
        }
        return true;
    }

    void DrainRays()
    {
        for (size_t i = 0; i < core::kMaxCandidates; ++i)
            for (int k = 0; k < 2; ++k)
                if (g.job[i][k]) { engine::raycast::RayT(g.job[i][k]); g.job[i][k] = 0; }
        if (g.ray) { engine::raycast::RayT(g.ray); g.ray = 0; }
        g.rayState = 0;
    }

    void ClearPublish()
    {
        g_outReady.store(false, std::memory_order_release);
        g_outSeq.store(0, std::memory_order_relaxed);
    }

    void PublishCamera(const float pos[3], const float quat[4])
    {
        const uint32_t s = g_outSeq.load(std::memory_order_relaxed);
        g_outSeq.store(s + 1, std::memory_order_relaxed);
        std::atomic_thread_fence(std::memory_order_release);
        for (int i = 0; i < 3; ++i) g_outBlock[i] = pos[i];
        for (int i = 0; i < 4; ++i) g_outBlock[4 + i] = quat[i];
        g_outReady.store(true, std::memory_order_release);
        g_outSeq.store(s + 2, std::memory_order_release);
    }

    bool RawCamera(float loc[8])
    {
        const uint32_t s0 = g_rawSeq.load(std::memory_order_acquire);
        if (s0 & 1) return false;
        for (int i = 0; i < 8; ++i) loc[i] = g_rawBlock[i];
        return s0 != 0 && s0 == g_rawSeq.load(std::memory_order_acquire);
    }

    // Render thread: the NEW write-capable filter. It replaces RDX with our
    // camera block for the main view only. The read-only observer at +15 bytes
    // still runs afterwards and captures exactly what we show.
    void OnRenderCamera(SafetyHookContext& ctx)
    {
        if (!g_outReady.load(std::memory_order_acquire) || boot::ExtLoaded())
            return;
        uint8_t* base = reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
        if (!base) return;
        uint8_t* m = IcamManager(base);
        if (!m || reinterpret_cast<uint8_t*>(ctx.rcx) != m + kMainCamera)
            return;
        const float* loc = reinterpret_cast<const float*>(ctx.rdx);
        if (!loc || IsBadReadPtr(loc, 32))
            return;

        const uint32_t r0 = g_rawSeq.load(std::memory_order_relaxed);
        g_rawSeq.store(r0 + 1, std::memory_order_relaxed);
        std::atomic_thread_fence(std::memory_order_release);
        for (int i = 0; i < 8; ++i) g_rawBlock[i] = loc[i];
        g_rawSeq.store(r0 + 2, std::memory_order_release);

        uint32_t outSeq = g_outSeq.load(std::memory_order_acquire);
        if (outSeq & 1) return;
        alignas(16) thread_local float shown[32];
        for (int i = 0; i < 32; ++i) shown[i] = g_outBlock[i];
        if (outSeq != g_outSeq.load(std::memory_order_acquire))
            return;
        ctx.rdx = reinterpret_cast<uintptr_t>(shown);
    }

    float ReadGameFov()
    {
        const uint64_t raw = DC::Call<"camera-get-fov-degrees">();
        if (raw == ~0ULL)
            return core::kDefaultGameFov;
        float f = 0.0f;
        std::memcpy(&f, &raw, sizeof f);
        return f > 20.0f && f < 130.0f ? f : core::kDefaultGameFov;
    }

    void SampleSpeed(const float loc[8], uint64_t now)
    {
        SpeedSample s{ now, loc[0], loc[2] };
        if (g_speedN && g_speed[g_speedN - 1].ms == now)
            return;
        if (g_speedN == static_cast<int>(std::size(g_speed))) {
            for (int i = 0; i < g_speedN - 1; ++i) g_speed[i] = g_speed[i + 1];
            --g_speedN;
        }
        g_speed[g_speedN++] = s;
        float peak = 0.0f;
        float vx = 0.0f, vz = 0.0f;
        for (int i = 1; i < g_speedN; ++i) {
            const uint64_t dtMs = g_speed[i].ms - g_speed[i - 1].ms;
            if (dtMs == 0 || dtMs > 250) continue;
            const float dx = g_speed[i].x - g_speed[i - 1].x;
            const float dz = g_speed[i].z - g_speed[i - 1].z;
            const float dt = static_cast<float>(dtMs) / 1000.0f;
            const float v = std::sqrt(dx * dx + dz * dz) / dt;
            if (v > peak) {
                peak = v;
                vx = dx / dt; vz = dz / dt;
            }
        }
        g.peakSpeed = peak;
        if (peak > 0.5f) { g.vel[0] = vx; g.vel[1] = vz; }
    }

    void KickCandidateRays()
    {
        const float S[3] = { g.root0[0], g.root0[1] + 1.1f, g.root0[2] };
        for (size_t i = 0; i < core::kMaxCandidates; ++i) {
            if (!g.cand[i]) break;
            float C[3], fv;
            core::WorldAt(*g.cand[i], 0.0f, g.root0, g.left, g.fwd, C, &fv);
            g.job[i][0] = engine::raycast::KickWorldRay(
                Vector3(S[0], S[1], S[2]), Vector3(C[0], C[1], C[2]),
                engine::raycast::kMaskShot, 0);
            const float t1 = g.cand[i]->dur < 1.0f ? g.cand[i]->dur : 1.0f;
            core::WorldAt(*g.cand[i], t1, g.root0, g.left, g.fwd, C, &fv);
            g.job[i][1] = engine::raycast::KickWorldRay(
                Vector3(S[0], S[1], S[2]), Vector3(C[0], C[1], C[2]),
                engine::raycast::kMaskShot, 0);
        }
    }

    bool ChooseRayCandidate()
    {
        float scores[core::kMaxCandidates] = {};
        int n = 0;
        for (size_t i = 0; i < core::kMaxCandidates && g.cand[i]; ++i) {
            float sum = 0.0f;
            for (int k = 0; k < 2; ++k) {
                const float t = g.job[i][k] ? engine::raycast::RayT(g.job[i][k]) : -2.0f;
                g.job[i][k] = 0;
                sum += core::RayFractionScore(t);
            }
            scores[n++] = sum;
        }
        const int best = core::ChooseCandidate(scores, n);
        if (best < 0) return false;
        g.trk = g.cand[best];
        return true;
    }

    // One authored frame. Returns false when the geometry / springs are not
    // usable; the caller keeps the previous camera (ext dcam_frame contract).
    bool Frame(float loc[8], const float pel[3], const float chest[3],
               const float head[3], float dt, float t)
    {
        float C[3], trackFov;
        core::WorldAt(*g.trk, t, loc, g.left, g.fwd, C, &trackFov);
        (void)trackFov;   // the final lens is the authored push-in, not the key's

        if (!g.oinit) {
            float o[3] = { C[0] - chest[0], C[1] - chest[1], C[2] - chest[2] };
            float oh = std::sqrt(o[0] * o[0] + o[2] * o[2]);
            if (oh < 0.1f) { o[0] = g.fwd[0]; o[2] = g.fwd[1]; oh = 1.0f; }
            float el = std::atan2(o[1], oh);
            el = el < core::kAimElevMin ? core::kAimElevMin : el > core::kAimElevMax ? core::kAimElevMax : el;
            g.O[0] = o[0] / oh * std::cos(el);
            g.O[1] = std::sin(el);
            g.O[2] = o[2] / oh * std::cos(el);
            for (int i = 0; i < 3; ++i) { g.T[i] = chest[i]; g.Tv[i] = 0.0f; }
            g.oinit = true;
        }
        {
            const float mid[3] = {
                (chest[0] + pel[0]) * 0.5f, head[1] - 0.15f, (chest[2] + pel[2]) * 0.5f
            };
            core::Spring3(g.T, g.Tv, mid, 30.0f, 0.05f, dt);
        }
        const float D = core::LensDistance(t);
        g.fovT = core::CapFov(core::LensFov(t));
        for (int i = 0; i < 3; ++i) C[i] = g.T[i] + g.O[i] * D;

        {
            const float kick = 2.2f * std::exp(-t * 4.0f);
            const float hs = 0.35f;
            g.shake[0] = kick * std::sin(t * 31.0f)
                       + hs * (std::sin(t * 1.7f) * 0.6f + std::sin(t * 2.9f + 1.3f) * 0.4f);
            g.shake[1] = kick * 0.6f * std::sin(t * 27.0f + 0.7f)
                       + hs * (std::sin(t * 1.3f + 0.4f) * 0.6f + std::sin(t * 2.3f + 2.1f) * 0.4f);
            g.shake[2] = kick * 0.4f * std::sin(t * 23.0f + 1.9f) + hs * 0.5f * std::sin(t * 1.1f + 0.9f);
        }

        // Collision: chest -> lens shot-mask ray, only ever shortens the arm.
        const float S[3] = { chest[0], chest[1], chest[2] };
        if (g.rayState == 0) {
            const float v[3] = { C[0] - S[0], C[1] - S[1], C[2] - S[2] };
            g.rayLen = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            g.ray = g.rayLen > 0.1f ? engine::raycast::KickWorldRay(
                Vector3(S[0], S[1], S[2]), Vector3(C[0], C[1], C[2]),
                engine::raycast::kMaskShot, 0) : 0;
            g.rayState = 1;
        } else {
            const float tr = g.ray ? engine::raycast::RayT(g.ray) : -1.0f;
            float fr = 1.0f;
            if (tr >= 0.0f && tr < core::kRayClear && g.rayLen > 0.1f)
                fr = (tr * g.rayLen - core::kWallMarginM) / g.rayLen;
            g.armTarget = fr < core::kArmMin ? core::kArmMin : fr;
            if (g.ray) engine::raycast::RayT(g.ray);
            g.ray = 0;
            g.rayState = 0;
        }
        if (!g.init) g.arm = 1.0f;
        g.arm = core::ApproachArm(g.arm, g.armTarget, dt);
        float Cd[3];
        for (int i = 0; i < 3; ++i) Cd[i] = S[i] + (C[i] - S[i]) * g.arm;

        // Never inside our own four capsules, never under the floor.
        float root[3] = { loc[0], loc[1] + 0.15f, loc[2] };
        float top[3] = { head[0], head[1] + core::kBodyMarginM, head[2] };
        struct Capsule { const float *a, *b; float r; };
        std::vector<Capsule> caps = {
            { head,  top,   0.17f + core::kBodyMarginM },
            { chest, head,  0.25f + core::kBodyMarginM },
            { pel,   chest, 0.25f + core::kBodyMarginM },
            { root,  pel,   0.28f + core::kBodyMarginM }
        };

        // build-202 (mvid1126 / dlg_filter): other players' bodies within 3 m of our upper body
        // also push the lens out; opt-out t2r-down-lens-others-old.txt restores the old guard.
        // `S` is our upper body. Require readable pelvis / chest / head joints on the other body.
        // Collect storage first, then point capsules at it (no reallocation while referencing).
        std::vector<std::array<float, 3>> extra;
        if (!engine::flag::Present("t2r-down-lens-others-old.txt")) {
            for (int s = 0; s < kMaxNetPlayers; ++s) {
                NetPlayer& p = NetPlayers::BySlot(s);
                if (!p.Exists() || !p.npcSid || p.npcSid == SID("player") || p.dead) continue;
                float plw[8];
                if (!engine::object::EntityWorld(p.npcSid, plw)) continue;
                float pl[3] = { plw[0], plw[1], plw[2] };
                if (!Finite3(pl)) continue;
                // skip our own body
                if ((pl[0] - loc[0]) * (pl[0] - loc[0]) + (pl[2] - loc[2]) * (pl[2] - loc[2])
                        < 0.05f * 0.05f
                    && std::fabs(pl[1] - loc[1]) < 0.05f)
                    continue;
                // within 3 m of our upper body (S = chest)
                float sx = pl[0] - S[0], sy = pl[1] - S[1], sz = pl[2] - S[2];
                if (sx * sx + sy * sy + sz * sz > 3.0f * 3.0f) continue;
                float opel[3], ochest[3], ohead[3];
                if (!engine::object::JointLocator(p.npcSid, "pelvis", opel, nullptr)) continue;
                if (!engine::object::JointLocator(p.npcSid, "spined", ochest, nullptr)) continue;
                if (!engine::object::JointLocator(p.npcSid, "headb", ohead, nullptr)) continue;
                if (!Finite3(opel) || !Finite3(ochest) || !Finite3(ohead)) continue;
                // joints readable sanity (as for our own body)
                float hx2 = ohead[0] - pl[0], hy2 = ohead[1] - pl[1], hz2 = ohead[2] - pl[2];
                if (hx2 * hx2 + hy2 * hy2 + hz2 * hz2 > 2.5f * 2.5f) continue;
                std::array<float, 3> oroot = { pl[0], pl[1] + 0.15f, pl[2] };
                std::array<float, 3> op = { opel[0], opel[1], opel[2] };
                std::array<float, 3> oc = { ochest[0], ochest[1], ochest[2] };
                std::array<float, 3> oh = { ohead[0], ohead[1], ohead[2] };
                std::array<float, 3> otop = { ohead[0], ohead[1] + core::kBodyMarginM, ohead[2] };
                extra.push_back(oroot); extra.push_back(op); extra.push_back(oc);
                extra.push_back(oh);    extra.push_back(otop);
            }
            // append other-player capsules now that `extra` storage is stable
            for (size_t base = 0; base + 5 <= extra.size(); base += 5) {
                caps.push_back({ &extra[base + 0].data()[0], &extra[base + 1].data()[0], 0.28f + core::kBodyMarginM });
                caps.push_back({ &extra[base + 1].data()[0], &extra[base + 2].data()[0], 0.25f + core::kBodyMarginM });
                caps.push_back({ &extra[base + 2].data()[0], &extra[base + 3].data()[0], 0.25f + core::kBodyMarginM });
                caps.push_back({ &extra[base + 3].data()[0], &extra[base + 4].data()[0], 0.17f + core::kBodyMarginM });
            }
        }

        float dir[3] = { Cd[0] - chest[0], Cd[1] - chest[1], Cd[2] - chest[2] };
        float dl = std::sqrt(dir[0] * dir[0] + dir[1] * dir[1] + dir[2] * dir[2]);
        if (dl > 1e-3f) {
            for (int i = 0; i < 3; ++i) dir[i] /= dl;
            for (int it = 0; it < 24; ++it) {
                bool inside = false;
                for (const Capsule& c : caps)
                    if (core::SegmentDistance(Cd, c.a, c.b) < c.r) { inside = true; break; }
                if (!inside) break;
                for (int i = 0; i < 3; ++i) Cd[i] += dir[i] * 0.05f;
            }
        }
        const float fy = core::FloorY(loc[1]);
        if (Cd[1] < fy) Cd[1] = fy;

        const float target[3] = {
            (chest[0] * 2.0f + head[0] + pel[0]) * 0.25f,
            (chest[1] + head[1] * 3.0f) * 0.25f,
            (chest[2] * 2.0f + head[2] + pel[2]) * 0.25f
        };
        if (!g.init) {
            for (int i = 0; i < 3; ++i) {
                g.look[i] = target[i]; g.lookV[i] = 0.0f;
                g.pos[i] = Cd[i]; g.posV[i] = 0.0f;
            }
            g.init = true;
        } else {
            core::Spring3(g.look, g.lookV, target, 28.0f, 0.1f, dt);
            core::Spring3(g.pos, g.posV, Cd, 24.0f, 0.1f, dt);
        }
        if (!Finite3(g.pos) || !Finite3(g.look)) { g.init = false; return false; }
        float f[3] = { g.look[0] - g.pos[0], g.look[1] - g.pos[1], g.look[2] - g.pos[2] };
        const float fl = std::sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]);
        if (fl < 0.25f) return false;
        for (int i = 0; i < 3; ++i) f[i] /= fl;
        core::ClampPitch(f, g.fwd[0], g.fwd[1]);
        float fwd[3], up[3], right[3];
        BasisFromForward(f, fwd, up, right);
        ApplyShake(fwd, up, g.shake);
        float q[4];
        QuatFromBasis(right, up, fwd, q);
        for (int i = 0; i < 3; ++i) loc[i] = g.pos[i];
        for (int i = 0; i < 4; ++i) loc[4 + i] = q[i];
        return true;
    }

    void BeginDown(uint64_t now)
    {
        if (!net::player_status::MatchLive() || net::player_status::LocalInPairedMove()
            || net::player_status::LocalAlive() == false
            || net::match::downed::LocalState() == 2)
            return;
        float loc[8];
        if (!engine::object::LocalPlayerWorld(loc) || !Finite3(loc)
            || std::fabs(loc[4]) > 1.01f)
            return;
        const uint64_t prone = DC::Call<"player-is-prone?">();
        if (prone != ~0ULL && (prone & 0xff))
            return;

        const float fx = 2.0f * (loc[4] * loc[6] + loc[7] * loc[5]);
        const float fz = 1.0f - 2.0f * (loc[4] * loc[4] + loc[5] * loc[5]);
        const float fl = std::sqrt(fx * fx + fz * fz);
        const float facingX = fl > 1e-3f ? fx / fl : 0.0f;
        const float facingZ = fl > 1e-3f ? fz / fl : 1.0f;

        const bool running = g.peakSpeed >= core::kRunSpeedMs;
        g.variant = core::VariantFor(running, -1);
        if (running && std::sqrt(g.vel[0] * g.vel[0] + g.vel[1] * g.vel[1]) > 0.5f) {
            g.fwd[0] = g.vel[0]; g.fwd[1] = g.vel[1];
        } else {
            g.fwd[0] = facingX; g.fwd[1] = facingZ;
        }
        const float vl = std::sqrt(g.fwd[0] * g.fwd[0] + g.fwd[1] * g.fwd[1]);
        if (vl > 1e-3f) { g.fwd[0] /= vl; g.fwd[1] /= vl; }
        else { g.fwd[0] = 0.0f; g.fwd[1] = 1.0f; }
        g.left[0] = g.fwd[1]; g.left[1] = -g.fwd[0];

        g.downer = net::match::downed::DownerSlot();
        // The wire carries the ext's dir + 1 (0 = unknown). Without the ext's
        // t2r_peer handle lookup this is the closest native source of the
        // shot side; unknown falls back to the front variant.
        int dir = -1;
        if (g.downer < net::match::downed::kMaxPeers) {
            const uint8_t wired = net::match::downed::PeerKnockDir(g.downer);
            if (wired >= 1 && wired <= 4) dir = static_cast<int>(wired) - 1;
        }
        if (!running) g.variant = core::VariantFor(false, dir);

        size_t count = 0;
        const core::Track* table = data::Tracks(&count);
        const char* clips[8] = {};
        int nclips = 0;
        for (size_t i = 0; i < count; ++i) {
            if (table[i].variant != static_cast<int>(g.variant) || !table[i].clip)
                continue;
            bool seen = false;
            for (int j = 0; j < nclips; ++j) seen |= std::strcmp(clips[j], table[i].clip) == 0;
            if (!seen && nclips < 8) clips[nclips++] = table[i].clip;
        }
        if (!nclips)
            return;   // private data absent: stay inert (default shake/dip path)

        const char* clip = clips[0];   // deterministic pick; ext also used a down counter
        for (size_t i = 0; i < core::kMaxCandidates; ++i) g.cand[i] = nullptr;
        const size_t ncand = core::OrderCandidates(table, count, g.variant, clip,
                                                   g.cand, core::kMaxCandidates);
        if (!ncand)
            return;
        std::memset(g.job, 0, sizeof g.job);
        for (int i = 0; i < 3; ++i) g.root0[i] = loc[i];
        g.fov0 = ReadGameFov();
        g.ms0 = static_cast<double>(now);
        g.init = g.oinit = false;
        g.ray = 0; g.rayState = 0;
        g.arm = g.armTarget = 1.0f;
        g.st = core::State::Choosing;
        TO1_LOG("[DCAM] choose %s variant %d; %zu candidate cameras\n", clip,
                static_cast<int>(g.variant), ncand);
    }

    void HardReset()
    {
        if (g.ray) { engine::raycast::RayT(g.ray); g.ray = 0; }
        DrainRays();
        g = State{};
        ClearPublish();
    }

    void BeginBlend(uint64_t now, float seconds, bool abort)
    {
        if (g.st != core::State::Hold)
            return;
        g.st = core::State::Blend;
        g.msb = static_cast<double>(now);
        g.blendS = seconds;
        g.abort = abort;
        TO1_LOG("[DCAM] %s -> blend over %.1f s\n", abort ? "abort" : "control", seconds);
    }

} // namespace

void Install()
{
    if (g_installed)
        return;
    if (boot::ExtLoaded()) {
        TO1_LOG("[DCAM] ext loaded; native down camera yields\n");
        return;
    }
    uint8_t* base = reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
    if (!base)
        return;
    if (IsBadReadPtr(base + kRvaRenderSet, sizeof kPrologue)
        || std::memcmp(base + kRvaRenderSet, kPrologue, sizeof kPrologue) != 0
        || IsBadReadPtr(base + kRvaCallSite, 12)
        || std::memcmp(base + kRvaCallSite, kCallSite, sizeof kCallSite) != 0
        || *reinterpret_cast<int32_t*>(base + kRvaCallSite + 8)
               != static_cast<int32_t>(kRvaRenderSet - (kRvaCallSite + 12))) {
        TO1_LOG("[DCAM] render camera build mismatch at 0x%llx; not hooked\n",
                static_cast<unsigned long long>(kRvaRenderSet));
        return;
    }
    g_hook = safetyhook::create_mid(reinterpret_cast<void*>(base + kRvaRenderSet), OnRenderCamera);
    if (!g_hook) {
        TO1_LOG("[DCAM] write filter hook failed at 0x%llx\n",
                static_cast<unsigned long long>(kRvaRenderSet));
        return;
    }
    g_installed = true;
    TO1_LOG("[DCAM] write filter installed at 0x%llx (observer at +15 remains)\n",
            static_cast<unsigned long long>(kRvaRenderSet));
}

void Tick()
{
    if (!g_installed || boot::ExtLoaded()) {
        if (g.st != core::State::Off) HardReset();
        return;
    }
    if (!engine::flag::Absent("t2r-no-down-cam.txt")) {
        if (g.st != core::State::Off) HardReset();
        return;
    }
    // Default (no sidecar) keeps the ext's shake / torso dip. We only own the
    // authored camera when the player opts into it.
    if (!engine::flag::Present("t2r-sp-down-cam.txt")) {
        if (g.st != core::State::Off) HardReset();
        return;
    }

    const uint64_t now = ::GetTickCount64();
    float loc[8];
    if (engine::object::LocalPlayerWorld(loc) && Finite3(loc))
        SampleSpeed(loc, now);

    const bool down = net::match::downed::IsDown() && net::player_status::MatchLive();
    if (!down) {
        if (g.st == core::State::Choosing) HardReset();
        else if (g.st == core::State::Hold)
            BeginBlend(now, core::kAbortBlendS, true);
        // Blend continues to the game camera before we let go.
    }
    if (g.st == core::State::Off) {
        if (down) BeginDown(now);
        if (g.st != core::State::Choosing)
            return;
    }

    static uint64_t lastTick = 0;
    float dt = lastTick && now > lastTick ? static_cast<float>(now - lastTick) / 1000.0f : 1.0f / 60.0f;
    dt = dt < 0.002f ? 0.002f : dt > 0.05f ? 0.05f : dt;
    lastTick = now;

    float pel[3], chest[3], head[3];
    if (g.st == core::State::Choosing) {
        if (!BodyPoints(pel, chest, head)) { HardReset(); return; }
        if (g.job[0][0] == 0 && g.job[0][1] == 0)
            KickCandidateRays();
        else {
            if (!ChooseRayCandidate()) { HardReset(); return; }
            if (!Frame(loc, pel, chest, head, dt, 0.0f)) { HardReset(); return; }
            g.st = core::State::Hold;
            g.ms0 = static_cast<double>(now);
            PublishCamera(loc, loc + 4);
        }
        return;
    }

    if ((g.st == core::State::Hold || g.st == core::State::Blend)
        && (!engine::object::LocalPlayerWorld(loc) || !Finite3(loc))) {
        return;   // keep the last published camera for a frame with no body
    }
    if (g.st == core::State::Hold) {
        const uint64_t held = now - static_cast<uint64_t>(g.ms0);
        const core::HoldDecision decision = core::DecideHold(
            down, net::match::downed::LocalDying(), net::player_status::LocalInPairedMove(),
            net::match::downed::DownMs(), kDownCutS, held, false);
        if (decision == core::HoldDecision::HardStop) { HardReset(); return; }
        if (decision == core::HoldDecision::BlendControl || decision == core::HoldDecision::BlendAbort) {
            BeginBlend(now, decision == core::HoldDecision::BlendAbort
                            ? core::kAbortBlendS : core::kControlBlendS,
                       decision == core::HoldDecision::BlendAbort);
        }
    }

    if (!BodyPoints(pel, chest, head))
        return;
    const float t = static_cast<float>(now - static_cast<uint64_t>(g.ms0)) / 1000.0f;
    if (!Frame(loc, pel, chest, head, dt, t))
        return;

    float w = 1.0f;
    if (g.st == core::State::Blend) {
        w = core::BlendWeight(now, static_cast<uint64_t>(g.msb), g.blendS);
        if (w <= 0.0f) { HardReset(); return; }
        for (int i = 0; i < 3; ++i) g.shake[i] *= w;

        // Hand-back: orbit around our head (position) + nlerp (orientation),
        // both with the ext's smoothstep weight.
        float raw[8];
        if (RawCamera(raw)) {
            float a[3] = { loc[0] - head[0], loc[1] - head[1], loc[2] - head[2] };
            float b[3] = { raw[0] - head[0], raw[1] - head[1], raw[2] - head[2] };
            const float la = std::sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            const float lb = std::sqrt(b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
            if (la > 0.05f && lb > 0.05f) {
                for (int i = 0; i < 3; ++i) { a[i] /= la; b[i] /= lb; }
                float c = a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
                c = c > 1.0f ? 1.0f : c < -1.0f ? -1.0f : c;
                const float theta = std::acos(c), sn = std::sin(theta), r = lb + (la - lb) * w;
                for (int i = 0; i < 3; ++i) {
                    float d;
                    if (sn > 1e-3f)
                        d = b[i] * std::sin((1.0f - w) * theta) / sn + a[i] * std::sin(w * theta) / sn;
                    else
                        d = b[i] + (a[i] - b[i]) * w;
                    loc[i] = head[i] + d * r;
                }
            }
            float aq[4], bq[4];
            for (int i = 0; i < 4; ++i) { aq[i] = loc[4 + i]; bq[i] = raw[4 + i]; }
            const float dot = aq[0] * bq[0] + aq[1] * bq[1] + aq[2] * bq[2] + aq[3] * bq[3];
            const float sgn = dot < 0.0f ? -1.0f : 1.0f;
            float n = 0.0f;
            for (int i = 0; i < 4; ++i) {
                bq[i] *= sgn;
                aq[i] = bq[i] + (aq[i] - bq[i]) * w;
                n += aq[i] * aq[i];
            }
            n = std::sqrt(n);
            if (n > 1e-4f) for (int i = 0; i < 4; ++i) loc[4 + i] = aq[i] / n;
        }
    }

    const float fov = g.fov0 + (core::ScaleFov(g.fovT, core::FovRatio(g.fov0)) - g.fov0) * w;
    if (w > 0.001f)
        CAMERA::OVERRIDE_FOV(fov);
    PublishCamera(loc, loc + 4);
}

void Reset()
{
    HardReset();
}

} // namespace engine::down_cam
