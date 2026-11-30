// chat.h slur filter: gcc -I tools/ext tools/ext/tests/chat_test.c -o chat_test && ./chat_test
#include <stdio.h>
#include "chat.h"

static int fails;
static void t(const char *in, const char *want) {
    char b[CH_BUF];
    snprintf(b, sizeof b, "%s", in);
    ch_censor(b);
    int ok = !strcmp(b, want);
    printf("%s '%s' -> '%s'%s%s\n", ok ? "ok  " : "FAIL", in, b, ok ? "" : "  want ", ok ? "" : want);
    fails += !ok;
}
int main(void) {
    t("gg wp", "gg wp");
    t("you nigger", "you ******");
    t("NIGGAS lol", "****** lol");
    t("n1gg4 pls", "***** pls");
    t("niiigaaa", "********");
    t("stop being a faggot.", "stop being a ******.");
    t("fag", "***");
    t("f@ggot", "******");
    t("retarded team", "******** team");
    t("dykes", "*****");
    t("trannies", "********");
    t("chinks", "******");
    t("kike!", "****!");
    t("spic spice", "**** spice");
    t("czarnuchy", "*********");
    t("coon raccoon", "**** raccoon");
    t("snigger", "snigger");                          // a real word
    t("Niger Nigeria", "Niger Nigeria");
    t("pakistan", "pakistan");
    t("they have a bow, careful", "they have a bow, careful");
    t("DRUŻYNA ciota", "DRUŻYNA *****");
    t("", "");
    // slurs.py's own test lines (tests/test_slur_1124.py BAD / OK, built from pieces the same way), read through ch_clean first as chat.c does:
    // every BAD line gets a '*', every OK line stays as it was
    {
        char N[8] = "ni"; strcat(N, "gg");
        char bad[32][64]; int nb = 0;
        #define B(...) snprintf(bad[nb++], 64, __VA_ARGS__)
        B("%ser", N); B("you n1gg3r"); B("N I G G E R"); B("niiiigggaaa"); B("n.i.g.g.a"); B("sand%sers", N); B("f4gg0t lol"); B("dirty sp%s", "ic");
        B("ki%s", "ke"); B("porch mon%s", "key"); B("nig ger"); B("ch1nk"); B("wet%s", "backs"); B("%sa", N); B("xX%saXx", N); B("tr4nny");
        B("\xd1\x81" "hink"); B("n\xd1\x96" "gger"); B("NIGGERS!!!"); B("fa g g o t"); B("n i g ger"); B("fa%s", "g"); B("you are a ch%s", "ink");
        B("ki%s!", "ke"); B("\xd0\xa1" "HINK"); B("chin\xd0\xba");
        #undef B
        static const char *const ok[] = {"minigame time", "spice", "skiing", "raccoon", "Niger and Nigeria", "stop sniggering", "go ok", "pa ki", "bigger gun",
            "night gerald", "negro modelo", "coonhound", "snigger", "nice one", "spick and span", "gg ez", "the fagot bundle", "Japan", "cocoon", "mini gerbil",
            "sign igor", "running eric", "big ga", "i got it", "hang on in there", "a b c d", "GG WP", "g g", "w a i t", "o k a y", "nice shot m8", "1v1 me",
            "big gerry", "niggling doubt", "!!!", "kikeriki", "WOW!!!", "\xd0\xbf\xd1\x80\xd0\xb8\xd0\xb2\xd0\xb5\xd1\x82" " Alice", "DRU\xc5\xbb" "YNA wygra\xc5\x82" "a!"};
        char b[CH_BUF];
        for (int i = 0; i < nb; i++) {
            ch_clean(bad[i], strlen(bad[i]), b, sizeof b, CH_MAXC); ch_censor(b);
            int okk = strchr(b, '*') != NULL;
            printf("%s bad line %d starred -> '%s'\n", okk ? "ok  " : "FAIL", i, b); fails += !okk;
        }
        for (size_t i = 0; i < sizeof ok / sizeof ok[0]; i++) {
            char c[CH_BUF]; ch_clean(ok[i], strlen(ok[i]), c, sizeof c, CH_MAXC); snprintf(b, sizeof b, "%s", c); ch_censor(b);
            int okk = !strcmp(b, c);
            printf("%s '%s' -> '%s'\n", okk ? "ok  " : "FAIL", ok[i], b); fails += !okk;
        }
    }
    {   // ch_clean: a Cyrillic look-alike in a Latin word becomes Latin; a Cyrillic-only word is still dropped
        const char *in = "\xd0\x90" "lice \xd0\xbf\xd1\x80\xd0\xb8 ok";
        char c[64]; ch_clean(in, strlen(in), c, sizeof c, 40);
        int okk = !strcmp(c, "Alice ok");
        printf("%s ch_clean look-alikes -> '%s'\n", okk ? "ok  " : "FAIL", c); fails += !okk;
    }
    printf(fails ? "FAILED: %d\n" : "all ok\n", fails);
    return fails != 0;
}
