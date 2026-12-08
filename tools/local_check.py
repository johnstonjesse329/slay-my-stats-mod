"""
tools/local_check.py -- developer pre-flight for this PC, before trusting what the game shows.

    python tools/local_check.py --worktree "E:\\GitHub repos\\smst-mod-wt-gamma"
    python tools/local_check.py --worktree <dir> [--mods <game>\\mods\\SlayMyStats] [--userdir <dir>] [--no-network]

Prints, never secrets (names and hosts only, no Steam IDs or profile contents):
  * keys in the user's config.json that override defaults (a left-over test "statsUrl" kept the in-game
    snapshot a week stale once)
  * the cached snapshot's build date and age
  * the live snapshot's build date, from the default stats address (one GET; "unreachable" if it fails)
  * the installed mod dll's md5 and the manifest version, against the newest build output in --worktree
  * the advice revision: cached file in use, and the one built into the worktree's data/advice.json

Exit code 1 when anything is off: an override is present, the cached snapshot is more than a day older than the
live one, or the installed dll differs from the worktree's build. Standard library only.

The mods folder: --mods, else the SMST_MODS environment variable, else <Steam library>\\steamapps\\common\\
Slay the Spire 2\\mods\\SlayMyStats for the Steam libraries listed by the registry/libraryfolders.vdf (the same
place the csproj's Sts2PathDiscovery.props looks). The default stats address is the one in
SlayMyStats.config.example.json and workshop/stage.ps1.
"""
import argparse
import datetime
import gzip
import hashlib
import json
import os
import re
import sys
import urllib.request
from pathlib import Path

DEFAULT_STATS_URL = "https://slay-my-stats.com/mod/v1/pack.json.gz"
MOD_ID = "SlayMyStats"
# Config keys that change where data goes or what the mod does, beyond a player's own display choices.
OVERRIDE_KEYS = {"statsUrl", "endpoints", "sites", "feedbackSite", "debug", "enabled", "carry_progress"}
URL_KEYS = {"statsUrl", "feedbackSite"}


def steam_libraries():
    roots = []
    try:
        import winreg
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam") as key:
            roots.append(Path(winreg.QueryValueEx(key, "SteamPath")[0]))
    except Exception:
        pass
    roots.append(Path(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")) / "Steam")
    libs = []
    for root in roots:
        libs.append(root)
        vdf = root / "steamapps" / "libraryfolders.vdf"
        try:
            libs += [Path(p.replace("\\\\", "\\")) for p in re.findall(r'"path"\s+"([^"]+)"', vdf.read_text("utf-8", "replace"))]
        except OSError:
            pass
    return libs


def find_mods(arg):
    if arg:
        return Path(arg)
    if os.environ.get("SMST_MODS"):
        return Path(os.environ["SMST_MODS"])
    for lib in steam_libraries():
        candidate = lib / "steamapps" / "common" / "Slay the Spire 2" / "mods" / MOD_ID
        if candidate.is_dir():
            return candidate
    return None


def host_of(url):
    m = re.match(r"^[a-z]+://([^/:?#]+)", str(url))
    return m.group(1) if m else "(not an address)"


def read_json(path):
    text = path.read_text("utf-8-sig")
    # the mod reads comments and trailing commas leniently
    text = re.sub(r"^\s*//.*$", "", text, flags=re.M)
    text = re.sub(r",(\s*[}\]])", r"\1", text)
    return json.loads(text)


def pack_built(raw):
    data = gzip.decompress(raw) if raw[:2] == bytes([0x1f, 0x8b]) else raw.decode("utf-8-sig"))["rev"]
            print(f"advice cached: {a.name} rev {rev}")
            best = rev if best is None else max(best, rev)
        if best is None:
            print("advice cached: none")
        print(f"advice built into the worktree: rev {built}")
        print(f"advice in use: {'cached rev ' + str(best) if best is not None and best >= built else 'built-in rev ' + str(built)}")
        if best is not None and best >= built:
            problems.append(f"cached advice rev {best} is used instead of the worktree's rev {built}")
    except Exception as e:
        problems.append(f"advice revision unreadable ({type(e).__name__})")

    if problems:
        print("\nOFF:")
        for p in problems:
            print(f"  - {p}")
        return 1
    print("\nall as expected")
    return 0


if __name__ == "__main__":
    sys.exit(main())
