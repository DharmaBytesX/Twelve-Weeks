#pragma once

#include <algorithm>
#include <cmath>
#include <cstdarg>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <string_view>

// Pure rules of tools/ext/gearup13.c and the loadout/name helpers it calls in
// tools/ext/t2r-ext.c. The native owner supplies the page stack, widgets,
// clock, locale, the live skill/weapon records and the lobby object; nothing
// here reads the engine, the OS or a file. Tests: mod/tests/gearup13_core_test.cpp.
//
// The pin set is the 2013 one from the ext: seven slots, nine option rows,
// 13 LP, six shipped customs plus at most six created ones, and a 20-letter /
// 38-byte loadout name.

namespace net::ui::gearup13::core {

    inline constexpr int      kVisibleRows = 7;
    inline constexpr int      kClassCount  = 8;
    inline constexpr int      kCustom      = 6;
    inline constexpr int      kCustomMax   = 12;
    inline constexpr int      kFirstExtra  = kCustom + kClassCount; // loadout index of created slot 7
    inline constexpr int      kSlots       = 7;
    inline constexpr int      kOptRows     = 9;
    inline constexpr int      kLpTotal     = 13;
    inline constexpr int      kMaxOptions  = 80;
    inline constexpr int      kNameMax     = 20;
    inline constexpr int      kNameBytes   = 38;
    inline constexpr int      kSkillCount  = 33;      // SK_NONE + 32 (skills.h)
    inline constexpr uint32_t kEmptyRow    = 0xffffffffu;
    inline constexpr uint64_t kSkillTag    = 0x4000000000000000ULL;

    struct SkillDef {
        uint8_t nlv = 0;
        uint8_t cost[3] = {};
        uint8_t avail = 0;
    };

    // ---- the encoded 2013 skill value (skills.h SK_V / sk_norm) -----------------
    constexpr uint64_t SkillValue(int id, int lv) noexcept
    {
        return id > 0 && lv > 0
            ? kSkillTag | (static_cast<uint64_t>(id) << 40) | (static_cast<uint64_t>(lv) << 36)
            : 0;
    }
    constexpr int SkillId(uint64_t v) noexcept
    {
        const int id = static_cast<int>((v >> 40) & 0xff);
        return (v & kSkillTag) && id > 0 && id < kSkillCount ? id : 0;
    }
    constexpr int SkillLevel(uint64_t v) noexcept
    {
        return (v & kSkillTag) ? static_cast<int>((v >> 36) & 0xf) : 0;
    }
    // ext skills.c sk_legacy / sk_norm: winmm's old skill bits must still be
    // readable from a saved loadout. Exact values, so an unrelated bit pattern
    // can never turn into a skill the player never picked.
    constexpr uint64_t SkillLegacy(uint64_t v) noexcept
    {
        switch (v) {
        case 0x001: return SkillValue(8, 1);   // HAWK-EYED
        case 0x002: return SkillValue(11, 2);  // HEAD HUNTER
        case 0x004: return SkillValue(6, 3);   // SHARP EARS
        case 0x008: return SkillValue(21, 1);  // AGILITY
        case 0x010: return SkillValue(12, 1);  // MARATHON RUNNER
        case 0x020: return SkillValue(11, 1);  // STEADY HANDS
        case 0x040: return SkillValue(12, 1);  // ADRENALINE (not in 2013)
        case 0x080: return SkillValue(10, 1);  // FIRST AID TRAINING
        case 0x200: return SkillValue(13, 1);  // COLLECTOR
        default:    return 0;
        }
    }
    inline uint64_t SkillNorm(uint64_t v) noexcept
    {
        const uint64_t norm = v && !(v & kSkillTag) ? SkillLegacy(v) : v;
        return SkillLevel(norm) ? norm : 0;
    }

    // ---- launcher rev supersession (ext loadjson.c lj_state_load / lj_user_edit) --
    // The launcher's rev and the applied rev are unix-ms integers. Only a root
    // key counts: a `"launcher_rev"` value must never be read as `"rev"` (and
    // the ext's raw fallback reads the same literal from a truncated file).
    inline int64_t JsonNumberAfterKey(std::string_view s,
                                      std::string_view quotedKey) noexcept
    {
        if (quotedKey.empty()) return 0;
        std::size_t from = 0;
        for (;;) {
            const std::size_t at = s.find(quotedKey, from);
            if (at == std::string_view::npos) return 0;
            const bool boundary = at == 0 || s[at - 1] == '{' || s[at - 1] == ','
                || s[at - 1] == ' ' || s[at - 1] == '\t'
                || s[at - 1] == '\r' || s[at - 1] == '\n';
            if (boundary) {
                std::size_t p = at + quotedKey.size();
                while (p < s.size() && (s[p] == ' ' || s[p] == '\t'
                    || s[p] == '\r' || s[p] == '\n')) ++p;
                if (p < s.size() && s[p] == ':') {
                    ++p;
                    while (p < s.size() && (s[p] == ' ' || s[p] == '\t'
                        || s[p] == '\r' || s[p] == '\n')) ++p;
                    bool neg = false;
                    if (p < s.size() && (s[p] == '-' || s[p] == '+')) {
                        neg = s[p] == '-';
                        ++p;
                    }
                    const std::size_t first = p;
                    uint64_t v = 0;
                    uint64_t over = 0;
                    const uint64_t max = static_cast<uint64_t>(
                        std::numeric_limits<int64_t>::max());
                    while (p < s.size() && s[p] >= '0' && s[p] <= '9') {
                        const uint64_t d = static_cast<uint64_t>(s[p] - '0');
                        if (v > (max - d) / 10) over = 1;
                        else v = v * 10 + d;
                        ++p;
                    }
                    // A negative rev never supersedes the default applied 0,
                    // so it is folded into "no rev" exactly like ext strtoll.
                    if (p > first && !over && !neg)
                        return v > max ? 0 : static_cast<int64_t>(v);
                }
            }
            from = at + 1;
        }
    }
    inline int64_t LauncherFileRev(std::string_view s) noexcept
    {
        return JsonNumberAfterKey(s, "\"rev\"");
    }
    inline int64_t AppliedLauncherRev(std::string_view s) noexcept
    {
        return JsonNumberAfterKey(s, "\"launcher_rev\"");
    }
    // A player edit makes a still-unapplied launcher file older than the game:
    // its rev counts as applied, so it cannot overwrite the newer in-game edit.
    inline bool SupersedeLauncher(int64_t applied, int64_t fileRev) noexcept
    {
        return fileRev > applied;
    }

