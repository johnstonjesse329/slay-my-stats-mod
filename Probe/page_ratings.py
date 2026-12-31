"""The site's side of "SlayMyStatsProbe pagerate": parses each run file the mod rated with the site's run.py, rates it
with the site's js/run-detail.js (tools/check_ending_fight.py's harness, needs node) and compares.

    python page_ratings.py <site repo folder> <fight_demand.json> <mod ratings.json> [run file name to print ...]
"""
import collections
import json
import sys
import tempfile
from pathlib import Path

SUMS = ("turns", "winTurns", "taken", "winTaken")


def main():
    site, demand_file, ratings, *show = sys.argv[1:]
    sys.path[:0] = [site, str(Path(site) / "tools"), str(Path(site) / "tools" / "power_curve")]
    import check_ending_fight as check
    import run as site_run

    demand = json.loads(Path(demand_file).read_text(encoding="utf-8"))
    mod, runs, raws, rejected = [], [], [], collections.Counter()
    for row in json.loads(Path(ratings).read_text(encoding="utf-8")):
        raw = json.loads(Path(row["file"]).read_text(encoding="utf-8"))
        try:
            parsed = site_run.parse_run_data(raw, row["steam"], int(Path(row["file"]).stem))
        except Exception as e:  # the site publishes no page for it
            rejected[type(e).__name__ + " " + getattr(e, "reason", "")] += 1
            continue
        mod.append(row)
        runs.append(parsed)
        raws.append(raw)

    logs = Path(demand_file).with_name("measured_runs.json")
    if logs.exists():  # the page is given the same logs the mod's side was
        check.NODE = check.NODE.replace("measuredRuns: {}", "measuredRuns: " + logs.read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory() as tmp:
        page = check.page_readings(site, demand, runs, tmp)

    def clean(reading):
        def one(x):
            return x and {k: (round(x[k], 6) if isinstance(x[k], float) and k in SUMS else x[k])
                          for k in ("act", "fights", *SUMS, "verdict", "op") if k in x}
        return {"acts": [one(a) for a in reading["acts"]], "run": one(reading["run"])}

    counts, mismatches = collections.Counter(), []
    for row, run, raw, got in zip(mod, runs, raws, page):
        name = Path(row["file"]).stem
        counts["compared"] += 1
        counts["won" if raw.get("win") else "abandoned" if raw.get("was_abandoned") else "lost"] += 1
        counts["multiplayer"] += len(raw.get("players") or []) > 1
        counts["with a fight died in"] += check.died_in(run)
        counts["acts rated by the page"] += len(got["acts"])
        counts["runs rated by the page"] += bool(got["run"])
        counts["with a log, used on both sides"] += row["logged"]
        counts["holding Fur Coat"] += "RELIC.FUR_COAT" in json.dumps(raw)
        ours, theirs = clean(row["rating"]), clean(got)
        if name in show:
            print(f"{name}: page {json.dumps(theirs)}\n{name}: mod  {json.dumps(ours)}")
        if ours == theirs:
            continue
        why = ("mode the mod does not rate" if raw.get("game_mode", "standard") != "standard"
               else "UNEXPLAINED")
        verdicts = lambda r: ([a["verdict"] for a in r["acts"]], r["run"] and (r["run"]["verdict"], r["run"]["op"]))
        mismatches.append((why, name, verdicts(ours) != verdicts(theirs), ours, theirs))

    for key, n in counts.items():
        print(f"{key}: {n}")
    print(f"not parsed by the site: {dict(rejected)}")
    print(f"mismatches: {len(mismatches)}")
    for why, n in collections.Counter(m[0] for m in mismatches).items():
        print(f"  {why}: {n} ({sum(m[2] for m in mismatches if m[0] == why)} with a different verdict)")
    for why, name, moved, ours, theirs in mismatches:
        print(f"  MISMATCH {name} [{why}] verdict differs: {moved}")
        if why == "UNEXPLAINED":
            print(f"    mod  {json.dumps(ours)}\n    page {json.dumps(theirs)}")
    unexplained = sum(m[0] == "UNEXPLAINED" for m in mismatches)
    print("OK" if counts["compared"] and not unexplained else f"FAIL: {unexplained} unexplained")
    return 0 if counts["compared"] and not unexplained else 1


if __name__ == "__main__":
    sys.exit(main())
