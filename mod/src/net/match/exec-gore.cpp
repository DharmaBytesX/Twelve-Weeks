// Native producer for the bloodbuild gun-execution wound / pool sinks.
// Pure decisions: bloodbuild-core.hpp. No gore-particle / decal hook.

#include "exec-gore.hpp"

#include "boot.hpp"
#include "engine/ptr.hpp"
#include "net/anim/paired.hpp"
#include "net/protocol/net-protocol.hpp"
#include "sid/sid.hpp"

#include "bloodbuild-core.hpp"
#include "bloodbuild.hpp"

namespace net::match::exec_gore {

    namespace {

        namespace core = net::match::bloodbuild::core;

        constexpr uintptr_t kOffWeaponSid = 0x840;   // ext pst_sid_of: weapon+0x840

        uint32_t g_uid = 0;
        uint64_t g_weaponSid = 0;
        bool     g_armed = false;

        bool GunExec(const net::anim::paired::State& ps) noexcept
        {
            return ps.kind == net::anim::paired::kGunExec && ps.role != 0 && ps.nshot > 0;
        }

        // ext gxb_wound / gxb_pool target: the executed puppet on our attacker
        // screen, our own body on the victim screen (kMaxNetPlayers = ext T2R_US).
        int VictimWho(const net::anim::paired::State& ps) noexcept
        {
            return ps.role == 2 ? kMaxNetPlayers : ps.vic;
        }

        uint64_t VictimEnt(const net::anim::paired::State& ps)
        {
            return ps.role == 2 ? SID("player") : ps.entVic;
        }

        void FeedShot(const net::anim::paired::State& ps, int shotI, uint64_t weaponSid)
        {
            const int goreClass = core::GoreClass(weaponSid);
            const uint8_t rawAim = ps.aim[shotI];
            const core::GoreAim aim = rawAim <= core::kAimKnee
                ? static_cast<core::GoreAim>(rawAim) : core::kAimHead;
            const bool kneeRegion = aim == core::kAimKnee;
            const bool knee = core::GoreKnee(goreClass, kneeRegion);
            // ext: a leg shot whose class cannot supply a knee has no head gore
            // either, not a head wound from the fallback aim.
            if (kneeRegion && !knee)
                return;

            const int zone = core::GoreZone(aim, knee);
            const int who = VictimWho(ps);
            if (core::GoreWanted(who, zone))
                bloodbuild::GunWound(who, zone);

            const bool last = core::IsLastGoreShot(ps.shots, ps.nshot, shotI);
            if (core::GorePoolWanted(who, last))
                bloodbuild::GunPool(VictimEnt(ps), who, core::kGxPoolDelayMs);
        }

    } // namespace

    void Begin()
    {
        const net::anim::paired::State& ps = net::anim::paired::Get();
        g_uid = ps.uid;
        g_weaponSid = ps.weapon;
        g_armed = GunExec(ps);
    }

    void NoteShot(uintptr_t weapon)
    {
        if (!g_armed || ::boot::ExtLoaded() || !weapon
            || !engine::ptr::Readable(weapon + kOffWeaponSid, sizeof(uint64_t)))
            return;
        const uint64_t sid = *reinterpret_cast<const uint64_t*>(weapon + kOffWeaponSid);
        if (sid)
            g_weaponSid = sid;
    }

    void Tick()
    {
        if (::boot::ExtLoaded())
            return;
        const net::anim::paired::State& ps = net::anim::paired::Get();
        if (!GunExec(ps)) {
            g_armed = false;
            return;
        }
        if (!g_armed || ps.uid != g_uid)
            Begin();

        // The schedule is measured in real ms from the move start, not frames
        // (ext gunexec_tick): a hitch must not move a shot. Peek before taking
        // an index so an early frame never consumes a shot it cannot fire yet.
        const double elapsed = ps.t0Ms > 0.0
            ? net::anim::paired::Ms() - ps.t0Ms : 1e12;
        for (;;) {
            int i = ps.shotI;
            while (i < ps.nshot && i < core::kGxMaxShots && (ps.shots[i] & core::kGxArrow))
                ++i;
            if (i >= ps.nshot || i >= core::kGxMaxShots)
                break;
            if (elapsed < static_cast<double>(ps.shots[i] & ~core::kGxArrow))
                break;
            const int shotI = net::anim::paired::NextShot();
            if (shotI < 0)
                break;
            FeedShot(ps, shotI, g_weaponSid);
        }
    }

    void Reset()
    {
        g_uid = 0;
        g_weaponSid = 0;
        g_armed = false;
    }

} // namespace net::match::exec_gore