    // ---- loadjson.c file format (ext loadjson.c) -------------------------------
    // The game-owned t2r-loadout.json and the launcher-owned
    // t2r-loadout-launcher.json share this shape. The reader is the ext's tiny
    // in-place JSON reader: 16 KB whole file, 640 nodes, depth 8, root object.
    inline constexpr size_t kLauncherFileMax   = 16384;
    inline constexpr size_t kLauncherBodyMax   = 8192;
    inline constexpr size_t kLauncherFileCap   = kLauncherBodyMax + 108;
    inline constexpr int    kJsonNodeMax       = 640;
    inline constexpr int    kJsonDepthMax      = 8;
    inline constexpr size_t kLauncherIdMax     = 70;
    inline constexpr char   kLauncherId[]     = "t2r-launcher";

    enum class JsonType : uint8_t { Null, Bool, Number, String, Array, Object };

    struct JsonNode {
        JsonType       type = JsonType::Null;
        double         num = 0;
        std::string_view text, key;
        int            first = -1;
        int            next = -1;
    };

    class JsonDoc {
    public:
        static constexpr int kNoNode = -1;

        // `buf` must have room for len + 1 bytes; the NUL is written here.
        bool Parse(char* buf, size_t len) noexcept
        {
            if (!buf || len > kLauncherFileMax) return false;
            buf[len] = 0;
            p_ = buf;
            end_ = buf + len;
            n_ = 0;
            err_ = false;
            dummy_ = JsonNode{};
            const int root = Value(0);
            return !err_ && root != kNoNode && nodes_[root].type == JsonType::Object;
        }
        int Root() const noexcept { return n_ > 0 ? 0 : kNoNode; }
        int Get(int node, const char* key) const noexcept
        {
            if (!key || node < 0 || node >= kJsonNodeMax
                || nodes_[node].type != JsonType::Object)
                return kNoNode;
            const std::string_view want(key);
            for (int k = nodes_[node].first; k != kNoNode; k = nodes_[k].next)
                if (nodes_[k].key == want) return k;
            return kNoNode;
        }
        int At(int node, int idx) const noexcept
        {
            if (idx < 0 || node < 0 || node >= kJsonNodeMax
                || nodes_[node].type != JsonType::Array)
                return kNoNode;
            int k = nodes_[node].first;
            while (k != kNoNode && idx-- > 0) k = nodes_[k].next;
            return k;
        }
        JsonType Type(int node) const noexcept
        {
            return node >= 0 && node < kJsonNodeMax ? nodes_[node].type : JsonType::Null;
        }
        std::string_view Text(int node) const noexcept
        {
            return Type(node) == JsonType::String ? nodes_[node].text : std::string_view{};
        }
        double Number(int node) const noexcept
        {
            return Type(node) == JsonType::Number || Type(node) == JsonType::Bool
                ? nodes_[node].num : 0;
        }
        bool Truthy(int node) const noexcept
        {
            const JsonType t = Type(node);
            return (t == JsonType::Number || t == JsonType::Bool) && nodes_[node].num != 0;
        }

    private:
        JsonNode nodes_[kJsonNodeMax + 1]{};
        JsonNode dummy_{};
        char*    p_ = nullptr;
        char*    end_ = nullptr;
        int      n_ = 0;
        bool     err_ = false;

        int New(JsonType type) noexcept
        {
            if (n_ >= kJsonNodeMax || err_) {
                err_ = true;
                dummy_ = JsonNode{};
                dummy_.type = JsonType::Null;
                return kJsonNodeMax;
            }
            JsonNode& v = nodes_[n_];
            v = JsonNode{};
            v.type = type;
            return n_++;
        }
        void Ws() noexcept
        {
            while (p_ < end_ && (*p_ == ' ' || *p_ == '\t' || *p_ == '\r' || *p_ == '\n'))
                ++p_;
        }
        std::string_view Str() noexcept
        {
            if (p_ >= end_ || *p_ != '"') { err_ = true; return {}; }
            char* start = ++p_;
            char* w = start;
            while (p_ < end_ && *p_ != '"') {
                if (*p_ == '\\') {
                    if (++p_ >= end_) { err_ = true; break; }
                    switch (*p_) {
                    case 'n': *w++ = '\n'; break;
                    case 't': *w++ = '\t'; break;
                    case 'r': *w++ = '\r'; break;
                    case 'u':
                        *w++ = '?';
                        for (int i = 0; i < 4 && p_ + 1 < end_ && p_[1] != '"'; ++i) ++p_;
                        break;
                    default: *w++ = *p_; break;
                    }
                    ++p_;
                } else *w++ = *p_++;
            }
            if (p_ >= end_ || *p_ != '"') {
                err_ = true;
                *w = 0;
                return std::string_view(start, static_cast<size_t>(w - start));
            }
            *p_ = 0;
            ++p_;
            return std::string_view(start, static_cast<size_t>(w - start));
        }
        int Value(int depth) noexcept
        {
            Ws();
            if (depth > kJsonDepthMax || err_ || p_ >= end_) {
                err_ = true;
                return New(JsonType::Null);
            }
            if (*p_ == '{' || *p_ == '[') {
                const bool obj = *p_ == '{';
                const char close = obj ? '}' : ']';
                const int o = New(obj ? JsonType::Object : JsonType::Array);
                int last = kNoNode;
                ++p_;
                Ws();
                if (p_ < end_ && *p_ == close) { ++p_; return o; }
                for (;;) {
                    std::string_view key;
                    Ws();
                    if (obj) {
                        key = Str();
                        Ws();
                        if (p_ >= end_ || *p_ != ':') { err_ = true; break; }
                        ++p_;
                    }
                    const int v = Value(depth + 1);
                    if (v >= 0 && v < kJsonNodeMax) nodes_[v].key = key;
                    if (last == kNoNode) {
                        if (o < kJsonNodeMax) nodes_[o].first = v;
                    } else if (last < kJsonNodeMax) nodes_[last].next = v;
                    last = v;
                    Ws();
                    if (err_) break;
                    if (p_ < end_ && *p_ == ',') { ++p_; continue; }
                    if (p_ < end_ && *p_ == close) { ++p_; break; }
                    err_ = true;
                    break;
                }
                return o;
            }
            if (*p_ == '"') {
                const int v = New(JsonType::String);
                if (v < kJsonNodeMax) nodes_[v].text = Str();
                return v;
            }
            if (end_ - p_ >= 4 && !std::memcmp(p_, "true", 4)) {
                p_ += 4;
                const int v = New(JsonType::Bool);
                if (v < kJsonNodeMax) nodes_[v].num = 1;
                return v;
            }
            if (end_ - p_ >= 5 && !std::memcmp(p_, "false", 5)) {
                p_ += 5;
                return New(JsonType::Bool);
            }
            if (end_ - p_ >= 4 && !std::memcmp(p_, "null", 4)) {
                p_ += 4;
                return New(JsonType::Null);
            }
            if (*p_ == '-' || (*p_ >= '0' && *p_ <= '9')) {
                char* e = nullptr;
                const double d = std::strtod(p_, &e);
                if (e == p_ || e > end_) { err_ = true; return New(JsonType::Null); }
                p_ = e;
                const int v = New(JsonType::Number);
                if (v < kJsonNodeMax) nodes_[v].num = d;
                return v;
            }
            err_ = true;
            return New(JsonType::Null);
        }
    };

