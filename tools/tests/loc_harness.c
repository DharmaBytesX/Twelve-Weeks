// test harness of tools/ext/loc.c (the localisation layer): reads lines from stdin, prints the translation of each. Built and run by
// tools/tests/test_loc.py. Modes (argument 1):
//   pl (default) / en       Polish table / English
//   draw                    Polish, the raw-draw variant (translated, diacritics folded)
//   lang=<code>             any language of LOC_LANGS (its table, if any, + the game's own texts of LOC_ND: the stubbed engine text lookup
//                           below answers "  nd é<id low 16 bits> " for every id, so the test sees trimming and upper-casing)
//   drawlang=<code>         the raw-draw variant of lang=<code>
//   plural                  each input line "rule value [frac]" -> the plural form index
//   fold                    each input line -> loc_fold_ex text + " | ok" / " | keep"
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <stdlib.h>
static uint64_t g_frame = 1000;
static char *g_winmm;
#define VMA(x) 0
static void xlog(const char *f, ...) { (void)f; }
static FILE *exe_side_open(const char *n, const char *m) { (void)n; (void)m; return NULL; }
static char g_nd_buf[64][32];
static int g_nd_i;
static uint64_t dc_call(uint64_t sid, int argc, uint64_t *argv) {
    (void)sid; (void)argc;
    if (sid != 0xa2af69348e8d26adULL || !argv) return 0;
    char *b = g_nd_buf[g_nd_i++ & 63];
    snprintf(b, 32, "  nd \xc3\xa9%04x ", (unsigned)(*(uint64_t *)argv & 0xffff));
    return (uint64_t)(uintptr_t)b;
}
#include "../ext/loc.c"
int main(int argc, char **argv) {
    const char *mode = argc > 1 ? argv[1] : "pl";
    int draw = !strcmp(mode, "draw") || !strncmp(mode, "drawlang=", 9);
    char line[2048];
    if (!strcmp(mode, "plural") || !strcmp(mode, "fold")) {
        while (fgets(line, sizeof line, stdin)) {
            size_t n = strlen(line);
            while (n && (line[n - 1] == '\n' || line[n - 1] == '\r')) line[--n] = 0;
            if (mode[0] == 'p') { int r = 0, v = 0, f = 0; sscanf(line, "%d %d %d", &r, &v, &f); printf("%d\n", loc_plural(r, v, f)); }
            else { int ok; const char *t = loc_fold_ex(line, &ok); printf("%s | %s\n", t, ok ? "ok" : "keep"); }
        }
        return 0;
    }
    g_loc_cur = -1;
    if (strcmp(mode, "en")) for (int i = 0; i < LOC_NLANG; i++) if (!strcmp(LOC_LANGS[i].code, "pl")) g_loc_cur = i;
    const char *code = !strncmp(mode, "lang=", 5) ? mode + 5 : !strncmp(mode, "drawlang=", 9) ? mode + 9 : NULL;
    if (code) {
        g_loc_cur = -1;
        for (int i = 0; i < LOC_NLANG; i++) if (!strcmp(LOC_LANGS[i].code, code)) g_loc_cur = i;
        if (g_loc_cur < 0) { fprintf(stderr, "no language %s\n", code); return 2; }
    }
    if (g_loc_cur >= 0) loc_build(g_loc_cur);
    while (fgets(line, sizeof line, stdin)) {
        size_t n = strlen(line);
        while (n && (line[n - 1] == '\n' || line[n - 1] == '\r')) line[--n] = 0;
        // "\\n" in the input = a newline
        char buf[2048]; size_t o = 0;
        for (size_t i = 0; line[i] && o < sizeof buf - 1; i++) {
            if (line[i] == '\\' && line[i + 1] == 'n') { buf[o++] = '\n'; i++; } else buf[o++] = line[i];
        }
        buf[o] = 0;
        const char *t = draw ? loc_tr_draw(buf) : loc_tr(buf);
        for (const char *p = t; *p; p++) { if (*p == '\n') fputs("\\n", stdout); else fputc(*p, stdout); }
        fputc('\n', stdout);
    }
    return 0;
}
