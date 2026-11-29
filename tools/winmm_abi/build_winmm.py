"""Build winmm.dll from source with a portable clang-cl toolchain (re/winmm-source-build.md, step 1).

  python tools/winmm_abi/build_winmm.py --slots 8 [--out <dir>] [--configure-only] [--no-abi-rows]

Toolchain (nothing on PATH, no installer): T2R_TOOLS (default ~/t2r-tools) holds
  llvm/clang+llvm-19.1.7-x86_64-pc-windows-msvc/bin   clang-cl, lld-link, llvm-rc, llvm-ml, llvm-mt
  winsysroot/                                          MSVC CRT/STL 14.44.17.14 + Windows SDK 10.0.26100 (xwin 0.10.0
                                                       splat --use-winsysroot-style --preserve-ms-arch-notation)
cmake + ninja come from the repo's msys64 (tools/win/ext/msys64/ucrt64/bin).

Always TO1_EXTERNAL_PACK=ON, TO1_DEPLOY=OFF (never copies into a game install), T2R_PACK_FILE=ON (data in
t2r-maps/main/t2r-data.bin; stamp the DLL with tools/winmm_abi/stamp_pack.py), T2R_LEVEL_HEAP=ON, TO1Release (the shipped v1.08 is a
release build: no TO1_LOG strings), the T2ME keys of tools/t2r_pack.py. --debug-info adds /Z7 + a PDB with
/OPT:REF,ICF kept (code identical to the plain build) for the function compare (compare_winmm.py) and for
tools/winmm_abi/link_abi.py, which then writes the link-time rows of abi_map.txt into section .t2rab (without
--debug-info those rows stay empty and the ext finds none of them).

The build runs at below-normal priority and refuses to start while another session builds (a lock file matching the T2R_BUILD_LOCKS glob).
"""
import argparse
import glob
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
TOOLS = os.environ.get("T2R_TOOLS", os.path.join(os.path.expanduser("~"), "t2r-tools"))
LLVM = os.environ.get("T2R_LLVM_BIN") or os.path.join(TOOLS, "llvm", "clang+llvm-19.1.7-x86_64-pc-windows-msvc", "bin")
SYSROOT = os.environ.get("T2R_WINSYSROOT") or os.path.join(TOOLS, "winsysroot")      # toolchain experiments: other LLVM / CRT
MSYS = next((p for p in (os.path.join(ROOT, "tools", "win", "ext", "msys64", "ucrt64", "bin"),
                         os.path.join(os.environ.get("T2R_MAIN_ROOT", ROOT), "tools", "win", "ext", "msys64", "ucrt64", "bin"))
             if os.path.isfile(os.path.join(p, "cmake.exe"))), None)
PSARC_KEY, PSARC_NONCE = "0xECBDD9B9C0033EFF", "0xED9AE8F47523C0FB"      # tools/t2r_pack.py T2ME keystream
BELOW_NORMAL = 0x00004000