    inline int64_t JsonInt(const JsonDoc& doc, int node) noexcept
    {
        if (doc.Type(node) != JsonType::Number && doc.Type(node) != JsonType::Bool)
            return 0;
        const double d = doc.Number(node);
        if (!std::isfinite(d) || d < -9223372036854775808.0
            || d >= 9223372036854775808.0)
            return 0;
        return static_cast<int64_t>(d);
    }
    inline int64_t LauncherFileRev(const JsonDoc& doc) noexcept
    {
        return JsonInt(doc, doc.Get(doc.Root(), "rev"));
    }
    inline int64_t AppliedLauncherRev(const JsonDoc& doc) noexcept
    {
        return JsonInt(doc, doc.Get(doc.Root(), "launcher_rev"));
    }

    inline size_t JsonAppend(char* b, size_t cap, size_t o,
                             const char* s, size_t len) noexcept
    {
        if (!s || o >= cap) return o + len;
        const size_t room = cap - o;
        std::memcpy(b + o, s, len < room ? len : room);
        return o + len;
    }
    inline size_t JsonAppend(char* b, size_t cap, size_t o, const char* s) noexcept
    {
        if (!s) return o;
        return JsonAppend(b, cap, o, s, std::strlen(s));
    }
    inline size_t JsonAppendFmt(char* b, size_t cap, size_t o,
                                const char* fmt, ...) noexcept
    {
        if (!fmt || o >= cap) return o;
        va_list ap;
        va_start(ap, fmt);
        va_list copy;
        va_copy(copy, ap);
        const int need = std::vsnprintf(nullptr, 0, fmt, copy);
        va_end(copy);
        if (need > 0) std::vsnprintf(b + o, cap - o, fmt, ap);
        va_end(ap);
        return o + (need > 0 ? static_cast<size_t>(need) : 0);
    }
    inline bool JsonStringSafe(const char* s) noexcept
    {
        if (!s) return false;
        for (const unsigned char* p = reinterpret_cast<const unsigned char*>(s); *p; ++p)
            if (*p == '"' || *p == '\\' || *p < 0x20) return false;
        return true;
    }
    inline size_t JsonAppendString(char* b, size_t cap, size_t o,
                                   const char* s) noexcept
    {
        if (!JsonStringSafe(s)) return JsonAppend(b, cap, o, "null");
        o = JsonAppend(b, cap, o, "\"");
        o = JsonAppend(b, cap, o, s);
        return JsonAppend(b, cap, o, "\"");
    }

    // ext LJ_SK: the launcher writes the enum token, not the UI slug.
    inline const char* LauncherSkillToken(int id) noexcept
    {
        static const char* const tokens[kSkillCount] = {
            nullptr, "SK_ZOOM", "SK_EXPLO", "SK_REVIVER", "SK_BRAWLER", "SK_COVERT",
            "SK_EARS", "SK_STRAT", "SK_HAWK", "SK_CRAFTER", "SK_FAT", "SK_SHARP",
            "SK_MARATHON", "SK_COLLECTOR", "SK_EXEC", "SK_DMGMARK", "SK_GUNSLINGER",
            "SK_BOMB", "SK_SCAV", "SK_AWARE", "SK_FORT", "SK_AGILITY", "SK_LONEWOLF",
            "SK_SECOND", "SK_JACK", "SK_LUCKY", "SK_LETHAL", "SK_RIPOSTE", "SK_GRIP",
            "SK_BLADE", "SK_HEAVY", "SK_STEADY", "SK_FOOTWORK"
        };
        return id > 0 && id < kSkillCount ? tokens[id] : nullptr;
    }
    inline int LauncherSkillId(std::string_view token) noexcept
    {
        for (int id = 1; id < kSkillCount; ++id) {
            const char* t = LauncherSkillToken(id);
            if (t && token == t) return id;
        }
        return 0;
    }

    struct LauncherExportWeapon { const char* id = nullptr; };
    struct LauncherExportRow {
        LauncherExportWeapon small, large, purch;
        uint64_t             skill[4] = {};
        int                  lp = 0;
        const char*          name = "";
    };
    struct LauncherActiveRef { bool custom = false; int index = 0; };

    inline size_t AppendLauncherWeapon(char* b, size_t cap, size_t o,
                                       const char* id) noexcept
    {
        if (!JsonStringSafe(id) || !*id) return JsonAppend(b, cap, o, "null");
        const size_t len = std::strlen(id);
        const bool supp = len > 5 && !std::memcmp(id + len - 5, "-supp", 5);
        o = JsonAppend(b, cap, o, "{\"id\":\"");
        o = JsonAppend(b, cap, o, id, supp ? len - 5 : len);
        return JsonAppendFmt(b, cap, o, "\",\"supp\":%d}", supp ? 1 : 0);
    }
    inline size_t AppendLauncherWeapon(char* b, size_t cap, size_t o,
                                       const char* id, size_t len) noexcept
    {
        if (!b || cap <= o) return o;
        if (len > cap - o - 1) len = cap - o - 1;
        char tmp[kLauncherFileMax];
        if (len >= sizeof tmp) len = sizeof tmp - 1;
        std::memcpy(tmp, id, len);
        tmp[len] = 0;
        return AppendLauncherWeapon(b, cap, o, tmp);
    }

