// Native owner of tools/ext/interrogation_hud.c. See interrogation-hud.hpp.

#include "interrogation-hud.hpp"
#include "interrogation-hud-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp"
#include "engine/draw.hpp"
#include "engine/flag.hpp"
#include "engine/widget.hpp"
#include "net/interrogation/interrogation.hpp"
#include "net/match/nametag.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::interrogation_hud {

    namespace {

        namespace ih = net::interrogation_hud::core;

        bool ExtOwns() { return boot::ExtLoaded(); }

        ProjectFn g_project = nullptr;

        bool FallbackProject(const float c[4], float& sx, float& sy, float* scale)
        {
            // live camera `tag_project`; false when no camera (never invents a screen pos)
            return net::match::nametag::TagProject(c, sx, sy, scale);
        }

        uint64_t Find(const char* rel) { return engine::widget::Hud(rel); }

        void SetVisible(uint64_t w, bool on)
        {
            if (w) engine::widget::Visible(w, on);
        }

        void SetText(uint64_t w, const char* text)
        {
            if (w) engine::widget::SetText(w, text);
        }

        // Draw a plain-text fallback when the widget pak has no interrogation HUD.
        void TextFallback(int team, int need, const int p[2], const int st[2])
        {
            char line[128];
            const int myStages = st[team] < 0 ? 0 : st[team];
            const int enStages = st[team ^ 1] < 0 ? 0 : st[team ^ 1];
            const int myIntel = p[team] < 0 ? 0 : p[team];
            const int enIntel = p[team ^ 1] < 0 ? 0 : p[team ^ 1];
            std::snprintf(line, sizeof line,
                "INTERROGATIONS  ours %d/%d  theirs %d/%d  |  stages %d/3 vs %d/3",
                myIntel, need > 0 ? need : ih::kSegs, enIntel, need > 0 ? need : ih::kSegs,
                myStages, enStages);
            DebugDrawCommon::DrawTextPrintV(20.0f, 620.0f, 12.0f, 0x00DCE6EAu, "%s", line);
        }

    } // namespace

    bool AttachableMarker(int k, int tm, uint64_t obj, bool safe);
    bool SiegeTrackerAttachable(int k, int tm, uint64_t obj);

    void Draw()
    {
        if (ExtOwns()) return;
        if (engine::flag::Present("t2r-no-int-hud.txt")) return;

        net::interrogation::Snapshot s;
        if (!net::interrogation::ReadSnapshot(s) || !s.live || s.endedSent
            || s.win >= 0) {
            return;
        }

        const int team = s.team, enemy = team ^ 1;
        const int need = s.need > 0 ? s.need : ih::kSegs;

        // The intel bar block. Missing widget -> text fallback; no partial spam.
        const uint64_t blk = Find("t2rIntHud");
        if (!blk) {
            TextFallback(team, need, s.p, s.st);
            return;
        }

        SetVisible(blk, true);

        // Bars: a segment per interrogation (intel / need), pips = unlock stages.
        for (int r = 0; r < 2; ++r) {
            const int tm = r ? enemy : team;
            const int pv = s.p[tm] < 0 ? 0 : s.p[tm];
            const int seg = ih::SegmentCount(pv, need);
            const int st = ih::PipCount(s.st[tm]);

            char name[32];
            for (int i = 0; i < ih::kSegs; ++i) {
                std::snprintf(name, sizeof name, "t2rIntHud.f%d%d", r, i);
                SetVisible(Find(name), i < seg);
            }
            for (int k = 0; k < ih::kPips; ++k) {
                std::snprintf(name, sizeof name, "t2rIntHud.pf%d%d", r, k);
                SetVisible(Find(name), k < st);
            }
        }

        // Markers: ATTACK on the enemy safe once our team located it; DEFEND on
        // our safe once the ENEMY has the intel. World-pivot projection has no
        // native seam, so pivot writes fail closed; ring pieces + distance are
        // written when the marker widget exists.
        const float hold = s.hold > 0.5f ? s.hold : 8.0f;
        const float holdFrac = s.lbHoldFrames
            ? static_cast<float>(s.lbHoldFrames) / (hold * 60.0f) : 0.0f;
        const float holdClamped = holdFrac > 1.0f ? 1.0f : holdFrac;

        for (int k = 0; k < 2; ++k) {
            const int tm = k ? team : enemy;          // ATTACK -> theirs, DEFEND -> ours
            const int ut = k ? enemy : team;          // the team that unlocks this safe
            const uint64_t mk = Find(k ? "t2rIntMk1" : "t2rIntMk0");

            float pos[3] = { 0, 0, 0 };
            const bool havePos = net::interrogation::LockboxPos(tm, pos);
            bool want;
            if (k == 0) { // ATTACK on enemy: our team located it; our stage on it < 3
                want = (s.rev[team] != 0) && s.st[team] < 3 && havePos;
            } else {      // DEFEND on ours: enemy has intel; their stage on us < 3
                want = (s.p[enemy] >= need) && s.st[enemy] < 3 && havePos;
            }

            if (!mk || !want) {
                SetVisible(mk, false);
                continue;
            }

            // world-marker attachable widgets + live-camera `tag_project`.
            const uint64_t obj = net::interrogation::LockboxObject(tm);
            const bool safe = net::interrogation::LockboxSafe(tm);
            float p3[3] = { pos[0], pos[1], pos[2] };
            p3[1] += safe ? 1.35f : 1.0f;
            if (want && obj && !engine::flag::Present("t2r-int-mk-widget.txt")) {
                if (engine::flag::Present("t2r-int-tracker-attach.txt") && SiegeTrackerAttachable(k, tm, obj)) {
                    SetVisible(mk, false);   // NR siege tracker attachable
                } else if (SiegeTrackerAttachable(k, tm, obj)
                    || AttachableMarker(k, tm, obj, safe)) {
                    SetVisible(mk, false);   // attachable up: no pivot widget
                } else {
                    SetVisible(mk, true);
                }
            }

            // native `tag_project` fallback (live render camera + one-frame
            // lead `ih_lead_point`), edge clamp.
            float c[4] = { p3[0], p3[1], p3[2], 1.0f };
            float sx = 0.0f, sy = 0.0f, scale = 0.0f; bool edge = false;
            float scr[2];
            float pLead[3];
            net::match::nametag::CamFrame();
            net::match::nametag::LeadPoint(p3, pLead);
            float cLead[4] = { pLead[0], pLead[1], pLead[2], 1.0f };
            if (net::match::nametag::TagScreen(cLead, scr[0], scr[1], &edge, &scale)) {
                engine::widget::Pivot(mk, (scr[0] - 640.0f) * 3.0f - ih::kMkCX, scr[1] * 3.0f - ih::kMkCY);
            } else if (TagProject(c, sx, sy, &scale)) {
                engine::widget::Pivot(mk, (sx - 640.0f) * 3.0f - ih::kMkCX, sy * 3.0f - ih::kMkCY);
            }
            SetVisible(mk, true);

            // progress ring: stages done + the stage in progress
            float live = s.h[ut] / 100.0f;
            if (k == 0 && holdClamped > live) live = holdClamped;
            if (live > 1.0f) live = 1.0f;
            const float frac = ih::ProgressFrac(s.st[ut], live * 100.0f);

            const ih::RingFill ring = ih::RingPieces(frac);
            char name[32];
            for (int i = 0; i < ih::kRing; ++i) {
                std::snprintf(name, sizeof name, "%s.rg%d", k ? "t2rIntMk1" : "t2rIntMk0", i);
                const bool on = i < ring.full || i == ring.lead;
                SetVisible(Find(name), on);
            }

            // distance text "42 m"
            char dt[16];
            // `cam_pos_dir` + world pos -> distance metres.
            float camPos[3], camDir[3];
            int distM = 0;
            if (net::match::nametag::CamPosDir(camPos, camDir)) {
                const float dx = p3[0]-camPos[0], dy = p3[1]-camPos[1], dz = p3[2]-camPos[2];
                distM = static_cast<int>(std::sqrt(dx*dx + dy*dy + dz*dz) + 0.5f);
            }
            ih::DistanceText(dt, sizeof dt, distM);
            std::snprintf(name, sizeof name, "%s.dist", k ? "t2rIntMk1" : "t2rIntMk0");
            SetText(Find(name), dt);
        }

        // Hold prompt bottom centre: interrogation hold-to-continue progress.
        // (ext mode 0 hides the band; the native world prompt has no seam.)
        const uint64_t pr = Find("t2rIntPr");
        SetVisible(pr, false);

        // optional round progress widget t2rIntRn: hide (replaced by ring)
        SetVisible(Find("t2rIntRn"), false);
    }

    // world-marker attachable widgets. `engine::widget::AttachWidgetOnRoot`.
    bool AttachableMarker(int k, int tm, uint64_t obj, bool safe)
    {
        if (!obj) return false;
        const char* name = k
            ? "hud-buddy-status/t2r-int-mk1" : "hud-buddy-status/t2r-int-mk0";
        float off[3] = { 0.0f, 1.0f, 0.0f };
        if (safe) { off[0] = 0.425f; off[1] = 1.35f; off[2] = -0.646f; }
        bool dimmed = false;
        const uint64_t inst = engine::widget::AttachWidgetOnRoot(obj, name, off, -1, 0, &dimmed);
        if (!inst) return false;
        (void)k; (void)tm; return true;   // engine places it in the frame it draws
    }

    // NR siege tracker attachables (`t2r-int-tracker-attach.txt`).
    bool SiegeTrackerAttachable(int k, int tm, uint64_t obj)
    {
        if (!obj) return false;
        const char* name = k
            ? "t2r-hud-rogue/t2r-hud-defense-cover-tracker"
            : "t2r-hud-rogue/t2r-hud-siege-safe-tracker";
        const float off[3] = { 0.0f, 0.9f, 0.0f };
        bool dimmed = false;
        return engine::widget::AttachWidgetOnRoot(obj, name, off, -1, 0, &dimmed) != 0;
        (void)tm;
    }

    void SetProject(ProjectFn fn) { g_project = fn; }

    bool TagProject(const float c[4], float& sx, float& sy, float* scale)
    {
        if (g_project && g_project(c, sx, sy, scale)) return true;
        return FallbackProject(c, sx, sy, scale);
    }

    void Reset()
    {
        g_project = nullptr;
        engine::widget::Reset();
    }

} // namespace net::interrogation_hud
