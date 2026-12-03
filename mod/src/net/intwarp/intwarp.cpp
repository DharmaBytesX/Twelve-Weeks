// Native owner of tools/ext/intwarp.c. See intwarp.hpp.

#include "intwarp.hpp"
#include "intwarp-core.hpp"

namespace net::intwarp {

    namespace core = net::intwarp::core;

    bool Warped()
    {
        // No native animation-speed signal exists; the native paired move clock
        // is already real ms, so the slow-down stays off.
        return false;
    }

    double RateClip(double c) { return core::RateClip(c); }
    double RealMs(double c) { return core::RealMs(c); }
    double ClipMs(double r) { return core::ClipMs(r); }
    double ExtraAt(double realMs) { return core::ExtraAt(realMs); }
    float RateReal(double r) { return core::RateReal(r); }
    double ExtraTotal() { return core::ExtraTotal(); }

    void Reset() {}

} // namespace net::intwarp