    // The part of t2r-loadout.json that depends on the loadouts; compared to
    // skip duplicate writes, exactly like the ext's lj_body().
    inline size_t BuildLauncherBody(char* b, size_t cap,
                                    const LauncherExportRow* rows, int count,
                                    const LauncherActiveRef& active,
                                    const SkillDef defs[] = nullptr) noexcept
    {
        if (!b || !cap) return 0;
        size_t o = JsonAppendFmt(b, cap, 0,
            "\"active\":{\"kind\":\"%s\",\"i\":%d},\"custom\":[",
            active.custom ? "custom" : "class", active.index);
        for (int i = 0; rows && i < count && i < kCustomMax && o < cap; ++i) {
            const LauncherExportRow& r = rows[i];
            o = JsonAppend(b, cap, o, i ? ",{\"small\":" : "{\"small\":");
            o = AppendLauncherWeapon(b, cap, o, r.small.id);
            o = JsonAppend(b, cap, o, ",\"large\":");
            o = AppendLauncherWeapon(b, cap, o, r.large.id);
            o = JsonAppend(b, cap, o, ",\"purch\":");
            o = AppendLauncherWeapon(b, cap, o, r.purch.id);
            o = JsonAppend(b, cap, o, ",\"skills\":[");
            for (int j = 0; j < 4; ++j) {
                if (j) o = JsonAppend(b, cap, o, ",");
                const uint64_t v = SkillNorm(r.skill[j]);
                const int id = SkillId(v), lv = SkillLevel(v);
                const char* token = LauncherSkillToken(id);
                if (token && lv > 0 && (!defs || lv <= defs[id].nlv))
                    o = JsonAppendFmt(b, cap, o, "{\"id\":\"%s\",\"lv\":%d}", token, lv);
                else
                    o = JsonAppend(b, cap, o, "null");
            }
            o = JsonAppendFmt(b, cap, o, "],\"lp\":%d,\"name\":", r.lp);
            o = JsonAppendString(b, cap, o, r.name);
            o = JsonAppend(b, cap, o, "}");
        }
        return JsonAppend(b, cap, o, "]");
    }
    inline size_t BuildLauncherFile(char* b, size_t cap, int64_t rev,
                                    int64_t applied, const char* body) noexcept
    {
        if (!b || !cap) return 0;
        return static_cast<size_t>(std::snprintf(b, cap,
            "{\"format\":1,\"rev\":%lld,\"launcher_rev\":%lld,%s}\n",
            static_cast<long long>(rev), static_cast<long long>(applied),
            body ? body : ""));
    }

    // ---- import decisions (lj_pick_w / lj_pick_sk / lj_import gates) ------------
    enum class LauncherWeaponChoice : uint8_t { Keep, None, Spec };
    struct LauncherWeaponPick {
        LauncherWeaponChoice choice = LauncherWeaponChoice::Keep;
        std::string_view     id;
        char                 spec[kLauncherIdMax + 8] = {};
    };
    inline LauncherWeaponPick LauncherWeaponPickFromJson(const JsonDoc& doc,
                                                         int node,
                                                         bool allowNone) noexcept
    {
        LauncherWeaponPick out;
        if (doc.Type(node) == JsonType::Null) {
            if (allowNone) out.choice = LauncherWeaponChoice::None;
            return out;
        }
        std::string_view id;
        bool supp = false;
        if (doc.Type(node) == JsonType::String) id = doc.Text(node);
        else if (doc.Type(node) == JsonType::Object) {
            id = doc.Text(doc.Get(node, "id"));
            supp = doc.Truthy(doc.Get(node, "supp"));
        }
        if (id.empty() || id.size() > kLauncherIdMax) return out;
        out.id = id;
        const size_t len = id.size() + (supp ? 5 : 0);
        if (len >= sizeof out.spec) return out;
        std::memcpy(out.spec, id.data(), id.size());
        if (supp) std::memcpy(out.spec + id.size(), "-supp", 5);
        out.spec[len] = 0;
        out.choice = LauncherWeaponChoice::Spec;
        return out;
    }
    inline bool LauncherIsNotForSale(const LauncherWeaponPick& pick) noexcept
    {
        return pick.choice == LauncherWeaponChoice::Spec && pick.id == kLauncherId;
    }

    enum class LauncherSkillChoice : uint8_t { Keep, Clear, Value };
    struct LauncherSkillPick {
        LauncherSkillChoice choice = LauncherSkillChoice::Keep;
        int                 id = 0;
        int                 lv = 0;
    };
    inline LauncherSkillPick LauncherSkillPickFromJson(const JsonDoc& doc,
        int node, uint32_t& used, const SkillDef defs[]) noexcept
    {
        LauncherSkillPick out;
        if (doc.Type(node) == JsonType::Null) { out.choice = LauncherSkillChoice::Clear; return out; }
        if (doc.Type(node) != JsonType::Object) return out;
        const int id = LauncherSkillId(doc.Text(doc.Get(node, "id")));
        const int lv = static_cast<int>(JsonInt(doc, doc.Get(node, "lv")));
        if (!id || !defs || lv < 1 || lv > defs[id].nlv) return out;
        if (used & (1u << id)) { out.choice = LauncherSkillChoice::Clear; return out; }
        used |= 1u << id;
        out.choice = LauncherSkillChoice::Value;
        out.id = id;
        out.lv = lv;
        return out;
    }

    struct LauncherActivePick {
        bool valid = false;
        bool custom = false;
        int  index = 0;
    };
    inline LauncherActivePick LauncherActiveFromJson(const JsonDoc& doc,
                                                     int customCount,
                                                     int classCount) noexcept
    {
        LauncherActivePick out;
        const int ac = doc.Get(doc.Root(), "active");
        const std::string_view kind = doc.Text(doc.Get(ac, "kind"));
        const int idx = static_cast<int>(JsonInt(doc, doc.Get(ac, "i")));
        if (kind == "custom" && idx >= 0 && idx < customCount) {
            out.valid = true; out.custom = true; out.index = idx;
        } else if (kind == "class" && idx >= 0 && idx < classCount) {
            out.valid = true; out.index = idx;
        }
        return out;
    }
    inline bool LauncherGateOpen(bool pageOpen, bool inMatch,
                                 bool pending, bool snapshot) noexcept
    {
        if (pageOpen) return false;
        return inMatch || (!pending && !snapshot);
    }
    struct LauncherStamp { uint64_t time = 0; uint32_t size = 0; bool seen = false; };
    inline bool LauncherStampChanged(const LauncherStamp& s, uint64_t time,
                                     uint32_t size) noexcept
    {
        return !s.seen || s.time != time || s.size != size;
    }
    inline void LauncherNoteStamp(LauncherStamp& s, uint64_t time,
                                  uint32_t size) noexcept
    {
        s.time = time; s.size = size; s.seen = true;
    }

    enum Slot : int { GS_SMALL = 0, GS_LARGE, GS_SK1, GS_SK2, GS_SK3, GS_SK4, GS_PURCH };
    enum Kind : int { GO_NONE = 0, GO_GUN, GO_PURCH, GO_SKILL };
    enum class Deny : uint8_t { None, Locked, Duplicate, Budget, Invalid };

    struct Loadout {
        uint32_t w[3] = { kEmptyRow, 0, kEmptyRow };
        uint64_t k[3] = {};
        uint64_t s4 = 0;
    };

    struct Option {
        int      kind = GO_NONE;
        uint32_t row = 0;
        uint32_t base = 0;
        int      supp = 0;
        int      sj = -1;
    };

