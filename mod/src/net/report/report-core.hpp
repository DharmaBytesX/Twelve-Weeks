#pragma once

// Pure rules of tools/ext/report.c (reference Twelve-Weeks-Main, build 202):
// the 7 report reasons + server bits, the report text wrapper, the match-list
// parse (0xD7) + report result parse (0xD5), name matching, payload layout,
// and the player-facing failure lines. No engine, network, widget or clock.
// Tests: mod/tests/report_core_test.cpp.

#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <string>
#include <cstdio>
#include <strings.h>

namespace net::report::core {

    inline constexpr int kReasons = 7;   // ext RP_N

    // ext RP_TAG (= report_widgets.REASONS).
    inline constexpr const char* kTag[kReasons] = {
        "CHEATING", "EXPLOITING", "VOICE ABUSE", "CHAT ABUSE",
        "OFFENSIVE NAME", "GRIEFING", "OTHER",
    };
    // ext RP_BITS (server bits; daemon reportbox-1125 adds 32/64/128; older
    // server keeps bits & 31 so those read "other").
    inline constexpr uint8_t kBits[kReasons] = { 32, 64, 128, 128, 128, 8, 16 };

    inline constexpr int kMaxText = 200;    // UI field length
    inline constexpr int kMaxTextWire = 600; // daemon text cap
    inline constexpr int kMidLen = 8;       // match id (8 hex)
    inline constexpr int kSteamLen = 8;     // (match id hex length; steam id string carried by daemon)

    inline bool ValidReason(int r) noexcept { return r >= 0 && r < kReasons; }

    // ext rp_name_eq: server roster name (cut to 31) vs scoreboard name.
    inline bool NameEq(const char* a, const char* b) noexcept
    {
        if (!a || !b || !a[0]) return false;
        const size_t la = std::strlen(a);
        if (la >= 31) return ::strncasecmp(a, b, la) == 0;
        return ::strcasecmp(a, b) == 0;
    }

    // ext rp_row_ok: a reportable row.
    inline bool RowOk(const char* nm, bool isMe) noexcept
    {
        return nm && nm[0] && std::strncmp(nm, "PLAYER ", 7) != 0
            && std::strcmp(nm, "-") != 0 && !isMe;
    }

    // ext wtext: "[TAG]" or "[TAG] <text>". Returns full string.
    inline void WrapText(int reason, const char* text, char* out, size_t cap) noexcept
    {
        if (!out || cap == 0) return;
        out[0] = 0;
        const char* tag = ValidReason(reason) ? kTag[reason] : kTag[kReasons - 1];
        if (text && text[0])
            std::snprintf(out, cap, "[%s] %s", tag, text);
        else
            std::snprintf(out, cap, "[%s]", tag);
    }

    // 0xD4 payload size: 64 + 1 + 1 + 1 + 8 + 2 + tl. tl clamped to kMaxTextWire.
    inline int PayloadLen(int textLen) noexcept
    {
        if (textLen < 0) textLen = 0;
        if (textLen > kMaxTextWire) textLen = kMaxTextWire;
        return 64 + 1 + 1 + 1 + kMidLen + 2 + textLen;
    }

    // Parse 0xD7 match list. `out` receives the named player's match id + slot
    // of the newest match containing him. Returns true if found.
    // Body: "n=..\nm|<mid>|<age>\np|<mid>|<slot>|<steamid>|<name>.."
    inline bool ParseMatchList(const char* rep, const char* wantName,
                               char midOut[kMidLen + 1], int& slotOut,
                               int* matchCount = nullptr, int* playerCount = nullptr) noexcept
    {
        midOut[0] = 0; slotOut = -1;
        if (matchCount) *matchCount = 0;
        if (playerCount) *playerCount = 0;
        if (!rep || !wantName) return false;
        // work on a mutable copy
        std::string buf(rep);
        char* data = buf.empty() ? nullptr : &buf[0];
        int nm = 0, np = 0, slot = -1; char mid[kMidLen + 1] = {0};
        for (char* l = data; l && *l; ) {
            char* e = std::strchr(l, '\n');
            if (e) *e = 0;
            if (l[0] == 'm' && l[1] == '|') nm++;
            else if (l[0] == 'p' && l[1] == '|' && slot < 0) {
                np++;
                char* f[5] = {0}; int k = 0;
                for (char* p = l; k < 5 && p; k++) { f[k] = p; p = std::strchr(p, '|'); if (p) *p++ = 0; }
                if (k == 5 && std::strlen(f[1]) == kMidLen && NameEq(f[4], wantName)) {
                    std::memcpy(mid, f[1], kMidLen); slot = std::atoi(f[2]);
                }
            }
            l = e ? e + 1 : nullptr;
        }
        if (matchCount) *matchCount = nm;
        if (playerCount) *playerCount = np;
        if (slot < 0) return false;
        std::memcpy(midOut, mid, kMidLen); midOut[kMidLen] = 0; slotOut = slot;
        return true;
    }

    // Parse 0xD5 report result. `okOut`=1 on ok=1. `codeOrErrOut` = code= / err=.
    inline bool ParseReportReply(const char* rep, int& okOut, char* codeOrErrOut, size_t cap) noexcept
    {
        okOut = 0;
        if (codeOrErrOut && cap) codeOrErrOut[0] = 0;
        if (!rep) return false;
        if (std::strstr(rep, "ok=1")) {
            okOut = 1;
            if (codeOrErrOut && cap) {
                const char* c = std::strstr(rep, "code=");
                std::snprintf(codeOrErrOut, cap, "%s", c ? c + 5 : "");
            }
            return true;
        }
        if (codeOrErrOut && cap) {
            const char* e = std::strstr(rep, "err=");
            std::snprintf(codeOrErrOut, cap, "%s", e ? e + 4 : rep);
        }
        return true;
    }

    // ext rp_why_text: server reason -> player line.
    inline const char* WhyText(const char* w) noexcept
    {
        if (!w) return "THE SERVER DID NOT ANSWER. TRY AGAIN.";
        if (!std::strcmp(w, "too many reports today")) return "YOU HAVE SENT TOO MANY REPORTS TODAY.";
        if (!std::strcmp(w, "already reported")) return "YOU ALREADY REPORTED THIS PLAYER TODAY.";
        if (!std::strcmp(w, "not listed") || !std::strcmp(w, "no such player")
            || !std::strcmp(w, "not in that match") || !std::strcmp(w, "match too old"))
            return "THIS PLAYER CAN NOT BE REPORTED FROM HERE. USE REPORT A PLAYER IN THE LAUNCHER.";
        return "THE SERVER DID NOT ANSWER. TRY AGAIN.";
    }

} // namespace net::report::core
