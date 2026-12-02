"""test_rejoin.py - the kept totals of tools/ext/rejoin.c (rejoin_test.c), compiled with gcc (PATH or T2R_GCC).   python tools/tests/test_rejoin.py"""
import os
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
gcc = os.environ.get("T2R_GCC") or shutil.which("gcc")
if not gcc:
    print("SKIP: no gcc (T2R_GCC)")
    sys.exit(0)
with tempfile.TemporaryDirectory() as d:
    exe = os.path.join(d, "rejoin_test.exe")
    env = dict(os.environ, PATH=os.path.dirname(gcc) + os.pathsep + os.environ.get("PATH", ""))
    subprocess.check_call([gcc, "-std=gnu2x", "-O1", "-Wno-unused", "-o", exe, os.path.join(HERE, "rejoin_test.c")], env=env)
    sys.exit(subprocess.call([exe], env=env))