    constexpr bool IsSkillSlot(int s) noexcept { return s >= GS_SK1 && s <= GS_SK4; }
    constexpr int  SlotWeapon(int s) noexcept    // lobby weapon slot: 0 large, 1 small, 2 purchasable
    {
        return s == GS_LARGE ? 0 : s == GS_SMALL ? 1 : 2;
    }
    inline const char* SlotHead(int s) noexcept
    {
        static const char* const H[kSlots] = {
            "SMALL FIREARM", "LARGE FIREARM", "SURVIVAL SKILL 1", "SURVIVAL SKILL 2",
            "SURVIVAL SKILL 3", "SURVIVAL SKILL 4", "PURCHASABLE",
        };
        return s >= 0 && s < kSlots ? H[s] : "";
    }
    inline const char* SlotNoneName(int s) noexcept
    {
        static const char* const N[kSlots] = {
            "NO SMALL FIREARM", "NO LARGE FIREARM", "NOTHING", "NOTHING",
            "NOTHING", "NOTHING", "NO PURCHASABLE",
        };
        return s >= 0 && s < kSlots ? N[s] : "";
    }
    inline const char* Roman(int lv) noexcept
    {
        static const char* const R[4] = { "", "I", "II", "III" };
        return lv >= 1 && lv <= 3 ? R[lv] : "";
    }

    inline void CostText(char* out, size_t cap, int lp) noexcept
    {
        if (!out || !cap) return;
        if (lp > 0) std::snprintf(out, cap, "%d LP", lp);
        else std::snprintf(out, cap, "FREE");
    }
    inline int LeftLp(int cost) noexcept { return kLpTotal - cost; }
    inline void LpText(char* out, size_t cap, int left) noexcept
    {
        if (!out || !cap) return;
        std::snprintf(out, cap, "%d | %d", left < 0 ? 0 : left, kLpTotal);
    }

    // ---- loadout index <-> list position ---------------------------------------
    // Positions are [custom slots 0..n-1][CREATE LOADOUT][8 classes]. Created
    // customs keep loadout indexes kFirstExtra + slot - kCustom so saved indexes
    // of the six original customs and of the classes never move.
    inline int SlotOfIndex(int idx) noexcept
    {
        if (idx >= 0 && idx < kCustom) return idx;
        if (idx >= kFirstExtra && idx < kFirstExtra + kCustomMax - kCustom)
            return idx - kFirstExtra + kCustom;
        return -1;
    }
    inline int ClassOfIndex(int idx) noexcept
    {
        return idx >= kCustom && idx < kFirstExtra ? idx - kCustom : -1;
    }
    inline int IndexOfSlot(int slot) noexcept
    {
        if (slot < 0 || slot >= kCustomMax) return 0;
        return slot < kCustom ? slot : kFirstExtra + slot - kCustom;
    }
    inline int PosIndex(int pos, int n) noexcept
    {
        if (pos < 0) return -1;
        if (pos < n) return IndexOfSlot(pos);
        if (pos == n) return -1;                    // CREATE LOADOUT
        const int c = pos - n - 1;
        return c >= 0 && c < kClassCount ? kCustom + c : -1;
    }
    inline int IndexPos(int idx, int n) noexcept
    {
        const int slot = SlotOfIndex(idx);
        if (slot >= 0) return slot;   // the ext keeps a created slot's position even before it exists
        const int cls = ClassOfIndex(idx);
        return cls >= 0 ? n + 1 + cls : 0;
    }
    inline int RowLen(int row, int n) noexcept { return row == 0 ? n + 1 : kClassCount; }
    inline int PosRow(int pos, int n) noexcept { return pos <= n ? 0 : 1; }
    inline int PosCol(int pos, int n) noexcept { return pos <= n ? pos : pos - n - 1; }
    inline int RcPos(int row, int col, int n) noexcept { return row == 0 ? col : n + 1 + col; }
    inline int WidPos(int w, int coff, int n) noexcept
    {
        if (w < 0 || w >= kVisibleRows + kClassCount) return -1;
        if (w < kVisibleRows) return coff + w <= n ? coff + w : -1;
        const int c = w - kVisibleRows;
        return c < kClassCount ? n + 1 + c : -1;
    }
    inline void ScrollTo(int pos, int& coff, int& cloff, int n) noexcept
    {
        if (pos >= 0 && PosRow(pos, n) == 0) {
            if (pos < coff) coff = pos;
            if (pos >= coff + kVisibleRows) coff = pos - kVisibleRows + 1;
        }
        const int mx = RowLen(0, n) > kVisibleRows ? RowLen(0, n) - kVisibleRows : 0;
        if (coff > mx) coff = mx;
        if (coff < 0) coff = 0;
        cloff = 0;
    }
    inline int ScrollWindow(int off, int n, int delta, int shown = kOptRows) noexcept
    {
        int v = off - delta;
        const int mx = n > shown ? n - shown : 0;
        if (v < 0) v = 0;
        if (v > mx) v = mx;
        return v;
    }
    inline void FocusOption(int i, int n, int& opt, int& off) noexcept
    {
        if (n <= 0) { opt = 0; off = 0; return; }
        if (i < 0) i = 0;
        if (i >= n) i = n - 1;
        opt = i;
        if (opt < off) off = opt;
        else if (opt >= off + kOptRows) off = opt - kOptRows + 1;
        if (off > n - kOptRows) off = n > kOptRows ? n - kOptRows : 0;
        if (off < 0) off = 0;
    }

    inline uint64_t SlotSkill(const Loadout& l, int k, uint64_t s4) noexcept
    {
        return SkillNorm(k >= 0 && k < 3 ? l.k[k] : s4);
    }
    inline int SkillSpend(const Loadout& l, uint64_t s4, const SkillDef defs[]) noexcept
    {
        int lp = 0;
        for (int i = 0; i < 4; ++i) {
            const uint64_t v = SlotSkill(l, i, s4);
            const int id = SkillId(v), lv = SkillLevel(v);
            if (id > 0 && lv > 0 && id < kSkillCount && lv <= defs[id].nlv)
                lp += defs[id].cost[lv - 1];
        }
        return lp;
    }

    // ---- options of a slot -----------------------------------------------------
    struct OptionSources {
        int  base[2] = { 0, 0 };            // base rows of the large / small tables
        int  purch = 0;                     // purchasable rows
        bool large = false;                 // table installed / readable
        const int* supp = nullptr;          // base[ws] suppressed row indexes, -1 if none
        int  skillCount = kSkillCount;      // SK_COUNT from the live table
    };

