"""Check the game's log for the bot's state: was it READY, or was it down and nobody noticed?

    python tools/check_game_log.py [--version vX.Y.Z-test.N] [--newer-than ISO_TIME] [--logs DIR ...]

Reads, per folder, the newest log of a session of the expected version (default: the version in the repo's
SlayMyStats.json) from
  %APPDATA%\\SlayTheSpire2\\logs
  %APPDATA%\\SlayTheSpire2\\couch-coop\\headless-slots\\*\\SlayTheSpire2\\logs
(godot.log is the running session, godotYYYY-....log the earlier ones). A log is a session of version V when it says
"Local version (V)" or "SlayMyStats BOT CONFIG ... v=V" (or a BOT READY line with v=V).

--newer-than T (ISO 8601; no zone means UTC): only logs of a game session that STARTED after T count. A session's start
is the "Timestamp: MM/DD/YYYY HH:MM:SS" line (local time) the game writes in its debug-information block, in godot.log
and in the rotated copies alike. File times can't tell: godot.log is one file reused for months, and a rotated
godotYYYY-MM-DDTHH.MM.SS.log is named for the moment of rotation (the NEXT session's start), not its own. A log without
that line doesn't count.

Prints per log: version, BOT READY characters, BOT DOWN lines, BOT FALLBACK lines, and any [ERROR] line that mentions
SlayMyStats. The tags are written by SlayMyStatsCode/BotNet/BotHealth.cs. The older builds' "Botnet log is off" line
(logged at INFO, the failure that went unseen for six builds) counts as DOWN.

Exit 0: ok. Exit 1: a DOWN or an [ERROR] was found. Exit 2: unverified (no session of the expected version, or no run
has started the bot yet so there is no READY, BOT OFF or BOT SKIP to read). 1 wins over 2.
"""
import argparse
import datetime
import json
import os
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

LOCAL_VERSION = re.compile(r"Local version \((v[^)]+)\)")
CONFIG_VERSION = re.compile(r"SlayMyStats BOT CONFIG \S+ \S+ \(\w+\) v=(\S+)")
READY = re.compile(r"SlayMyStats BOT READY (\S+) v=(\S+) manifest=(\S+) seats=(\d+)")
DOWN = re.compile(r"SlayMyStats BOT DOWN |Botnet log is off")
FALLBACK = re.compile(r"SlayMyStats BOT FALLBACK ")
OFF_OR_SKIP = re.compile(r"SlayMyStats BOT (OFF|SKIP) ")
# The game tries to read every .json in the mod's folder as a mod manifest and complains about ours; not the bot.
SESSION_TIME = re.compile(r"^Timestamp: (\d\d)/(\d\d)/(\d{4}) (\d\d):(\d\d):(\d\d)\s*$")
GAME_NOISE = re.compile(r"trying to deserialize mod manifest json")


def expected_version() -> str:
    return json.loads((ROOT / "SlayMyStats.json").read_text(encoding="utf-8"))["version"]


def log_dirs(extra: list[str]) -> list[Path]:
    if extra:
        return [Path(p) for p in extra]
    base = Path(os.environ.get("APPDATA", "")) / "SlayTheSpire2"
    dirs = [base / "logs"]
    dirs += sorted(base.glob("couch-coop/headless-slots/*/SlayTheSpire2/logs"))
    return [d for d in dirs if d.is_dir()]


def versions_of(lines: list[str]) -> set[str]:
    found: set[str] = set()
    for line in lines:
        for rx in (LOCAL_VERSION, CONFIG_VERSION):
            m = rx.search(line)
            if m:
                found.add(m.group(1))
        m = READY.search(line)
        if m:
            found.add(m.group(2))
    return found


def session_start(lines: list[str]):
    """The session's start as a naive local datetime, from the game's Timestamp line; None when there is none."""
    for line in lines[:400]:
        m = SESSION_TIME.match(line)
        if m:
            mo, d, y, h, mi, s = map(int, m.groups())
            return datetime.datetime(y, mo, d, h, mi, s)
    return None


def local_naive(iso: str) -> datetime.datetime:
    t = datetime.datetime.fromisoformat(iso)
    if t.tzinfo is None:
        t = t.replace(tzinfo=datetime.timezone.utc)
    return t.astimezone().replace(tzinfo=None)


def read_lines(path: Path) -> list[str]:
    return path.read_text(encoding="utf-8", errors="replace").splitlines()


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--version", help="the build to look for (default: SlayMyStats.json's version)")
    ap.add_argument("--newer-than", help="only logs of a session that started after this ISO time (no zone = UTC)")
    ap.add_argument("--logs", nargs="*", default=[], help="log folders to read instead of the game's")
    args = ap.parse_args()
    version = args.version or expected_version()
    cutoff = local_naive(args.newer_than) if args.newer_than else None
    print(f"check_game_log: looking for sessions of {version}" + (f" that started after {args.newer_than}" if cutoff else ""))

    down = errors = 0
    matched = ready_total = quiet_ok = 0
    for d in log_dirs(args.logs):
        logs = sorted(d.glob("godot*.log"), key=lambda p: p.stat().st_mtime, reverse=True)
        chosen = None
        for p in logs:
            lines = read_lines(p)
            if cutoff:
                started = session_start(lines)
                if started is None or started <= cutoff:
                    continue
            if version in versions_of(lines):
                chosen = (p, lines)
                break
        if chosen is None:
            print(f"-- {d}: no session of {version}{' after the cutoff' if cutoff else ''} among {len(logs)} log(s)")
            continue
        path, lines = chosen
        matched += 1
        readies = [m for m in (READY.search(l) for l in lines) if m]
        downs = [l for l in lines if DOWN.search(l)]
        falls = [l for l in lines if FALLBACK.search(l)]
        errs = [l for l in lines if l.startswith("[ERROR]") and "SlayMyStats" in l and not GAME_NOISE.search(l) and not DOWN.search(l)]
        ignored = sum(1 for l in lines if l.startswith("[ERROR]") and "SlayMyStats" in l and GAME_NOISE.search(l))
        offs = [l for l in lines if OFF_OR_SKIP.search(l)]
        print(f"-- {path}")
        print(f"   version: {version}")
        print(f"   BOT READY: {', '.join(f'{m.group(1)} (seats={m.group(4)}, manifest={m.group(3)})' for m in readies) or 'none'}")
        print(f"   BOT DOWN: {len(downs)}")
        for l in downs:
            print(f"     {l[:300]}")
        print(f"   BOT FALLBACK: {len(falls)}")
        for l in falls:
            print(f"     {l[:300]}")
        print(f"   [ERROR] mentioning SlayMyStats: {len(errs)}" + (f" (+{ignored} game manifest-parse lines ignored)" if ignored else ""))
        for l in errs:
            print(f"     {l[:300]}")
        if offs:
            print(f"   BOT OFF/SKIP: {len(offs)} ({offs[0][:120]})")
        down += len(downs)
        errors += len(errs)
        ready_total += len(readies)
        quiet_ok += len(offs)

    if down or errors:
        print(f"check_game_log: FAIL ({down} BOT DOWN, {errors} [ERROR] lines)")
        return 1
    if not matched:
        print(f"check_game_log: unverified - no session of {version} found")
        return 2
    if ready_total == 0 and quiet_ok == 0:
        print(f"check_game_log: unverified - {version} ran but no run started the bot (no BOT READY, OFF or SKIP line)")
        return 2
    print("check_game_log: ok")
    return 0


if __name__ == "__main__":
    sys.exit(main())
