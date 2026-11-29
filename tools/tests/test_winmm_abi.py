"""winmm source build, address table (re/winmm-source-build.md, part 2): tools/winmm_abi/ + tools/ext/winmm_abi.h.
Offline, no game, no winmm build. Run: python tools/tests/test_winmm_abi.py   (the C part is skipped when gcc is not found)

  * abi_map.txt parses, every row has evidence, and winmm/src/loader/t2r-abi-map.inc is what gen_abi.py makes of it;
  * the map validator rejects duplicates, overlaps, FUNC rows outside .text, rows without evidence;
  * scan_ext.py is deterministic (a stale ext_uses.json is reported, not failed);
  * every mapped address is one the ext uses (or a documented source-only entry), and every table TU includes t2r-abi-tu.inc;
  * winmm_abi.h (gcc harness): table lookup, offsets inside DATA objects, misses -> 0xCC trap page, legacy winmm unchanged.
"""
import json
import os
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
ROOT = os.path.dirname(TOOLS)
sys.path.insert(0, os.path.join(TOOLS, "winmm_abi"))
import gen_abi  # noqa: E402
import scan_ext  # noqa: E402

GCC = next((c for c in ("./tools/win/ext/msys64/ucrt64/bin/gcc.exe",
                        os.path.join(TOOLS, "win", "ext", "msys64", "ucrt64", "bin", "gcc.exe")) if os.path.isfile(c)), None)
# mapped although the ext names no address equal to them: BroadcastRoster (the slots8_peers.py hook site), UpdateMenu (the
# ext_loader.py cave; the ext's own references are code sites inside it, 0x1800641a8 / 0x1800641b9)
SOURCE_ONLY = {0x18005DB30, 0x180063370}
# used through a computed address (t2r-ext.c VOX_TAB: VMA(0x180000000 + rva)): the faction vox line tables
SOURCE_ONLY |= {0x1800A7700, 0x1800A7780, 0x1800A7800, 0x1800A7830, 0x1800A7860, 0x1800A78B0}
SOURCE_ONLY |= {0x18005B170}   # net::session::JoinGameRelay: called by the 202 ext line, not yet by this tree
# call-site slots the ext names as 0x180000000 + an offset (install_faction_hud_names SITES[], pa_redirect_call), which
# scan_ext.py does not add up
SOURCE_ONLY |= {0x180062489, 0x180062F7A, 0x1800630F3, 0x1800640E0, 0x180027353}
HEAD = "@tu 0 winmm/src/loader/t2r-abi.cpp\n"