    inline int BuildOptions(int slot, const OptionSources& s, Option* out, int cap) noexcept
    {
        if (!out || cap <= 0) return 0;
        int n = 0;
        auto add = [&](int kind, uint32_t row, uint32_t base, int sj) {
            if (n < cap && n < kMaxOptions) out[n++] = Option{ kind, row, base, 0, sj };
        };
        if (slot != GS_SMALL) add(GO_NONE, kEmptyRow, 0, -1); // a secondary must be picked
        if (slot == GS_SMALL || slot == GS_LARGE) {
            const int ws = SlotWeapon(slot);
            if (ws == 0 && (!s.large || s.base[0] <= 0)) return n;
            for (int i = 0; i < s.base[ws] && i < 40; ++i) {
                const int sj = s.supp && s.base[ws] > 0 ? s.supp[i] : -1;
                add(GO_GUN, static_cast<uint32_t>(i), static_cast<uint32_t>(i), sj);
            }
        } else if (slot == GS_PURCH) {
            for (int i = 0; i < s.purch && i < 40; ++i)
                add(GO_PURCH, static_cast<uint32_t>(i), static_cast<uint32_t>(i), -1);
        } else if (IsSkillSlot(slot)) {
            const int count = s.skillCount > kSkillCount ? kSkillCount : s.skillCount;
            for (int id = 1; id < count; ++id) add(GO_SKILL, static_cast<uint32_t>(id), 0, -1);
        }
        return n;
    }

    // rowValid tells whether `row` indexes the live weapon table. The ext's
    // GO_NONE row also matches a stale row that is no longer in the table.
    inline bool OptionEqual(int slot, const Option& o, const Loadout& cur,
        const int levels[], const int inSlot[], bool rowValid, uint64_t s4 = 0) noexcept
    {
        if (o.kind == GO_NONE) {
            if (IsSkillSlot(slot)) return SlotSkill(cur, slot - GS_SK1, s4) == 0;
            const uint32_t w = cur.w[SlotWeapon(slot)];
            return w == kEmptyRow || !rowValid;
        }
        if (o.kind == GO_SKILL) {
            const int id = static_cast<int>(o.row);
            const int sk = slot - GS_SK1;
            return inSlot && sk >= 0 && sk < 4 && inSlot[sk] == id
                && levels && id >= 0 && id < kSkillCount
                && SkillLevel(SlotSkill(cur, sk, s4)) == levels[id];
        }
        const uint32_t w = cur.w[SlotWeapon(slot)];
        return w == o.row || (o.sj >= 0 && w == static_cast<uint32_t>(o.sj));
    }
    inline int OptionVariant(int slot, const Option& o, const Loadout& cur) noexcept
    {
        if (o.kind != GO_GUN || o.sj < 0) return -1;
        const uint32_t w = cur.w[SlotWeapon(slot)];
        return w == static_cast<uint32_t>(o.sj) ? 1 : w == o.row ? 0 : -1;
    }
    inline uint32_t OptionRowNow(int slot, const Option& o, const Loadout& cur) noexcept
    {
        return OptionVariant(slot, o, cur) == 1 ? static_cast<uint32_t>(o.sj) : o.row;
    }
    inline int EquippedIndex(int slot, const Loadout& cur, const Option* opts, int n,
        const int levels[], const int inSlot[], bool rowValid, uint64_t s4 = 0) noexcept
    {
        if (!opts || n <= 0) return 0;
        if (IsSkillSlot(slot)) {
            const int id = SkillId(SlotSkill(cur, slot - GS_SK1, s4));
            for (int i = 0; i < n; ++i)
                if (opts[i].kind == GO_SKILL && static_cast<int>(opts[i].row) == id) return i;
            return 0;
        }
        for (int i = 0; i < n; ++i)
            if (OptionEqual(slot, opts[i], cur, levels, inSlot, rowValid)) return i;
        return 0;
    }

    // ---- denied equips ---------------------------------------------------------
    // Spend is the LP of the loadout after the proposed change; the caller passes
    // `after` so the same rule covers guns and skills without reading a table.
    inline Deny GunDeny(int ws, uint32_t row, uint32_t count, int after) noexcept
    {
        if (ws < 0 || ws > 2 || (row != kEmptyRow && row >= count)) return Deny::Invalid;
        return after > kLpTotal ? Deny::Budget : Deny::None;
    }
    inline Deny SkillDeny(int id, int lv, const SkillDef& def, int otherSlot, int slot,
        uint64_t current, uint64_t value, int after) noexcept
    {
        if (id <= 0 || id >= kSkillCount || lv < 1 || lv > def.nlv) return Deny::Invalid;
        if (!(def.avail & (1u << (lv - 1)))) return Deny::Locked;
        if (otherSlot >= 0 && otherSlot != slot) return Deny::Duplicate;
        if (current == value) return Deny::None;
        return after > kLpTotal ? Deny::Budget : Deny::None;
    }

    // ---- UTF-8 loadout names (t2r-ext.c lo_nm_clean / gearup13.c GN) -----------
    inline uint32_t NameUpper(uint32_t c) noexcept
    {
        if (c >= 'a' && c <= 'z') return c - 32;
        if (c == 0xB5) return 0;                       // micro sign maps outside the range
        if (c >= 0xE0 && c <= 0xFE && c != 0xF7) return c - 0x20;
        if (c == 0xFF) return 0x178;
        if (c == 0x131) return 'I';
        if (c == 0x149) return 'N';
        if (c == 0x17F) return 'S';
        if ((c >= 0x100 && c <= 0x137) || (c >= 0x14A && c <= 0x177))
            return c & 1 ? c - 1 : c;
        if ((c >= 0x139 && c <= 0x148) || (c >= 0x179 && c <= 0x17E))
            return c & 1 ? c : c - 1;
        return c;
    }
    inline const uint8_t* NameDecode(const uint8_t* p, uint32_t* c) noexcept
    {
        if (!p || !c) return p;
        if (p[0] < 0x80) { *c = p[0]; return p + 1; }
        if ((p[0] & 0xE0) == 0xC0 && (p[1] & 0xC0) == 0x80) {
            *c = (static_cast<uint32_t>(p[0] & 0x1F) << 6) | (p[1] & 0x3F);
            return p + 2;
        }
        if ((p[0] & 0xF0) == 0xE0 && (p[1] & 0xC0) == 0x80 && (p[2] & 0xC0) == 0x80) {
            *c = (static_cast<uint32_t>(p[0] & 0x0F) << 12)
               | (static_cast<uint32_t>(p[1] & 0x3F) << 6) | (p[2] & 0x3F);
            return p + 3;
        }
        if ((p[0] & 0xF8) == 0xF0 && (p[1] & 0xC0) == 0x80
            && (p[2] & 0xC0) == 0x80 && (p[3] & 0xC0) == 0x80) {
            *c = 0x10000; return p + 4;
        }
        *c = 0xFFFD;
        return p + 1;
    }
    inline int NamePut(char* out, int o, uint32_t x) noexcept
    {
        if (x < 0x80) out[o++] = static_cast<char>(x);
        else {
            out[o++] = static_cast<char>(0xC0 | (x >> 6));
            out[o++] = static_cast<char>(0x80 | (x & 0x3F));
        }
        return o;
    }
    inline bool NameAllowed(uint32_t x) noexcept
    {
        if (!x || x < 0x20 || (x >= 0x7F && x < 0xA0) || x > 0x17F) return false;
        return x != '<' && x != '>' && x != '"' && x != 92;
    }
    // idx >= 0 turns the default label "CUSTOM LOADOUT n" into "" (matching the
    // launcher's cleanName). Returns the letter count.
    inline int NameClean(const char* in, char* out, size_t cap, int idx) noexcept
    {
        if (!out || !cap) return 0;
        out[0] = 0;
        if (cap < static_cast<size_t>(kNameBytes + 2)) return 0;
        int n = 0, o = 0;
        bool full = false;
        const uint8_t* p = reinterpret_cast<const uint8_t*>(in ? in : "");
        while (*p && !full) {
            uint32_t c = 0;
            p = NameDecode(p, &c);
            uint32_t u[2] = { c, 0 };
            int nu = 1;
            if (c == 0xDF) { u[0] = u[1] = 'S'; nu = 2; }
            else u[0] = NameUpper(c);
            for (int k = 0; k < nu; ++k) {
                uint32_t x = u[k];
                if (x == 9 || x == 10 || x == 13 || x == 11 || x == 12 || x == 0xA0) x = ' ';
                if (!NameAllowed(x)) continue;
                if (x == ' ' && (!o || out[o - 1] == ' ')) continue;
                const int w = x < 0x80 ? 1 : 2;
                if (n >= kNameMax || o + w > kNameBytes) { full = true; break; }
                o = NamePut(out, o, x);
                ++n;
            }
        }
        while (o && out[o - 1] == ' ') { --o; --n; }
        out[o] = 0;
        if (idx >= 0 && idx < kCustomMax) {
            char d[32];
            std::snprintf(d, sizeof d, "CUSTOM LOADOUT %d", idx + 1);
            if (!std::strcmp(out, d)) { out[0] = 0; n = 0; }
        }
        return n;
    }

