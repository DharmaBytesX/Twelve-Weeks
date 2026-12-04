// Native owner of tools/ext/intwarp.c. See intwarp.hpp.

#include "intwarp.hpp"
#include "intwarp-core.hpp"

namespace net::intwarp {

    namespace core = net::intwarp::core;

namespace {

    bool   g_warped = false;
    bool   g_active = false;
    double g_base = 0.0;      // clip ms
    double g_animSpeed = 1.0; // 1.0 normal

} // namespace

    bool Warped() { return g_warped && g_active; }

    void SetWarped(bool on) { g_warped = on; }
    void NoteAnimSpeed(double speed) { g_animSpeed = speed > 0.0 ? speed : 1.0; g_warped = speed != 1.0; }
    void Begin(double baseClipMs) { g_active = true; g_base = baseClipMs; }
    void End() { g_active = false; }
    void AdvanceBase(double realMs) { if (Warped()) g_base = core::ClipMs(core::RealMs(g_base) + realMs); else g_base += realMs; }
    double Base() { return g_base; }
    double RealRate() { return Warped() ? static_cast<double>(core::RateReal(g_base)) * g_animSpeed : 1.0; }

    double RateClip(double c) { return core::RateClip(c); }
    double RealMs(double c) { return core::RealMs(c); }
    double ClipMs(double r) { return core::ClipMs(r); }
    double ExtraAt(double realMs) { return core::ExtraAt(realMs); }
    float RateReal(double r) { return core::RateReal(r); }
    double ExtraTotal() { return core::ExtraTotal(); }

    void Reset()
    {
        g_warped = false;
        g_active = false;
        g_base = 0.0;
        g_animSpeed = 1.0;
    }

} // namespace net::intwarp
