"""The languages of the game and how the mod treats each one (single source of truth for tools/loc, the ext tables and the data build).

The list is the engine's own language registry: the init of the exe's language object (tlou-ii.exe RVA 0x14dc330, object at
0x36b56c0, 27 entries of 0x68 bytes, see vx_lang_tab in tools/ext/t2r-ext.c) names, per language, the text table
(text2/<engine>.common in core.psarc) and the speech archive (speech1/<speech>.psarc). A language whose speech archive is
"english" has no voice of its own: the game plays English voice with that language's subtitles. CDENGLISH (a 27th entry) reuses
the UK English tables and is left out.

Columns:
  engine   text table code of the game (text2/<engine>.common)
  code     the mod's language code = folder tools/loc/<code>/ (BCP 47; also the T2R_LANG / t2r-lang.txt override value)
  name     English name (for the translator prompt and the review files)
  speech   the voice archive the engine plays for it ("english" = not voiced)
  plural   plural rule of {N|...} forms in a translation (PLURAL_FORMS below; the ext's loc_plural implements the same ids)
  script   writing system (width check font, raw-draw folding)
  fallback other mod languages whose translations fill keys this one lacks, before English
"""

# plural rule id -> the forms a translation lists in {N|...}, in this order (CLDR cardinal categories)
PLURAL_FORMS = {
    0: ("one", "other"),            # n == 1 / everything else
    1: ("one", "other"),            # n == 0 or 1 / everything else (French, Brazilian Portuguese)
    2: ("one", "few", "many"),      # Polish: 1 / 2-4 except 12-14 / everything else
    3: ("one", "few", "many"),      # Russian, Croatian: n%10 == 1 except 11 / n%10 in 2-4 except 12-14 / everything else
    4: ("one", "few", "other"),     # Czech: 1 / 2-4 / everything else
    5: ("other",),                  # no plural forms (Japanese, Korean, Chinese, Thai)
}

LANGS = [
    # engine  code       name                      speech         plural script      fallback
    ("eng", "en",      "English",                "english",     0, "latin",    ()),
    ("uke", "en-GB",   "English (UK)",           "english",     0, "latin",    ()),
    ("fre", "fr",      "French",                 "french",      1, "latin",    ()),
    ("ita", "it",      "Italian",                "italian",     0, "latin",    ()),
    ("ger", "de",      "German",                 "german",      0, "latin",    ()),
    ("spa", "es",      "Spanish (Spain)",        "spanish",     0, "latin",    ("es-419",)),
    ("dan", "da",      "Danish",                 "english",     0, "latin",    ()),
    ("por", "pt",      "Portuguese (Portugal)",  "portuguese",  0, "latin",    ("pt-BR",)),
    ("dut", "nl",      "Dutch",                  "english",     0, "latin",    ()),
    ("jpn", "ja",      "Japanese",               "japanese",    5, "ja",       ()),
    ("kor", "ko",      "Korean",                 "english",     5, "ko",       ()),
    ("fin", "fi",      "Finnish",                "english",     0, "latin",    ()),
    ("nor", "no",      "Norwegian",              "english",     0, "latin",    ()),
    ("swe", "sv",      "Swedish",                "english",     0, "latin",    ()),
    ("chi", "zh-Hant", "Chinese (Traditional)",  "english",     5, "zh-Hant",  ()),
    ("chs", "zh-Hans", "Chinese (Simplified)",   "english",     5, "zh-Hans",  ()),
    ("th",  "th",      "Thai",                   "english",     5, "thai",     ()),
    ("rus", "ru",      "Russian",                "russian",     3, "cyrillic", ()),
    ("pol", "pl",      "Polish",                 "polish",      2, "latin",    ()),
    ("sas", "es-419",  "Spanish (Latin America)", "sam-spanish", 0, "latin",    ("es",)),
    ("bra", "pt-BR",   "Portuguese (Brazil)",    "brazilian",   1, "latin",    ("pt",)),
    ("gre", "el",      "Greek",                  "greek",       0, "greek",    ()),
    ("cze", "cs",      "Czech",                  "english",     4, "latin",    ()),
    ("tur", "tr",      "Turkish",                "turkish",     0, "latin",    ()),
    ("hrv", "hr",      "Croatian",               "english",     3, "latin",    ()),
    ("hun", "hu",      "Hungarian",              "english",     0, "latin",    ()),
]

# The language byte on the wire (ext / launcher -> daemon, ops 0xB4 / 0xB6 / 0xBA ...): index in this tuple. Append only: a byte, once
# used, keeps its language (0 en and 1 pl are what every older client sends, 2 es is the launcher's community Spanish). UK English
# sends 0. Kept in step with tools/daemon.py LANG_WIRE, tools/daemon-rs/src/d/sess.rs LANG_WIRE and release/launcher/src/i18n/
# languages.js WIRE by tools/tests/test_lang_wire.py.
WIRE = ("en", "pl", "es", "fr", "it", "de", "da", "pt", "nl", "ja", "ko", "fi", "no", "sv", "zh-Hant", "zh-Hans", "th", "ru",
        "es-419", "pt-BR", "el", "cs", "tr", "hr", "hu")

SOURCE = "en"                                   # the catalog key language (English text = key)
ENGLISH = ("eng", "uke")                        # engine languages that show the English source text
SCRIPTS = ("latin", "cyrillic", "greek", "ja", "ko", "zh-Hans", "zh-Hant", "thai")


class Lang:
    __slots__ = ("engine", "code", "name", "speech", "plural", "script", "fallback")

    def __init__(self, row):
        self.engine, self.code, self.name, self.speech, self.plural, self.script, self.fallback = row

    @property
    def voiced(self):
        return self.speech != "english" or self.engine == "eng"

    @property
    def cid(self):
        """C identifier part: pt-BR -> pt_br (header tools/ext/loc_<cid>.h, table LOC_<CID>)"""
        return self.code.lower().replace("-", "_")

    @property
    def wire(self):
        """the language byte sent to the daemon (WIRE)"""
        return WIRE.index(self.code) if self.code in WIRE else 0

    @property
    def forms(self):
        return PLURAL_FORMS[self.plural]

    def __repr__(self):
        return "Lang(%s/%s)" % (self.code, self.engine)


ALL = [Lang(r) for r in LANGS]
BY_CODE = {l.code: l for l in ALL}
BY_ENGINE = {l.engine: l for l in ALL}
TARGETS = [l for l in ALL if l.engine not in ENGLISH]   # every language our English text is translated into (24)


def get(x):
    """a language by mod code ("pl", "pt-BR", case-insensitive) or engine code ("pol")"""
    if x in BY_CODE:
        return BY_CODE[x]
    if x in BY_ENGINE:
        return BY_ENGINE[x]
    for l in ALL:
        if l.code.lower() == str(x).lower():
            return l
    raise KeyError("unknown language %r (tools/loc/langs.py)" % (x,))


def engine_to_code():
    """engine code -> mod code, the target languages only"""
    return {l.engine: l.code for l in TARGETS}

assert sorted(WIRE) == sorted(l.code for l in ALL if l.code != "en-GB"), "langs.WIRE must list every language once (en-GB sends en)"