    struct NameEdit {
        uint32_t cp[kNameMax]{};
        int  n = 0, cur = 0;
        bool sel = false, dflt = false;
        int  mode = 0, slot = -1;
    };
    inline int NameBytes(const NameEdit& e) noexcept
    {
        int b = 0;
        for (int i = 0; i < e.n; ++i) b += e.cp[i] < 0x80 ? 1 : 2;
        return b;
    }
    inline void NameUtf8(char* out, size_t cap, const NameEdit& e, int from, int to) noexcept
    {
        if (!out || !cap) return;
        int o = 0;
        for (int i = from; i < to && i < e.n && o + 2 < static_cast<int>(cap); ++i)
            o = NamePut(out, o, e.cp[i]);
        out[o] = 0;
    }
    inline bool NameInsert(NameEdit& e, uint32_t cp) noexcept
    {
        const uint32_t x = NameUpper(cp);
        if (!x || !NameAllowed(x)) return false;
        if (e.n >= kNameMax || NameBytes(e) + (x < 0x80 ? 1 : 2) > kNameBytes) return false;
        for (int i = e.n; i > e.cur; --i) e.cp[i] = e.cp[i - 1];
        e.cp[e.cur++] = x;
        ++e.n;
        return true;
    }
    inline void NameDelete(NameEdit& e, bool before) noexcept
    {
        const int at = before ? e.cur - 1 : e.cur;
        if (at < 0 || at >= e.n) return;
        for (int i = at; i + 1 < e.n; ++i) e.cp[i] = e.cp[i + 1];
        --e.n;
        if (before) --e.cur;
    }
    inline void NameUnselect(NameEdit& e, bool clear) noexcept
    {
        if (!e.sel) return;
        e.sel = false;
        if (clear) { e.n = 0; e.cur = 0; }
    }
    // Pad letters are the ext's GN_PAD; callers may pass their own list. A new
    // letter at the end starts from 'A' (up) or '+' (down).
    inline void NamePadLetter(NameEdit& e, int dir, const uint32_t* pad, int npad) noexcept
    {
        if (!pad || npad <= 0) return;
        if (e.cur >= e.n) {
            if (NameInsert(e, NameUpper(dir > 0 ? 'A' : '+'))) --e.cur;
            return;
        }
        int k = 0;
        for (int i = 0; i < npad; ++i) if (pad[i] == e.cp[e.cur]) { k = i; break; }
        for (int t = 0; t < npad; ++t) {
            k = (k + (dir > 0 ? 1 : npad - 1)) % npad;
            const uint32_t c = pad[k];
            const int w = (c < 0x80 ? 1 : 2) - (e.cp[e.cur] < 0x80 ? 1 : 2);
            if (NameBytes(e) + w <= kNameBytes) { e.cp[e.cur] = c; return; }
        }
    }
    inline void NameText(char* out, size_t cap, const NameEdit& e, uint64_t now) noexcept
    {
        if (!out || !cap) return;
        const bool blink = ((now / 530) & 1) != 0;
        if (e.sel) {
            char a[128];
            NameUtf8(a, sizeof a, e, 0, e.n);
            std::snprintf(out, cap, "<font color=\"#8C8C8C\">%s</font>%s", a, blink ? " " : "_");
            return;
        }
        char a[128], c[8], z[128];
        NameUtf8(a, sizeof a, e, 0, e.cur);
        if (e.cur < e.n) {
            const int w = NamePut(c, 0, e.cp[e.cur]);
            c[w] = 0;
            NameUtf8(z, sizeof z, e, e.cur + 1, e.n);
        } else {
            std::snprintf(c, sizeof c, "%s", blink ? " " : "_");
            z[0] = 0;
        }
        std::snprintf(out, cap, "%s<font color=\"#8C8C8C\">%s</font>%s", a, c, z);
    }

    // ---- fit / fade helpers shared by the two views ---------------------------
    inline float Ease(float t) noexcept
    {
        if (t <= 0.0f) return 0.0f;
        if (t >= 1.0f) return 1.0f;
        const float u = 1.0f - t;
        return 1.0f - u * u * u;
    }
    inline float FitScale(float est, float box) noexcept
    {
        if (est <= 0.0f) return 1.0f;
        const float sc = est > box ? box / est : 1.0f;
        return sc < 0.6f ? 0.6f : sc;
    }
    inline float FadeMax(const char* path) noexcept
    {
        if (!path) return 1.0f;
        if (std::strstr(path, "Fill")) return 14.0f / 255.0f;
        if (std::strstr(path, "Frame") || std::strstr(path, "Fo")) return 180.0f / 255.0f;
        if (std::strstr(path, "Arrow")) return 220.0f / 255.0f;
        return 1.0f;
    }