def quiet_slot_busy():
    return glob.glob(os.environ["T2R_BUILD_LOCKS"]) if os.environ.get("T2R_BUILD_LOCKS") else []


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--slots", type=int, default=8)
    ap.add_argument("--out", help="build directory (default <T2R_TOOLS>/build/winmm-n<slots>)")
    ap.add_argument("--configure-only", action="store_true")
    ap.add_argument("--debug-info", action="store_true", default=True,
                    help="PDB + the link-time .t2rab rows (default: on; a DLL without them gives the ext no address for 200+ hooks)")
    ap.add_argument("--no-abi-rows", dest="debug_info", action="store_false",
                    help="no PDB and no .t2rab link rows (the ext then logs HOOK FAIL for every link-time row): never ship this")
    ap.add_argument("-j", type=int, default=4)
    ap.add_argument("--embedded-pack", action="store_true", help="payload inside the DLL (t2r_pack write_dll_stub) instead of t2r-data.bin")
    ap.add_argument("--no-level-heap", action="store_true", help="stock level heap / render buffer sizes")
    ap.add_argument("--mm-port", type=int, default=7001, help="matchmaker helper port (7101 = A/B test instances)")
    ap.add_argument("--state2", action="store_true", help="packed State on the wire, protocol + 10 (peers and matchd must match)")
    ap.add_argument("--netpack", action="store_true", help="with --state2: AnimCmd inside the State packet (keyframes + deltas), protocol + 20")
    a = ap.parse_args()
    for need in (os.path.join(LLVM, "clang-cl.exe"), os.path.join(SYSROOT, "VC", "Tools", "MSVC")):
        if not os.path.exists(need):
            sys.exit(f"missing {need} (see the docstring)")
    if not MSYS:
        sys.exit("cmake/ninja not found (tools/win/ext/msys64/ucrt64/bin)")
    busy = quiet_slot_busy()
    if busy:
        sys.exit(f"quiet slot: {busy[0]} exists (another session is building); not compiling")
    out = a.out or os.path.join(TOOLS, "build", f"winmm-n{a.slots}" + ("-dbg" if a.debug_info else ""))
    sysroot = SYSROOT.replace("\\", "/")
    cflags = f"/winsysroot {sysroot}" + (" /Z7" if a.debug_info else "")
    ldflags = f"/winsysroot:{sysroot}" + (" /DEBUG /OPT:REF /OPT:ICF" if a.debug_info else "")
    env = dict(os.environ, CFLAGS=cflags, CXXFLAGS=cflags, LDFLAGS=ldflags,
               PATH=os.pathsep.join([LLVM, MSYS, os.environ.get("PATH", "")]))
    tool = lambda n: os.path.join(LLVM, n).replace("\\", "/")
    cfg = [os.path.join(MSYS, "cmake.exe"), "-G", "Ninja", "-S", os.path.join(ROOT, "winmm"), "-B", out,
           "-DCMAKE_BUILD_TYPE=TO1Release", "-DCMAKE_TRY_COMPILE_CONFIGURATION=Release",   # the splat has no debug CRT (msvcrtd.lib)
           f"-DCMAKE_C_COMPILER={tool('clang-cl.exe')}", f"-DCMAKE_CXX_COMPILER={tool('clang-cl.exe')}",
           f"-DCMAKE_LINKER={tool('lld-link.exe')}", f"-DCMAKE_RC_COMPILER={tool('llvm-rc.exe')}",
           f"-DCMAKE_MT={tool('llvm-mt.exe')}", f"-DCMAKE_ASM_MASM_COMPILER={tool('llvm-ml.exe')}",
           f"-DCMAKE_AR={tool('llvm-lib.exe')}", f"-DCMAKE_MAKE_PROGRAM={os.path.join(MSYS, 'ninja.exe')}",
           f"-DPython3_EXECUTABLE={sys.executable}",
           "-DTO1_EXTERNAL_PACK=ON", "-DTO1_DEPLOY=OFF", "-DTO1_STRIP_ASI=OFF", f"-DT2R_NET_SLOTS={a.slots}", f"-DT2R_NET_STATE2={'ON' if a.state2 or a.netpack else 'OFF'}", f"-DT2R_NET_PACK={'ON' if a.netpack else 'OFF'}",
           f"-DT2R_PACK_FILE={'OFF' if a.embedded_pack else 'ON'}", f"-DT2R_LEVEL_HEAP={'OFF' if a.no_level_heap else 'ON'}", f"-DT2R_MM_PORT={a.mm_port}",
           f"-DTO1_PSARC_KEY={PSARC_KEY}", f"-DTO1_PSARC_NONCE={PSARC_NONCE}"]
    print(" ".join(cfg), flush=True)
    r = subprocess.run(cfg, env=env, creationflags=BELOW_NORMAL)
    if r.returncode or a.configure_only:
        return r.returncode
    if quiet_slot_busy():
        sys.exit("quiet slot started during configure; not compiling")
    r = subprocess.run([os.path.join(MSYS, "cmake.exe"), "--build", out, "-j", str(a.j)], env=env, creationflags=BELOW_NORMAL)
    dll = os.path.join(out, "bin", "winmm.dll")
    if r.returncode == 0 and os.path.exists(dll):
        print(f"built {dll} ({os.path.getsize(dll)} bytes)")
        pdb = os.path.join(out, "bin", "winmm.pdb")
        if a.debug_info and os.path.exists(pdb):
            r = subprocess.run([sys.executable, os.path.join(HERE, "link_abi.py"), dll, pdb])
        elif not a.debug_info:
            print("WARNING: --no-abi-rows: .t2rab link rows left empty - not a shippable winmm (the ext finds none of those addresses)")
    return r.returncode


if __name__ == "__main__":
    sys.exit(main())
