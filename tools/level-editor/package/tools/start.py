"""Starts the level editor: finds the game folder, sets up the paths the editor's tools need, runs the editor."""
import ctypes
import json
import os
import re
import subprocess
import sys

KIT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
EDITOR = os.path.join(KIT, "editor")
SETTINGS = os.path.join(EDITOR, "editor-settings.json")
NAMES = ("The Last of Us Part II Remastered", "The Last of Us Part II", "The Last of Us Part 2 Remastered")


def is_game(d):
    return bool(d) and os.path.isfile(os.path.join(d, "build", "pc", "main", "world-rogue.psarc"))


def steam_libraries():
    import winreg
    out = []
    for root, key, val in ((winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
                           (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath")):
        try:
            with winreg.OpenKey(root, key) as k:
                base = winreg.QueryValueEx(k, val)[0]
        except OSError:
            continue
        out.append(base)
        try:
            t = open(os.path.join(base, "steamapps", "libraryfolders.vdf"), encoding="utf-8", errors="replace").read()
            out += [p.replace("\\\\", "\\") for p in re.findall(r'"path"\s+"([^"]+)"', t)]
        except OSError:
            pass
    return out


def find_game():
    for lib in steam_libraries():
        common = os.path.join(lib, "steamapps", "common")
        if os.path.isdir(common):
            for d in sorted(os.listdir(common)):
                if "last of us" in d.lower() and is_game(os.path.join(common, d)):
                    return os.path.join(common, d)
    drives = [c + ":\\" for c in "CDEFGHIJ" if os.path.isdir(c + ":\\")]
    for dr in drives:
        for base in ("Games", "Epic Games", r"Program Files\Epic Games", ""):
            for n in NAMES:
                p = os.path.join(dr, base, n)
                if is_game(p):
                    return p
    return ""


def ask_game():
    ps = ("Add-Type -AssemblyName System.Windows.Forms;$d=New-Object System.Windows.Forms.FolderBrowserDialog;"
          "$d.Description='Choose the folder where The Last of Us Part II Remastered is installed (it holds tlou-ii.exe)';"
          "if($d.ShowDialog() -eq 'OK'){[Console]::OutputEncoding=[Text.Encoding]::UTF8;[Console]::Write($d.SelectedPath)}")
    p = subprocess.run(["powershell", "-NoProfile", "-STA", "-Command", ps], capture_output=True)
    return p.stdout.decode("utf-8", "replace").strip()


def say(text):
    ctypes.windll.user32.MessageBoxW(None, text, "Twelve Weeks Level Editor", 0x40)


def main():
    if len(KIT) > 120:
        say("This folder's path is very long:\n" + KIT + "\n\nMove it somewhere shorter, for example C:\\LevelEditor, and start it again.")
        return 1
    st = {}
    if os.path.exists(SETTINGS):
        st = json.load(open(SETTINGS, encoding="utf-8-sig"))
    game = st.get("GameDirectory", "")
    if not is_game(game):
        game = find_game() or ask_game()
        if game and not is_game(game):
            say("This folder does not hold the game's files:\n" + game + "\n\nChoose the folder that has tlou-ii.exe in it.")
            game = ask_game()
        if not is_game(game):
            say("The game folder was not found, so the editor was not started.\nRun 'Start Editor.bat' again and choose the game folder.")
            return 1
        st["GameDirectory"] = game
    st["SourceRepo"], st["ToolsRepo"] = "", KIT
    json.dump(st, open(SETTINGS, "w", encoding="utf-8"), indent=2)
    env = dict(os.environ)
    for k in list(env):
        if k.upper().startswith(("T2R_", "PYTHON")) and k.upper() not in ("T2R_EDITOR_QUIET", "T2R_EDITOR_OPENMAP", "T2R_EDITOR_SELFTEST", "T2R_PREFABEDIT_OBJ", "T2R_PREFABEDIT_OUT", "T2R_PREFABEDIT_EXTRACT"):
            del env[k]
    env.pop("T2_GAME", None)
    env["T2R_TLOU2_DIR"] = env["T2_GAME"] = game
    env["T2R_GAME_MAIN"] = os.path.join(game, "build", "pc", "main")
    env["T2R_MAIN_ROOT"] = KIT
    env["T2R_MAPS_EDIT"] = os.path.join(KIT, "maps-edit")
    env["T2R_REPO"] = KIT
    env["T2R_GAMEDIR"] = game
    env["T2R_PREFABTOOLS"] = os.path.join(KIT, "tools", "maps")
    env["T2R_GVCACHE"] = os.path.join(KIT, "editor", "gvcache")
    env["T2R_PYTHON"] = os.path.join(KIT, "python", "python.exe")
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PATH"] = os.path.join(KIT, "python") + os.pathsep + env.get("PATH", "")
    env["DOTNET_ROOT"] = env["DOTNET_ROOT_X64"] = os.path.join(KIT, "dotnet")
    env["DOTNET_MULTILEVEL_LOOKUP"] = "0"
    p = subprocess.Popen([os.path.join(EDITOR, "TLOUSceneEditor.exe"), *sys.argv[1:]], cwd=EDITOR, env=env)
    print("Editor started, pid", p.pid)
    return 0


if __name__ == "__main__":
    sys.exit(main())
