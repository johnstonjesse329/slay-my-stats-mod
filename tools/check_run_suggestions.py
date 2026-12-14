"""Reconcile a finished run's decisions with where each suggestion came from.

    python tools/check_run_suggestions.py --latest [--suggest-log FILE]
    python tools/check_run_suggestions.py PATH/TO/x.run [--suggest-log FILE]

Independent of the mod's own counters: reads the game's history file for the decision points it records (see KINDS),
and the mod's suggest_log.jsonl lines for the run's seed (written by SlayMyStatsCode/BotNet/BotHealth.cs), and prints per
screen kind: decisions in the run file, suggest lines, source=bot, source=rules (by reason), source=none.

The run file does not say which seat is the local player, so a co-op run counts every seat's decisions while the suggest
lines cover only the local one; read those with that in mind.

Exit 0: ok. Exit 1: a covered kind has rules lines whose reason is not an opt-out or a legitimate skip, or no bot line
while it had decisions (not every line an opt-out). Exit 2: unverified (the run has decisions but no suggest line at all,
or there is no run file / no suggest log to read).
"""
import argparse
import json
import os
import sys
from collections import Counter, defaultdict
from pathlib import Path

# Reasons that are the player's or the game's choice, not the bot being down.
FINE_REASONS = {"opt_out", "skipped_coop", "skipped_modifiers", "skipped_gamemode"}

# Screen kinds of the suggest log that the run file records reliably, and how.
KINDS = ["ancient", "card_reward", "shop", "rest", "event", "treasure", "map"]
# Kinds the mod suggests on that a run file does not record as one decision each; their suggest lines are only counted.
UNRECONCILED = ["card_select", "reward", "bundle"]


def appdata() -> Path:
    return Path(os.environ.get("APPDATA", "")) / "SlayTheSpire2"


def latest_run() -> Path | None:
    runs = list(appdata().glob("steam/*/modded/profile*/saves/history/*.run"))
    return max(runs, key=lambda p: p.stat().st_mtime) if runs else None


def decisions(run: dict) -> Counter:
    """One count per screen kind: what the history file shows the player decided."""
    n: Counter = Counter()
    for act in run.get("map_point_history", []):
        for i, point in enumerate(act):
            kind = point.get("map_point_type")
            if i > 0:
                n["map"] += 1          # a node the player walked to, not an act's first
            for ps in point.get("player_stats", []):
                if kind == "ancient" and ps.get("ancient_choice"):
                    n["ancient"] += 1
                if kind in ("monster", "elite", "boss", "unknown") and ps.get("card_choices"):
                    n["card_reward"] += 1
                if kind == "shop":
                    n["shop"] += 1
                if kind == "rest_site" and ps.get("rest_site_choices"):
                    n["rest"] += 1
                if kind == "unknown" and ps.get("event_choices"):
                    n["event"] += 1
                if kind == "treasure" and ps.get("relic_choices"):
                    n["treasure"] += 1
    return n


def suggest_log_for(run_path: Path | None, given: str | None) -> Path | None:
    if given:
        return Path(given)
    roots = []
    if run_path is not None:
        parts = run_path.parts
        if "steam" in parts:
            steam_id_dir = Path(*parts[: parts.index("steam") + 2])
            roots.append(steam_id_dir)
    roots += [d for d in sorted((appdata() / "steam").glob("*")) if d not in roots]
    for root in roots:
        for p in sorted(root.glob("mod_data/*/data/suggest_log.jsonl")):
            return p
    return None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("run", nargs="?", help="a .run history file")
    ap.add_argument("--latest", action="store_true", help="the newest modded-profile .run file")
    ap.add_argument("--suggest-log", help="suggest_log.jsonl (default: the mod's storage next to the run's profile)")
    args = ap.parse_args()

    run_path = latest_run() if args.latest or not args.run else Path(args.run)
    if run_path is None or not run_path.is_file():
        print("check_run_suggestions: unverified - no .run file found")
        return 2
    run = json.loads(run_path.read_text(encoding="utf-8"))
    seed = run.get("seed", "")
    chars = ",".join(p.get("character", "?").replace("CHARACTER.", "") for p in run.get("players", []))
    print(f"run {run_path.name}: seed {seed}, {chars}, ascension {run.get('ascension')}, mode {run.get('game_mode')}, "
          f"{'win' if run.get('win') else 'loss'}")
    want = decisions(run)

    log_path = suggest_log_for(run_path, args.suggest_log)
    lines: list[dict] = []
    if log_path and log_path.is_file():
        for raw in log_path.read_text(encoding="utf-8", errors="replace").splitlines():
            try:
                row = json.loads(raw)
            except ValueError:
                continue
            if row.get("type") == "suggest" and row.get("run_seed") == seed:
                lines.append(row)
        print(f"suggest log: {log_path} ({len(lines)} line(s) for this seed)")
    else:
        print(f"suggest log: none found{f' at {log_path}' if log_path else ''}")

    by_kind: dict[str, list[dict]] = defaultdict(list)
    for row in lines:
        by_kind[row.get("screen", "?")].append(row)

    total_decisions = sum(want.values())
    if not total_decisions:
        print("check_run_suggestions: unverified - the run file records no decisions (an abandoned or empty run); "
              "name a finished run instead of --latest")
        return 2
    if total_decisions and not lines:
        print(f"check_run_suggestions: unverified - the run has {total_decisions} decisions and no suggest_log lines for its seed")
        return 2

    bad: list[str] = []
    print(f"{'screen':<12}{'decisions':>10}{'lines':>7}{'bot':>6}{'rules':>7}{'none':>6}  rules reasons")
    for kind in KINDS + UNRECONCILED + sorted(set(by_kind) - set(KINDS) - set(UNRECONCILED)):
        rows = by_kind.get(kind, [])
        d = want.get(kind, 0) if kind in KINDS else None
        bot = sum(1 for r in rows if r.get("source") == "bot")
        rules = [r for r in rows if r.get("source") == "rules"]
        none = sum(1 for r in rows if r.get("source") == "none")
        reasons = Counter(r.get("reason") or "-" for r in rules)
        hidden = sum(1 for r in rows if r.get("shown") is False)  # picked and logged, but no box shown (the reward screen's non-trade-offs)
        print(f"{kind:<12}{'n/a' if d is None else d:>10}{len(rows):>7}{bot:>6}{len(rules):>7}{none:>6}  "
              f"{', '.join(f'{k}={v}' for k, v in sorted(reasons.items())) or '-'}"
              f"{f'  (no box shown on {hidden})' if hidden else ''}")
        if kind not in KINDS:
            continue
        wrong = {k: v for k, v in reasons.items() if k not in FINE_REASONS}
        if wrong:
            bad.append(f"{kind}: rules shown with {wrong}")
        every_fine = rows and all(r.get("reason") in FINE_REASONS for r in rows if r.get("source") != "bot")
        if d and bot == 0 and not every_fine:
            bad.append(f"{kind}: {d} decisions, no source=bot line")
    if bad:
        print("check_run_suggestions: FAIL")
        for b in bad:
            print(f"  {b}")
        return 1
    print("check_run_suggestions: ok")
    return 0


if __name__ == "__main__":
    sys.exit(main())
