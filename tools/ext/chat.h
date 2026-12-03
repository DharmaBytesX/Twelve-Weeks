// chat.h - the pure core of the in-game chat (chat.c): text cleaning, the peer packet, the party chat reply reader. No engine calls (tests compile it alone).
#ifndef CHAT_H
#define CHAT_H
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
#include "friends13.h"                       // fj_* (the small JSON reader)

#define CH_MAXC 200                          // characters of one line (= social.py MSG_LEN)
#define CH_BUF 420                           // bytes of one line (UTF-8; = the daemon's 0xD8 argument cap)
#define CH_PKT_VER 1
enum { CH_MATCH, CH_TEAM, CH_PARTY, CH_NCH };

// one UTF-8 character at s (n bytes left) -> code point; *len = its bytes (a broken sequence = 1 byte, U+FFFD)
static uint32_t ch_u8(const unsigned char *s, size_t n, int *len) {
    uint32_t c = s[0];
    int l = c < 0x80 ? 1 : c >= 0xF0 ? 4 : c >= 0xE0 ? 3 : c >= 0xC0 ? 2 : 0;
    if (!l || (size_t)l > n) { *len = 1; return 0xFFFD; }
    if (l == 1) { *len = 1; return c; }
    c &= 0x3F >> (l - 1);
    for (int i = 1; i < l; i++) { if ((s[i] & 0xC0) != 0x80) { *len = 1; return 0xFFFD; } c = (c << 6) | (s[i] & 0x3F); }
    *len = l;
    return c;
}
static int ch_put8(char *o, size_t cap, size_t *k, uint32_t cp) {
    char b[4]; int l;
    if (cp < 0x80) { b[0] = (char)cp; l = 1; }
    else if (cp < 0x800) { b[0] = (char)(0xC0 | cp >> 6); b[1] = (char)(0x80 | (cp & 63)); l = 2; }
    else { b[0] = (char)(0xE0 | cp >> 12); b[1] = (char)(0x80 | (cp >> 6 & 63)); b[2] = (char)(0x80 | (cp & 63)); l = 3; }
    if (*k + (size_t)l >= cap) return 0;
    memcpy(o + *k, b, (size_t)l); *k += (size_t)l;
    return 1;
}
// a character the chat draws: the nametag font's letters (Latin, below U+0250; Polish etc. stay), no control characters, never '<' '>' (the text widgets read
// markup; a stray '<' in a drawn name crashed the game, nametaglt-1122) and never '|' (the notice wire's separator)
static int ch_ok(uint32_t cp) { return cp >= 0x20 && cp < 0x250 && cp != 0x7F && !(cp >= 0x80 && cp < 0xA0) && cp != '<' && cp != '>' && cp != '|'; }
// Cyrillic / Greek letters that look like a Latin one -> that letter (slurs.py _LOOK, upper case too); 0 = none
static uint32_t ch_look(uint32_t cp) {
    static const uint16_t T[][2] = {
        {0x430, 'a'}, {0x435, 'e'}, {0x43E, 'o'}, {0x456, 'i'}, {0x441, 'c'}, {0x440, 'p'}, {0x445, 'x'}, {0x443, 'y'}, {0x43A, 'k'}, {0x43D, 'h'}, {0x433, 'r'},
        {0x438, 'u'}, {0x432, 'b'}, {0x442, 't'}, {0x43C, 'm'}, {0x3B1, 'a'}, {0x3B5, 'e'}, {0x3BF, 'o'}, {0x3B9, 'i'}, {0x3BA, 'k'}, {0x3BD, 'v'}, {0x3C1, 'p'},
        {0x3C4, 't'}, {0x3C5, 'u'}, {0x410, 'A'}, {0x415, 'E'}, {0x41E, 'O'}, {0x406, 'I'}, {0x421, 'C'}, {0x420, 'P'}, {0x425, 'X'}, {0x423, 'Y'}, {0x41A, 'K'},
        {0x41D, 'H'}, {0x412, 'B'}, {0x422, 'T'}, {0x41C, 'M'}, {0x391, 'A'}, {0x395, 'E'}, {0x39F, 'O'}, {0x399, 'I'}, {0x39A, 'K'}, {0x39D, 'N'}, {0x3A1, 'P'},
        {0x3A4, 'T'}, {0x3A5, 'Y'}, {0x392, 'B'}, {0x397, 'H'}, {0x3A7, 'X'}, {0x39C, 'M'}, {0x396, 'Z'}};
    for (size_t i = 0; i < sizeof T / sizeof T[0]; i++) if (T[i][0] == cp) return T[i][1];
    return 0;
}
static int ch_lat(int c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'); }
static int ch_has_lat(const unsigned char *p, size_t n) {   // the rest of a word (up to a space) has a Latin letter
    for (size_t i = 0; i < n && p[i] && p[i] != ' ' && p[i] != '\t' && p[i] != '\n' && p[i] != '\r'; i++) if (ch_lat(p[i])) return 1;
    return 0;
}
// in (n bytes, not necessarily NUL ended) -> out: drawable characters only, runs of spaces made one, trimmed, at most maxc characters. Returns the characters kept.
// A Cyrillic / Greek look-alike inside a word that also has Latin letters becomes its Latin twin ("сhink" reads "chink" to the slur filter);
// a word in those scripts alone is still dropped, as before.
static int ch_clean(const char *in, size_t n, char *out, size_t cap, int maxc) {
    size_t k = 0; int nc = 0, sp = 0, wlat = 0;
    const unsigned char *s = (const unsigned char *)in;
    if (cap) out[0] = 0;
    while (n && *s) {
        int l; uint32_t cp = ch_u8(s, n, &l);
        s += l; n -= (size_t)l;
        if (cp == '\t' || cp == '\n' || cp == '\r') cp = ' ';
        if (cp == 0x2018 || cp == 0x2019) cp = '\''; else if (cp == 0x201C || cp == 0x201D) cp = '"'; else if (cp == 0x2013 || cp == 0x2014) cp = '-';
        if (cp == ' ') wlat = 0;
        else if (cp < 0x80 && ch_lat((int)cp)) wlat = 1;
        else if (cp >= 0x370) { uint32_t m = ch_look(cp); if (m && (wlat || ch_has_lat(s, n))) { cp = m; wlat = 1; } }
        if (!ch_ok(cp)) continue;
        if (cp == ' ') { sp = nc > 0; continue; }
        if (nc >= maxc) break;
        if (sp) { if (nc + 1 >= maxc || !ch_put8(out, cap, &k, ' ')) break; nc++; sp = 0; }
        if (!ch_put8(out, cap, &k, cp)) break;
        nc++;
    }
    if (cap) out[k] = 0;
    return nc;
}
// The slur filter (the same rules as the server's slurs.py, so a line the server strikes is also starred on screen).
// chat.c applies it to every line it shows (ours, received, party) and friends13.c to the friend messages, so lines from older clients are filtered too.
// How a line is read (slurs.py's own steps):
//   1. Every character is read as a letter or as nothing: upper case lowered, Latin accents dropped (the NFKD base letter, CH_LAT), look-alike digits /
//      symbols read as letters (0 o, 1 i, 3 e, 4 a, 5 s, 7 t, 8 b, 9 g, @ a, $ s, ! i, | i, + t; a '!' at a word's edge is
//      punctuation). A word is the run between spaces; inside it every non-letter is dropped ("n.i.g.g.e.r" is one word). Cyrillic / Greek look-alikes in
//      a word with Latin letters are already Latin here (ch_clean).
//   2. A run of single-letter words is joined, and glued to the word before / after; every pair of neighbouring words is
//      also tried joined ("nig ger"), against the long anywhere-patterns at the start only.
//   3. Each word is matched as typed (whole words) and with repeated letters made one ("niiigggaaa" -> "niga", "faggot" -> "fagot").
//   A word on the allow list (Niger, snigger, niggle, ...) never matches; short patterns only match whole words, so "spice", "skiing" and "raccoon" stay.
// The words that matched are drawn with one '*' per letter (punctuation stays: "kike!" -> "****!").
// The lists below = slurs.py's _ANY / _EDGE / _WORD / _ALLOW, plus the on-screen extras the client had before (CH_SL_START, dyke, the Polish words).
// Keep the two in step: tools/ext/tests/chat_test.c holds slurs.py's own test lines.
static const char CH_LAT[] =                                   // U+00C0..U+024F -> the base letter ('.' = not a letter): unicodedata NFKD
    "aaaaaa.ceeeeiiii.nooooo..uuuuy..aaaaaa.ceeeeiiii.nooooo..uuuuy.y"
    "aaaaaaccccccccdd..eeeeeeeeeegggggggghh..iiiiiiiii.iijjkk.lllllll"
    "l..nnnnnn...oooooo..rrrrrrsssssssstttt..uuuuuuuuuuuuwwyyyzzzzzzs"
    "................................oo.............uu..............."
    "....dddlllnnnaaiioouuuuuuuuuu.aaaa....ggkkoooo..jdddgg..nnaa...."
    "aaaaeeeeiiiioooorrrruuuusstt..hh......aaeeooooooooyy............"
    "................";
static const char *const CH_SL_ANY[] = {"niger", "nigah", "fagot", "wetback", "raghead", "towelhead", "sandniger", "porchmonkey", "junglebuny", "jigabo",
    "zipperhead", "spearchucker", "chinkie", "beaner", "czarnuch"};
static const char *const CH_SL_EDGE[] = {"niga", "nigaz", "nigas"};
static const char *const CH_SL_WORD[] = {"nig", "nigs", "chink", "chinks", "chinky", "spic", "spics", "kike", "kikes", "kyke", "gook", "gooks", "coon", "coons",
    "paki", "pakis", "fag", "fags", "faggy", "tranny", "trannies", "trannys", "darkie", "darky", "darkies", "golliwog", "wog", "wogs", "nignog", "dothead",
    "camelfucker", "dyke", "dykes", "ciota", "cioty", "ciote", "ciotami"};
static const char *const CH_SL_START[] = {"retard", "trany", "tranie"};
static const char *const CH_SL_ALLOW[] = {"niger", "nigeria", "nigerian", "nigerians", "nigerien", "snigger", "sniggers", "sniggered", "sniggering", "sniggerer",
    "niggle", "niggles", "niggled", "niggling", "niggly", "fagot", "fagots", "beanery", "negroni", "negronis"};
#define CH_SL_N(a) (sizeof a / sizeof a[0])
static char ch_letter(uint32_t cp) {                           // the letter a character is read as, 0 = none
    if (cp >= 'A' && cp <= 'Z') return (char)(cp + 32);
    if (cp >= 'a' && cp <= 'z') return (char)cp;
    switch (cp) { case '0': return 'o'; case '1': return 'i'; case '3': return 'e'; case '4': return 'a'; case '5': return 's'; case '7': return 't';
                  case '8': return 'b'; case '9': return 'g'; case '@': return 'a'; case '$': return 's'; case '!': return 'i'; case '|': return 'i';
                  case '+': return 't'; default: break; }
    if (cp >= 0xC0 && cp < 0x250 && CH_LAT[cp - 0xC0] != '.') return CH_LAT[cp - 0xC0];
    return 0;
}
static int ch_sl_in(const char *w, const char *const *l, size_t n) { for (size_t i = 0; i < n; i++) if (!strcmp(w, l[i])) return 1; return 0; }
static int ch_sl_starts(const char *w, const char *p) { return !strncmp(w, p, strlen(p)); }
static int ch_sl_ends(const char *w, const char *p) { size_t a = strlen(w), b = strlen(p); return a >= b && !strcmp(w + a - b, p); }
static int ch_sl_hit(const char *w, int joined) {              // slurs.py _hit: 1 = the word (letters only) matches
    char c[CH_BUF + 1], cx[CH_BUF + 1]; size_t k = 0;
    if (strlen(w) > CH_BUF || ch_sl_in(w, CH_SL_ALLOW, CH_SL_N(CH_SL_ALLOW))) return 0;
    for (size_t i = 0; w[i]; i++) if (!k || c[k - 1] != w[i]) c[k++] = w[i];
    c[k] = 0;
    if (joined) {                                              // (joined words: the long patterns at the start only: "go ok" is not "gook")
        for (size_t i = 0; i < CH_SL_N(CH_SL_ANY); i++) if (ch_sl_starts(c, CH_SL_ANY[i])) return 1;
        return 0;
    }
    if (ch_sl_in(w, CH_SL_WORD, CH_SL_N(CH_SL_WORD)) || ch_sl_in(c, CH_SL_WORD, CH_SL_N(CH_SL_WORD))) return 1;
    for (size_t i = 0; i < CH_SL_N(CH_SL_ANY); i++) if (strstr(c, CH_SL_ANY[i])) return 1;
    for (size_t i = 0; i < CH_SL_N(CH_SL_START); i++) if (ch_sl_starts(c, CH_SL_START[i])) return 1;
    size_t a = 0, b = k;                                       // "xXniggaXx"
    while (a < b && c[a] == 'x') a++;
    while (b > a && c[b - 1] == 'x') b--;
    memcpy(cx, c + a, b - a); cx[b - a] = 0;
    for (size_t i = 0; i < CH_SL_N(CH_SL_EDGE); i++) {
        const char *p = CH_SL_EDGE[i];
        if (ch_sl_starts(c, p) || ch_sl_ends(c, p) || ch_sl_starts(cx, p) || ch_sl_ends(cx, p)) return 1;
    }
    return 0;
}
#define CH_SL_MAXW 128
// in place; returns the words starred. Not thread safe (static buffers): chat.c / friends13.c call it from the game thread only.
static int ch_censor(char *s) {
    size_t n = strlen(s);
    if (!n || n > CH_BUF) return 0;
    static struct { size_t s, e; int w, len; } tk[CH_SL_MAXW];  // the words with at least one letter: bytes s..e of s, letters at pool + w
    static char pool[CH_BUF * 2 + CH_SL_MAXW];
    static uint8_t mark[CH_SL_MAXW];
    static char tmp[CH_BUF * 2 + 4];
    int nt = 0; size_t pk = 0;
    for (size_t i = 0; i < n && nt < CH_SL_MAXW;) {
        if (s[i] == ' ') { i++; continue; }
        size_t j = i, a = i, b; int w = (int)pk;
        while (j < n && s[j] != ' ') j++;
        b = j;
        while (a < b && s[a] == '!') a++;                       // a '!' at the edge of a word is punctuation, inside it is an 'i'
        while (b > a && s[b - 1] == '!') b--;
        for (size_t q = a; q < b;) {
            int l; uint32_t cp = ch_u8((const unsigned char *)s + q, b - q, &l);
            char x = ch_letter(cp);
            if (x) pool[pk++] = x;
            q += (size_t)l;
        }
        if ((int)pk > w) { pool[pk++] = 0; tk[nt].s = a; tk[nt].e = b; tk[nt].w = w; tk[nt].len = (int)pk - w - 1; nt++; }
        i = j;
    }
    if (!nt) return 0;
    memset(mark, 0, (size_t)nt);
    for (int i = 0; i < nt; i++) if (ch_sl_hit(pool + tk[i].w, 0)) mark[i] = 1;
    for (int i = 0, at = 0, run = 0; i <= nt; i++) {          // runs of single letters: "n i g g e r" (3+), glued to the word before / after (2+)
        if (i < nt && tk[i].len == 1) { if (!run) at = i; run++; continue; }
        if (run >= 2) {
            size_t k = 0;
            for (int q = at; q < at + run; q++) tmp[k++] = pool[tk[q].w];
            tmp[k] = 0;
            if (run >= 3 && ch_sl_hit(tmp, 0)) for (int q = at; q < at + run; q++) mark[q] = 1;
            k = 0;
            if (at > 0) { size_t l = (size_t)tk[at - 1].len; memcpy(tmp, pool + tk[at - 1].w, l); k = l; }
            for (int q = at; q < at + run; q++) tmp[k++] = pool[tk[q].w];
            if (i < nt) { size_t l = (size_t)tk[i].len; memcpy(tmp + k, pool + tk[i].w, l); k += l; }
            tmp[k] = 0;
            if (ch_sl_hit(tmp, 1)) { for (int q = at > 0 ? at - 1 : at; q < at + run; q++) mark[q] = 1; if (i < nt) mark[i] = 1; }
        }
        run = 0;
    }
    for (int i = 0; i + 1 < nt; i++) {                         // neighbouring words joined: "porch monkey", "nig ger"
        const char *a = pool + tk[i].w, *b = pool + tk[i + 1].w;
        if (ch_sl_in(a, CH_SL_ALLOW, CH_SL_N(CH_SL_ALLOW)) || ch_sl_in(b, CH_SL_ALLOW, CH_SL_N(CH_SL_ALLOW))) continue;
        snprintf(tmp, sizeof tmp, "%s%s", a, b);
        if (ch_sl_hit(tmp, 1)) mark[i] = mark[i + 1] = 1;
    }
    int hits = 0;
    for (int i = 0; i < nt; i++) hits += mark[i];
    if (!hits) return 0;
    char o[CH_BUF + 4]; size_t k = 0; int t = 0;
    for (size_t i = 0; i < n;) {
        while (t < nt && tk[t].e <= i) t++;
        int in = t < nt && mark[t] && i >= tk[t].s;
        int l; uint32_t cp = ch_u8((const unsigned char *)s + i, n - i, &l);
        if (in && ch_letter(cp)) o[k++] = '*';
        else { memcpy(o + k, s + i, (size_t)l); k += (size_t)l; }
        i += (size_t)l;
    }
    o[k] = 0;
    memcpy(s, o, k + 1);
    return hits;
}
// the peer packet (MSG_CHAT): [u8 ver][u8 chan 0 match / 1 team][u16 seq][u16 bytes][text]; returns the packet length (0 = nothing to send)
static int ch_pkt_build(uint8_t *o, size_t cap, int chan, uint16_t seq, const char *text) {
    size_t tl = strlen(text);
    if (tl > CH_BUF - 1) { tl = CH_BUF - 1; while (tl > 0 && ((unsigned char)text[tl] & 0xC0) == 0x80) tl--; }
    if (!tl || cap < 6 + tl || (chan != CH_MATCH && chan != CH_TEAM)) return 0;
    o[0] = CH_PKT_VER; o[1] = (uint8_t)chan; o[2] = (uint8_t)seq; o[3] = (uint8_t)(seq >> 8); o[4] = (uint8_t)tl; o[5] = (uint8_t)(tl >> 8);
    memcpy(o + 6, text, tl);
    return (int)(6 + tl);
}
// a received packet -> chan / seq / the cleaned text; 0 = malformed
static int ch_pkt_parse(const uint8_t *b, size_t len, int *chan, uint16_t *seq, char *out, size_t cap) {
    size_t tl = b && len >= 6 ? (size_t)(b[4] | b[5] << 8) : 0;
    if (!b || len < 7 || b[0] != CH_PKT_VER || b[1] > CH_TEAM || !tl || tl > CH_BUF || tl + 6 > len) return 0;
    *chan = b[1]; *seq = (uint16_t)(b[2] | b[3] << 8);
    return ch_clean((const char *)b + 6, tl, out, cap, CH_MAXC) > 0;
}
// the party chat part of an op 0xD9 reply (social.py S_PCHAT / S_PSAY): {"pchat":{"lines":[{"id","name","t","me","age"}],"last":N}}
#define CH_PL_MAX 20
typedef struct { int id, me, age; char name[40], t[CH_BUF]; } ch_pl_t;
typedef struct { int ok, has, last, n, lk, ha, alast, an; ch_pl_t al[CH_PL_MAX]; int mute, hm, vban, hv, nvb, hcm, ncm; char err[16], why[256], vwhy[96], vbn[12][24], cmn[12][24]; ch_pl_t l[CH_PL_MAX]; } ch_pchat_t;   // lk: the LOBBY channel's key (S_LSAY / S_LCHAT replies);
                                                                     // mute (hm = the reply had it): 0 / -1 = for good / seconds left; why = the S_MUTE reason
                                                                     // vban / vwhy (hv = had it): our own voice ban, same encoding; vbn = voice-banned names in our match
                                                                     // cmn / ncm (hcm = had it): the chat-muted names in our match (S_MUTE "cmuted")
// the admin lines of the match (social.py S_ACHAT): {"achat":{"lines":[{"id","name","t","age"}],"last":N}} -> al / an / alast, apart from the party
// block (the two id counters are separate); ha = the reply had an "achat" key at all (an older server has none)
static int ch_pchat_parse(ch_pchat_t *d, const char *text, size_t len) {
    fj_t j = {text, text + len, 0};
    char k[16];
    memset(d, 0, sizeof *d);
    if (!fj_eat(&j, '{')) return 0;
    while (fj_key(&j, k, sizeof k)) {
        if (!strcmp(k, "ok")) d->ok = fj_int(&j);
        else if (!strcmp(k, "lk")) d->lk = fj_int(&j);
        else if (!strcmp(k, "mute")) { d->mute = fj_int(&j); d->hm = 1; }
        else if (!strcmp(k, "why")) { char w[400]; fj_str(&j, w, sizeof w); ch_clean(w, strlen(w), d->why, sizeof d->why, 120); }   // (the admin site's mute reason, 120 chars)
        else if (!strcmp(k, "vban")) { d->vban = fj_int(&j); d->hv = 1; }
        else if (!strcmp(k, "vwhy")) { char w[200]; fj_str(&j, w, sizeof w); ch_clean(w, strlen(w), d->vwhy, sizeof d->vwhy, 80); }
        else if (!strcmp(k, "vbanned")) {
            if (!fj_eat(&j, '[')) { j.bad = 1; break; }
            while (fj_more(&j)) {
                char nm[64]; fj_str(&j, nm, sizeof nm);
                if (j.bad) break;
                if (d->nvb < 12) ch_clean(nm, strlen(nm), d->vbn[d->nvb++], sizeof d->vbn[0], 23);
            }
        }
        else if (!strcmp(k, "cmuted")) {
            if (!fj_eat(&j, '[')) { j.bad = 1; break; }
            d->hcm = 1;
            while (fj_more(&j)) {
                char nm[64]; fj_str(&j, nm, sizeof nm);
                if (j.bad) break;
                if (d->ncm < 12) ch_clean(nm, strlen(nm), d->cmn[d->ncm++], sizeof d->cmn[0], 23);
            }
        }
        else if (!strcmp(k, "err")) fj_str(&j, d->err, sizeof d->err);
        else if (!strcmp(k, "pchat") || !strcmp(k, "achat")) {
            int ac = k[0] == 'a';              // same shape; the admin block fills al / an / alast
            char k2[16];
            if (!fj_eat(&j, '{')) { j.bad = 1; break; }
            if (ac) d->ha = 1; else d->has = 1;
            while (fj_key(&j, k2, sizeof k2)) {
                if (!strcmp(k2, "last")) { if (ac) d->alast = fj_int(&j); else d->last = fj_int(&j); }
                else if (!strcmp(k2, "lines")) {
                    if (!fj_eat(&j, '[')) { j.bad = 1; break; }
                    while (fj_more(&j)) {
                        ch_pl_t t; char k3[16], raw[CH_BUF];
                        memset(&t, 0, sizeof t); raw[0] = 0;
                        if (!fj_eat(&j, '{')) { j.bad = 1; break; }
                        while (fj_key(&j, k3, sizeof k3)) {
                            if (!strcmp(k3, "id")) t.id = fj_int(&j);
                            else if (!strcmp(k3, "me")) t.me = fj_int(&j);
                            else if (!strcmp(k3, "age")) t.age = fj_int(&j);
                            else if (!strcmp(k3, "name")) { char nm[64]; fj_str(&j, nm, sizeof nm); ch_clean(nm, strlen(nm), t.name, sizeof t.name, 24); }
                            else if (!strcmp(k3, "t")) fj_str(&j, raw, sizeof raw);
                            else fj_skip(&j);
                            if (j.bad) break;
                        }
                        ch_clean(raw, strlen(raw), t.t, sizeof t.t, CH_MAXC);
                        if (t.t[0] && ac && d->an < CH_PL_MAX) d->al[d->an++] = t;
                        else if (t.t[0] && !ac && d->n < CH_PL_MAX) d->l[d->n++] = t;
                        if (j.bad) break;
                    }
                } else fj_skip(&j);
                if (j.bad) break;
            }
        } else fj_skip(&j);
        if (j.bad) return 0;
    }
    return !j.bad;
}
#endif
