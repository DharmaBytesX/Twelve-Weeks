#pragma once

// Pure core of tools/ext/clancard.h: the daemon's "sc=" member status tail,
// the card moment gate, the perk-pop wording and the slide / fade schedule.
// No engine calls, no Windows: mod/tests/clancard_core_test.cpp builds it
// standalone. Native widget writes and timers live in clancard.cpp.

#include <cctype>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace net::clan::card::core {

    // 1..7 are the wire codes of tools/clan_status.py; 8 / 9 arrive in scx<k>.
    enum Kind {
        kPerk = 0, kHungry, kSad, kSick, kDead, kInjured, kRecovered,
        kNew, kDepressed, kShock, kKinds
    };
    enum Expr { kNeutral = 0, kHappy, kHungryEx, kSadEx, kSickEx, kDeadEx };

    struct Card {
        int kind = 0, expr = 0, look = 0, female = 0, role = 0, icon = 0;
        char name[24]{};
        char line[160]{};
        float secs = 0.0f;
        char pic[24]{};
    };
    constexpr int kEvMax = 4;
    struct Status {
        int n = 0;
        struct Event {
            int code = 0, day = 0, female = 0, look = 0;
            char name[24]{};
        } e[kEvMax];
    };

    inline int ExprOf(int kind)
    {
        switch (kind) {
        case kHungry: return kHungryEx;
        case kSad: return kSadEx;
        case kSick: case kInjured: return kSickEx;
        case kDead: return kDeadEx;
        case kRecovered: case kPerk: return kHappy;
        default: return kNeutral;
        }
    }

    // A status update is only a pause-menu row; a perk pop is only the spawn
    // moment of a live match. Everything else is dropped silently.
    inline bool Allowed(int kind, bool inMatch, bool respawnMoment)
    {
        return kind == kPerk ? (inMatch && respawnMoment) : false;
    }

    // "sc=2 sci0=1 scd0=9 scg0=0 scl0=2 ... scm0=Cameron" in the state text.
    inline void ParseStatus(const char* t, Status& o)
    {
        o = Status{};
        const char* p = t ? std::strstr(t, " sc=") : nullptr;
        if (!p) return;
        int cnt = 0, xcode[kEvMax] = {}, code[kEvMax] = {}, day[kEvMax] = {};
        int fem[kEvMax] = {}, look[kEvMax] = {};
        char nm[kEvMax][24]{};
        while (*p) {
            while (*p == ' ') ++p;
            const char* e = p;
            while (*e && *e != ' ') ++e;
            const std::size_t len = static_cast<std::size_t>(e - p);
            if (len > 0 && len < 64) {
                char tok[64];
                std::memcpy(tok, p, len);
                tok[len] = 0;
                char* eq = std::strchr(tok, '=');
                if (eq && tok[0] == 's' && tok[1] == 'c') {
                    *eq++ = 0;
                    const char* k = tok + 2;
                    if (!*k) {
                        cnt = std::atoi(eq);
                    } else if ((k[0] == 'i' || k[0] == 'd' || k[0] == 'g' || k[0] == 'l'
                             || k[0] == 'm' || k[0] == 'x')
                               && k[1] >= '0' && k[1] < '0' + kEvMax && !k[2]) {
                        const int i = k[1] - '0';
                        const int v = std::atoi(eq);
                        switch (k[0]) {
                        case 'i': code[i] = v; break;
                        case 'x': xcode[i] = v; break;
                        case 'd': day[i] = v; break;
                        case 'g': fem[i] = v != 0; break;
                        case 'l': look[i] = v < 0 ? 0 : v > 3 ? 3 : v; break;
                        default:
                            std::snprintf(nm[i], sizeof nm[i], "%.23s", eq);
                            for (char* q = nm[i]; *q; ++q) if (*q == '_') *q = ' ';
                            break;
                        }
                    }
                }
            }
            p = e;
        }
        if (cnt > kEvMax) cnt = kEvMax;
        for (int i = 0; i < cnt; ++i) {
            const bool ext = xcode[i] == kDepressed || xcode[i] == kShock;
            if (ext) code[i] = xcode[i];
            if (code[i] < kHungry || (code[i] > kNew && !ext)) continue;
            Status::Event& ev = o.e[o.n++];
            ev.code = code[i];
            ev.day = day[i];
            ev.female = fem[i];
            ev.look = look[i];
            std::snprintf(ev.name, sizeof ev.name, "%s", nm[i][0] ? nm[i] : "Someone");
        }
    }

    inline void StatusCard(Card& c, int code, const char* name, int female,
                           int look, bool polish)
    {
        static const char* const en[kKinds] = {
            "", "HAS GONE HUNGRY", "IS GRIEVING", "HAS FALLEN SICK", "DID NOT MAKE IT",
            "IS HURT", "IS BACK ON THEIR FEET", "HAS JOINED THE CLAN",
            "HAS WITHDRAWN COMPLETELY", "IS IN SHOCK"
        };
        static const char* const plm[kKinds] = {
            "", "JEST GLODNY", "JEST W ZALOBIE", "ZACHOROWAL", "NIE PRZEZYL", "JEST RANNY",
            "STANAL NA NOGI", "DOLACZYL DO KLANU", "ZAMKNAL SIE W SOBIE", "JEST W SZOKU"
        };
        static const char* const plf[kKinds] = {
            "", "JEST GLODNA", "JEST W ZALOBIE", "ZACHOROWALA", "NIE PRZEZYLA", "JEST RANNA",
            "STANELA NA NOGI", "DOLACZYLA DO KLANU", "ZAMKNELA SIE W SOBIE", "JEST W SZOKU"
        };
        c = Card{};
        c.kind = code;
        c.expr = ExprOf(code);
        c.look = look;
        c.female = female;
        c.secs = 5.0f;
        std::snprintf(c.name, sizeof c.name, "%s", name && name[0] ? name : "Someone");
        std::snprintf(c.line, sizeof c.line, "%s",
            code > 0 && code < kKinds
                ? (polish ? (female ? plf[code] : plm[code]) : en[code]) : "");
    }

    // Identity of a "shown once" status: member name + code + day.
    inline std::uint32_t EventId(const char* name, int code, int day)
    {
        std::uint32_t h = 2166136261u;
        for (const char* s = name; *s; ++s)
            h = (h ^ static_cast<std::uint8_t>(*s)) * 16777619u;
        return (h ^ static_cast<std::uint32_t>(code) * 0x9e3779b1u) * 16777619u
             ^ static_cast<std::uint32_t>(day);
    }

    // ---- the perk pop card (clancard_widgets.add_perk_pop) -------------------
    constexpr int kQN = 4;
    constexpr float kPopX = 60.0f, kPopY = 1304.0f, kScale = 0.55f;
    constexpr int kSlideMs = 550, kFadeInMs = 250, kHoldMs = 3500, kFadeOutMs = 450;
    constexpr const char* const kLeaf[6] = { nullptr, "popBand", "popBig", "popPt", "popTx", "popSb" };
    // clancard_widgets.POP_ACCENT: medkit red, ammo amber, crafting ochre,
    // food green, water blue.
    constexpr const char* const kAccent[5] = {
        "#D2352C", "#E0A21A", "#B9822A", "#6FB24F", "#4F8FE0"
    };
    constexpr const char* const kIcon[5] = {
        "hud/weapons/consumables/health-kit.png", "hud/weapons/ammo/ammo.png",
        "hud/resources/rag.png", "streaming/t2r/icons/perk-food.png",
        "hud/weapons/consumables/bottle.png"
    };

    inline int PerkIndex(int cat) { return cat >= 1 && cat <= 5 ? cat - 1 : 0; }

    inline void CardText(char* out, std::size_t n, const Card& c, bool polish)
    {
        static const char* const art[5] = { "A ", "A ", "", "", "" };
        static const char* const en[5] = {
            "HEALTH KIT", "SPARE CLIP", "CRAFTING SUPPLIES", "FOOD", "WATER"
        };
        static const char* const pl[5] = {
            "APTECZKE", "ZAPASOWY MAGAZYNEK", "SKLADNIKI DO SKLADANIA", "JEDZENIE", "WODE"
        };
        char nm[32];
        std::snprintf(nm, sizeof nm, "%s", c.name);
        for (char* q = nm; *q; ++q)
            *q = static_cast<char>(std::toupper(static_cast<unsigned char>(*q)));
        const int i = PerkIndex(c.icon);
        // ext cc_perk_text(): the quote is char 34 around the colour, exactly as
        // the GUI2 text parser expects. One write; no placeholder pass.
        if (polish)
            std::snprintf(out, n, "%s PRZYSLAL%s CI <font color=%c%s%c>%s</font>!",
                nm, c.female ? "A" : "", 34, kAccent[i], 34, pl[i]);
        else
            std::snprintf(out, n, "%s PROVIDED YOU WITH %s<font color=%c%s%c>%s</font>!",
                nm, art[i], 34, kAccent[i], 34, en[i]);
    }

    inline void CardSub(char* out, std::size_t n, const Card& c, bool polish, bool seraphite)
    {
        static const char* const w[10] = {
            "SCAVENGER", "MEDIC", "COOK", "GUARD", "MECHANIC", "SCOUT",
            "GARDENER", "KID", "OLD-TIMER", "RADIO OPERATOR"
        };
        static const char* const s[10] = {
            "FORAGER", "HEALER", "COOK", "WATCH", "TOOLMAKER", "ARCHER",
            "GARDENER", "CHILD", "ELDER", "WEAVER"
        };
        static const char* const p[10] = {
            "ZBIERACZ", "MEDYK", "KUCHARZ", "STRAZNIK", "MECHANIK", "ZWIADOWCA",
            "OGRODNIK", "DZIECKO", "STARSZYZNA", "RADIOOPERATOR"
        };
        const int r = c.role >= 0 && c.role < 10 ? c.role : 0;
        std::snprintf(out, n, "%s - %s", polish ? p[r] : seraphite ? s[r] : w[r],
            polish ? "Z TWOJEGO KLANU" : "FROM YOUR CLAN");
    }

    // The ESCmenu row: the state word grey, the member's name white.
    inline void PauseRow(char* out, std::size_t n, int kind, const char* name,
                         int female, bool polish)
    {
        static const char* const en[kKinds] = {
            "CLAN SUPPLY", "HUNGRY", "GRIEVING", "SICK", "DEAD", "HURT", "RECOVERED",
            "NEW MEMBER", "DEPRESSED", "SHOCK"
        };
        static const char* const plm[kKinds] = {
            "ZAOPATRZENIE KLANU", "GLODNY", "W ZALOBIE", "CHORY", "NIE ZYJE", "RANNY",
            "WYZDROWIAL", "NOWY CZLONEK", "ZALAMANY", "W SZOKU"
        };
        static const char* const plf[kKinds] = {
            "ZAOPATRZENIE KLANU", "GLODNA", "W ZALOBIE", "CHORA", "NIE ZYJE", "RANNA",
            "WYZDROWIALA", "NOWA CZLONKINI", "ZALAMANA", "W SZOKU"
        };
        const int k = kind >= 0 && kind < kKinds ? kind : 0;
        const char* word = polish ? (female ? plf[k] : plm[k]) : en[k];
        std::snprintf(out, n, "<font color=%c#8C8C8C%c>%s</font>  %s", 34, 34, word,
            name && *name ? name : "Someone");
    }

    inline std::uint32_t RowHash(const char* rows[kEvMax], int n)
    {
        std::uint32_t h = 2166136261u;
        for (int i = 0; i < n; ++i)
            for (const char* p = rows[i]; *p; ++p)
                h = (h ^ static_cast<std::uint8_t>(*p)) * 16777619u;
        return h;
    }

    inline float Clamp01(float k) { return k < 0.0f ? 0.0f : k > 1.0f ? 1.0f : k; }
    inline float Ease(float k) { k = Clamp01(k); return 1.0f - (1.0f - k) * (1.0f - k) * (1.0f - k); }
    inline float Seg(float t, float a, float b) { return Clamp01((t - a) / (b - a)); }

    // One frame of cc_animate: `elapsed` is now - slide start, `holdEnd` is
    // slide + hold. The caller writes the values only when they change.
    struct PopFrame {
        float x = kPopX - 240.0f;
        float master = 0.0f, band = 0.0f, portrait = 0.0f;
        float text = 0.0f, sub = 0.0f, icon = 0.0f;
        float textDx = -14.0f, subDx = -14.0f, y = kPopY;
        bool done = false;
    };
    inline PopFrame Animate(std::uint64_t elapsed, std::uint64_t holdEnd)
    {
        PopFrame f;
        const float t = static_cast<float>(elapsed);
        const float exitK = holdEnd && elapsed > holdEnd
            ? Clamp01(static_cast<float>(elapsed - holdEnd) / kFadeOutMs) : 0.0f;
        f.done = exitK >= 1.0f;
        f.x = kPopX - 240.0f * (1.0f - Ease(t / kSlideMs));
        f.y = kPopY + 16.0f * exitK;
        f.master = (t < 120.0f ? t / 120.0f : 1.0f) * (1.0f - exitK);
        f.band = Seg(t, 0.0f, 350.0f);
        f.portrait = Seg(t, 200.0f, 550.0f);
        f.text = Seg(t, 350.0f, 750.0f);
        f.sub = Seg(t, 520.0f, 920.0f);
        f.textDx = -14.0f * (1.0f - Ease((t - 350.0f) / 400.0f));
        f.subDx = -14.0f * (1.0f - Ease((t - 520.0f) / 400.0f));
        f.icon = 0.30f * Seg(t, 450.0f, 1250.0f);
        return f;
    }

} // namespace net::clan::card::core