    // ---- text measurement (gu_cw / gu_est / gu_fit / gu_desc_fit) --------------
    // The caller passes the ALREADY TRANSLATED string: the native engine setter
    // translates an unmodified write itself, so only a truncated string is
    // written pre-translated. Colour / glyph tags and UTF-8 continuation bytes
    // are ignored, exactly as in the ext.
    inline float CharWidth(unsigned char c) noexcept
    {
        return c == ' ' ? 0.40f : ((c >= 'a' && c <= 'z') || c >= 0x80 ? 0.62f : 0.80f);
    }
    inline float Est(const char* translated, float pt) noexcept
    {
        if (!translated) return 0.0f;
        float w = 0.0f;
        bool tag = false;
        for (const unsigned char* p = reinterpret_cast<const unsigned char*>(translated); *p; ++p) {
            if (*p == '<') { tag = true; continue; }
            if (tag) { if (*p == '>') tag = false; continue; }
            if ((*p & 0xC0) == 0x80) continue;
            w += CharWidth(*p);
        }
        return w * pt;
    }

    // Returns the text to write. `out` holds either the original source or the
    // translated string cut at the ext's 0.6-scale budget with "..." appended.
    inline const char* FitText(char* out, size_t cap, const char* source,
        const char* translated, float box, float pt) noexcept
    {
        const char* src = source ? source : "";
        const char* tr = translated ? translated : src;
        if (!out || cap < 4 || pt <= 0.0f) return src;
        const float est = Est(tr, pt);
        const float sc = FitScale(est, box);
        if (est * sc > box * 1.02f && !std::strchr(tr, '<')) {
            const float lim = box / (pt * 0.6f) - 3 * 0.80f;
            float acc = 0.0f;
            size_t n = 0;
            for (const unsigned char* q = reinterpret_cast<const unsigned char*>(tr);
                *q && n + 4 < cap; ++q) {
                if ((*q & 0xC0) != 0x80) {
                    acc += CharWidth(*q);
                    if (acc > lim) break;
                }
                out[n++] = static_cast<char>(*q);
            }
            while (n > 0 && (static_cast<unsigned char>(out[n - 1]) & 0xC0) == 0x80) --n;
            if (n > 0 && (static_cast<unsigned char>(out[n - 1]) & 0x80)
                && (static_cast<unsigned char>(out[n - 1]) & 0xC0) == 0xC0) --n;
            while (n > 0 && out[n - 1] == ' ') --n;
            std::memcpy(out + n, "...", 4);
            return out;
        }
        std::snprintf(out, cap, "%s", src);
        return out;
    }

    inline int DescLines(const char* translated, float box, float pt) noexcept
    {
        const char* q = translated ? translated : "";
        int lines = 0;
        if (box <= 0.0f || pt <= 0.0f) return 1;
        for (;;) {
            const char* e = std::strchr(q, '\n');
            char tmp[400];
            size_t n = e ? static_cast<size_t>(e - q) : std::strlen(q);
            if (n >= sizeof tmp) n = sizeof tmp - 1;
            std::memcpy(tmp, q, n);
            tmp[n] = 0;
            const float w = Est(tmp, pt) * 1.12f;
            lines += n ? static_cast<int>(std::ceil(w / box)) : 1;
            if (!e) break;
            q = e + 1;
        }
        return lines > 0 ? lines : 1;
    }
    inline float DescScale(const char* translated, float box, float pt, float avail) noexcept
    {
        const int lines = DescLines(translated, box, pt);
        float sc = avail > 0.0f && pt > 0.0f
            ? avail / (static_cast<float>(lines) * pt * 1.7f) : 1.0f;
        if (sc > 1.0f) sc = 1.0f;
        if (sc < 0.72f) sc = 0.72f;
        return sc;
    }

    // ---- detail panel data (t2r-ext.c GUN_STATS / gu_ammo_icon) ---------------
    struct GunStats {
        const char* sid;
        uint8_t     rof, reload, damage, accuracy;
    };
    inline constexpr GunStats kGunStats[] = {
        { "rifle-vepr", 6, 5, 5, 7 }, { "rifle-remington-bolt", 3, 3, 9, 10 },
        { "rifle-mpx5", 7, 6, 3, 5 }, { "shotgun-baserri-over-under", 2, 3, 10, 2 },
        { "shotgun-remington-pump", 6, 3, 10, 3 }, { "bow-ellie", 3, 5, 8, 6 },
        { "crossbow", 2, 3, 8, 7 }, { "bow-explosive", 6, 3, 9, 3 },
        { "pistol-beretta", 7, 8, 3, 5 }, { "pistol-glock", 7, 7, 3, 4 },
        { "pistol-revolver-taurus", 4, 4, 5, 6 }, { "rifle-m14-semi", 5, 5, 5, 8 },
        { "rifle-burst", 7, 6, 4, 4 }, { "pistol-cz75-enforcer", 6, 7, 4, 7 },
        { "pistol-snubby", 7, 4, 4, 3 }, { "shotgun-tactical", 2, 4, 8, 6 },
        { "shotgun-shorty", 2, 3, 10, 1 }, { "pistol-el-diablo", 2, 4, 9, 9 },
        { "rifle-frontier", 1, 4, 9, 9 },
        { "rifle-assault-firefly-ellie-player", 9, 6, 3, 5 }, { "rifle-galil", 10, 6, 2, 4 },
        { "rifle-vintage", 2, 4, 8, 6 }, { "rifle-milsniper", 3, 3, 9, 10 },
        { "flamethrower", 10, 4, 10, 1 }, { "shotgun-dragon", 2, 3, 10, 2 },
        { "t2r-launcher", 6, 3, 9, 3 },
    };
    inline bool GunStatsFor(const char* sid, int out[4]) noexcept
    {
        if (!out || !sid) return false;
        for (const GunStats& s : kGunStats) {
            if (std::strcmp(s.sid, sid)) continue;
            out[0] = s.rof; out[1] = s.reload; out[2] = s.damage; out[3] = s.accuracy;
            return true;
        }
        return false;
    }
    inline const char* AmmoIcon(const char* sid) noexcept
    {
        if (!sid || !*sid) return "hud/weapons/ammo/ammo-rifle-light.png";
        if (std::strstr(sid, "explosive")) return "hud/weapons/ammo/ammo-arrow-explosive_small.png";
        if (std::strstr(sid, "bow")) return "hud/weapons/ammo/ammo-arrow_small.png";
        if (std::strstr(sid, "flame")) return "hud/weapons/ammo/ammo-firethrower_health-hud.png";
        if (std::strstr(sid, "shotgun")) return "hud/weapons/ammo/ammo-shotgun_small.png";
        if (std::strstr(sid, "pistol") || std::strstr(sid, "revolver"))
            return "hud/weapons/ammo/ammo-pistol-light.png";
        return "hud/weapons/ammo/ammo-rifle-light.png";
    }

} // namespace net::ui::gearup13::core
