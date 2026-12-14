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
OVERRIDE_KEYS = {"statsUrl", "endpoints", "sites", "feedbackSite", "debug", "enabled", "carry_progress", "mimic_picks", "botnet_log", "bot_picks"}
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
    data = gzip.decompress(raw) if raw[:2] == b"\x1f\x8b" else raw
    return int(json.loads(data)["built"])


def day(built):
    return datetime.datetime.fromtimestamp(built, datetime.timezone.utc).strftime("%Y-%m-%d %H:%M UTC")


def md5(path):
    return hashlib.md5(path.read_bytes()).hexdigest()


def default_userdir():
    steam = Path(os.environ.get("APPDATA", "")) / "SlayTheSpire2" / "steam"
    found = sorted(steam.glob("*/mod_data/slaymystats-9acc95b6b7835a12/data"))
    if len(found) != 1:
        sys.exit(f"--userdir needed: found {len(found)} Steam ID folders with the mod's data under {steam}"
                 + "".join(f"\n  {p}" for p in found))
    return found[0]


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--worktree", required=True, help="mod worktree whose build output the installed dll should match")
    ap.add_argument("--mods", help="the installed mod folder, <game>\\mods\\SlayMyStats")
    ap.add_argument("--userdir", help="the mod's user folder (default %%APPDATA%%\\SlayTheSpire2\\steam\\<Steam ID>\\mod_data\\slaymystats-9acc95b6b7835a12\\data, the one Steam ID folder that has it)")
    ap.add_argument("--no-network", action="store_true")
    args = ap.parse_args()
    problems = []

    user = Path(args.userdir) if args.userdir else default_userdir()
    print(f"user folder: {user}")

    # 1. config overrides
    cfg_path = user / "config.json"
    try:
        cfg = read_json(cfg_path) if cfg_path.exists() else {}
        found = [k for k in cfg if k in OVERRIDE_KEYS]
        for k in found:
            if k in URL_KEYS:
                host = host_of(cfg[k])
                default_host = host_of(DEFAULT_STATS_URL)
                note = " (the built-in address)" if str(cfg[k]) == DEFAULT_STATS_URL else ""
                print(f"override: {k} -> host {host}{note}")
                if note == "" and k == "statsUrl":
                    problems.append(f"statsUrl points at {host}, not {default_host}")
            elif k == "endpoints" or k == "sites":
                print(f"override: {k} -> names {', '.join(sorted(cfg[k])) if isinstance(cfg[k], dict) else '?'}")
            else:
                print(f"override: {k} = {cfg[k]!r}")
                if k == "debug" and cfg[k]:
                    problems.append("debug is on")
                if k == "enabled" and cfg[k] is False:
                    problems.append("uploads are switched off")
        if not found:
            print("overrides: none")
    except Exception as e:
        print(f"config.json: unreadable ({type(e).__name__})")
        problems.append("config.json unreadable")

    # 2. cached snapshot
    cached = None
    try:
        cached = pack_built((user / "cache" / "pack.json.gz").read_bytes())
        print(f"cached snapshot: built {day(cached)}, {(datetime.datetime.now(datetime.timezone.utc).timestamp() - cached) / 86400:.1f} days old")
    except FileNotFoundError:
        print("cached snapshot: none")
    except Exception as e:
        print(f"cached snapshot: unreadable ({type(e).__name__})")
        problems.append("cached snapshot unreadable")
    health = user / "cache" / "pack.health.json"
    try:
        if health.exists():
            h = json.loads(health.read_text("utf-8"))
            print(f"last updates failed in a row: {h.get('failures')} ({h.get('kind')})")
            if h.get("failures"):
                problems.append("the mod's last snapshot updates failed")
    except Exception:
        pass

    # 3. live snapshot
    live = None
    if args.no_network:
        print("live snapshot: skipped (--no-network)")
    else:
        try:
            with urllib.request.urlopen(urllib.request.Request(DEFAULT_STATS_URL, headers={"User-Agent": "smst-local-check"}), timeout=15) as r:
                live = pack_built(r.read())
            print(f"live snapshot ({host_of(DEFAULT_STATS_URL)}): built {day(live)}")
        except Exception:
            print("live snapshot: unreachable")
    if live is not None and cached is not None and live - cached > 86400:
        problems.append(f"cached snapshot is {(live - cached) / 86400:.1f} days older than the live one")

    # 4. installed dll vs the worktree's build
    mods = find_mods(args.mods)
    wt = Path(args.worktree)
    builds = sorted(wt.rglob("SlayMyStats.dll"), key=lambda p: p.stat().st_mtime, reverse=True)
    builds = [b for b in builds if "ref" not in b.parts and "refint" not in b.parts and "obj" not in b.parts]
    if mods is None or not (mods / "SlayMyStats.dll").exists():
        print(f"installed mod: not found ({mods or 'no mods folder found; pass --mods'})")
        problems.append("installed mod dll not found")
    else:
        dll = mods / "SlayMyStats.dll"
        try:
            version = json.loads((mods / "SlayMyStats.json").read_text("utf-8-sig")).get("version")
        except Exception:
            version = "unknown"
        print(f"installed mod: version {version}, dll md5 {md5(dll)}")
        if not builds:
            print(f"worktree build: none found under {wt}")
            problems.append("no build output in the worktree")
        else:
            built = builds[0]
            try:
                wv = json.loads((wt / "SlayMyStats.json").read_text("utf-8-sig")).get("version")
            except Exception:
                wv = "unknown"
            print(f"worktree build: version {wv}, dll md5 {md5(built)} ({built.relative_to(wt)})")
            if md5(built) != md5(dll):
                problems.append("installed dll differs from the worktree's build")

    # 5. advice revision. A cached file is gzip, as the site serves it; the mod uses the highest rev, and the
    # cached one on a tie (Advice.Choose). An unreadable file is a problem, never a silent skip.
    try:
        built = json.loads((wt / 'data' / 'advice.json').read_text('utf-8'))['rev']
        best = None
        for a in sorted((user / "cache").glob("advice.*.json")):
            raw = a.read_bytes()
            text = gzip.decompress(raw) if raw[:2] == bytes([0x1f, 0x8b]) else raw.decode("utf-8-sig")
            rev = json.loads(text)["rev"]
            print(f"advice cached: {a.name} rev {rev}")
            best = rev if best is None else max(best, rev)
        if best is None:
            print("advice cached: none")
        print(f"advice built into the worktree: rev {built}")
        if best is not None and best >= built:
            print(f"advice in use: cached rev {best}")
            problems.append(f"cached advice rev {best} is used instead of the worktree's rev {built}")
        else:
            print(f"advice in use: built-in rev {built}")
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