class MapTests(unittest.TestCase):
    def setUp(self):
        self.tus, self.entries = gen_abi.parse(open(gen_abi.MAP, encoding="utf-8").read())

    def test_include_current(self):
        self.assertEqual(open(gen_abi.OUT, newline="").read(), gen_abi.render(self.tus, self.entries),
                         "t2r-abi-map.inc is stale: run python tools/winmm_abi/gen_abi.py")

    def test_rows(self):
        self.assertGreaterEqual(len(self.entries), 17)
        for e in self.entries:
            self.assertTrue(e["evidence"] and (e["expr"].startswith(("&", "T2R_SLOT(", "T2R_SITE_SLOT(")) if e["tu"] >= 0 else e["expr"].startswith(gen_abi.LINK_FORMS)), e["name"])

    def test_mapped_addresses_are_used(self):
        used = {int(k, 16) for k in json.load(open(gen_abi.USES))["winmm"]}
        for e in self.entries:
            self.assertTrue(e["vma"] in used or e["vma"] in SOURCE_ONLY, f"{e['vma']:#x} {e['name']}: not used by the ext")

    def test_tus_include_the_table(self):
        for tu, path in self.tus.items():
            text = open(os.path.join(ROOT, path), encoding="utf-8").read()
            self.assertIn(f"#define T2R_ABI_TU {tu}", text, path)
            self.assertIn('#include "loader/t2r-abi-tu.inc"', text, path)

    def bad(self, row):
        with self.assertRaises(gen_abi.MapError):
            gen_abi.parse(HEAD + row)

    def test_validator(self):
        ok = "0 | 0x18004BF70 | FUNC | 0 | a | &a | disasm\n"
        gen_abi.parse(HEAD + ok)
        self.bad(ok + ok)                                                            # duplicate
        self.bad("0 | 0x180135388 | DATA | 0x10 | a | &a | x\n0 | 0x180135390 | DATA | 4 | b | &b | y\n")   # overlap
        self.bad("0 | 0x180135388 | FUNC | 0 | a | &a | x\n")                        # FUNC in .data
        self.bad("0 | 0x18004BF70 | DATA | 4 | a | &a | x\n")                        # DATA in .text
        self.bad("0 | 0x18004BF70 | FUNC | 0 | a | &a | \n")                         # no evidence
        self.bad("1 | 0x18004BF70 | FUNC | 0 | a | &a | x\n")                        # undeclared TU
        self.bad("0 | 0x18004BF70 | FUNC | 4 | a | &a | x\n")                        # FUNC with a size
        gen_abi.parse(HEAD + "- | 0x18004BF70 | FUNC | 0 | a | pdb:a | votes\n")       # link-time row
        self.bad("0 | 0x18004BF70 | FUNC | 0 | a | pdb:a | votes\n")                  # link-time row with a TU
        self.bad("- | 0x18004BF70 | FUNC | 0 | a | &a | votes\n")                     # C++ row without a TU
        gen_abi.parse(HEAD + ok + "0 | 0x18004BF70 | SLOT | 0 | a | T2R_SLOT(&a) | hook\n")   # a SLOT row beside its FUNC row
        self.bad("0 | 0x18004BF70 | SLOT | 0 | a | T2R_SLOT(&a) | x\n" * 2)        # duplicate SLOT row
        self.bad("0 | 0x18004BF70 | SLOT | 0 | a | &a | x\n")                       # SLOT expr not T2R_SLOT(...)
        self.bad("- | 0x18004BF70 | SLOT | 0 | a | pdb:a | x\n")                     # SLOT rows are not link-time rows
        self.bad("0 | 0x180135388 | SLOT | 0 | a | T2R_SLOT(&a) | x\n")              # SLOT in .data
        self.bad("0 | 0x18004BF70 | SLOT | 8 | a | T2R_SLOT(&a) | x\n")              # SLOT with a size
        gen_abi.parse(HEAD + ok + "0 | 0x18004BF84 | SLOT | 0 | a | T2R_SITE_SLOT(0x18004BF84, &a) | call\n")   # a call-site slot
        self.bad("0 | 0x18004BF84 | SLOT | 0 | a | T2R_SITE_SLOT(0x18004BF88, &a) | x\n")    # names another site
        gen_abi.parse(HEAD + ok + "0 | 0x18004BF86 | IMM | 1 | a | &a | cmp operand\n")       # an operand in .text
        self.bad("0 | 0x18004BF86 | IMM | 0 | a | &a | x\n")                       # IMM without a size
        self.bad("0 | 0x180135388 | IMM | 1 | a | &a | x\n")                       # IMM in .data
        self.bad("- | 0x18004BF86 | IMM | 1 | a | pdb:a | x\n")                     # IMM rows are not link-time rows


class ScanTests(unittest.TestCase):
    def test_scan_current_and_deterministic(self):
        with tempfile.TemporaryDirectory() as d:
            outs = []
            for i in range(2):
                p = os.path.join(d, f"u{i}.json")
                subprocess.run([sys.executable, os.path.join(TOOLS, "winmm_abi", "scan_ext.py"), "--out", p], check=True, capture_output=True)
                with open(p) as f:
                    outs.append(f.read())
            self.assertEqual(outs[0], outs[1])
            with open(gen_abi.USES) as f:
                committed = f.read()
            if outs[0] != committed:      # informational: a new ext address must not block unrelated work, the coverage report shows it
                print("note: tools/winmm_abi/ext_uses.json is stale (the ext's winmm addresses changed): run python tools/winmm_abi/scan_ext.py")

    def test_strip_comments(self):
        self.assertEqual(scan_ext.strip_comments('a // 0x180001000\nb /* 0x180002000\n */ "0x18//x"'), 'a \nb \n "0x18//x"')


@unittest.skipUnless(GCC, "gcc (msys64 ucrt64) not found")
class ClientTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.exe = os.path.join(cls.tmp.name, "winmm_abi_harness.exe")
        env = dict(os.environ, PATH=os.path.dirname(os.path.abspath(GCC)) + os.pathsep + os.environ.get("PATH", ""))
        r = subprocess.run([GCC, "-std=gnu2x", "-O1", "-Wall", "-Wextra", "-Wno-unused-function", "-o", cls.exe,
                            os.path.join(HERE, "winmm_abi_harness.c")], capture_output=True, text=True, env=env)
        if r.returncode:
            raise AssertionError("harness build failed:\n" + r.stdout + r.stderr)
        cls.env = env

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def run_mode(self, mode):
        r = subprocess.run([self.exe, mode], capture_output=True, text=True, env=self.env)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertNotIn("FAIL", r.stdout)

    def test_table(self):
        self.run_mode("table")

    def test_legacy(self):
        self.run_mode("legacy")


if __name__ == "__main__":
    unittest.main(verbosity=2)
