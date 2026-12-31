"""Compare the time and bytes of two mod builds in one sitting. Local only: needs the game copy and an idle machine.

usage: python tools/perf/timing.py OUT [--old c643e11] [--new HEAD] [--rounds 2]
                                   [--reuse-counts old|new:SCENARIO=RUN_DIR ...] [--dry-run]

Both builds are built before the first launch. Then, per scenario: a count pass for each build without a reused
one (it names the entry points to time), then timing passes old, new, old, new (--rounds of each), so a drift in
machine load hits both alike. A launch with system CPU load above 50% is marked and repeated once.
OUT gets table.md, launches.json and raw/ (one result per launch), rewritten after every launch.
"""
import argparse, ctypes, json, shutil, subprocess, sys, time
from ctypes import wintypes
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import run as perf  # noqa: E402

SCENARIOS = ("main_a", "main_b", "growth")
BUILDS = ("old", "new")
LOAD_LIMIT = 50.0
# Seconds a counting launch took. A timing launch of these scenarios has no measured duration: it is assumed equal.
COUNT_SECONDS = {"main_a": 83, "main_b": 144, "growth": 152}


def load_percent(before, after):
    """Busy share of all cores between two (idle, kernel + user) readings; kernel time includes idle."""
    return 100 * (1 - (after[0] - before[0]) / max(1, after[1] - before[1]))


def system_times():
    idle, kernel, user = wintypes.FILETIME(), wintypes.FILETIME(), wintypes.FILETIME()
    ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle), ctypes.byref(kernel), ctypes.byref(user))
    v = [(f.dwHighDateTime << 32) | f.dwLowDateTime for f in (idle, kernel, user)]
    return v[0], v[1] + v[2]


def flagged(load):
    return load > LOAD_LIMIT


def with_repeat(attempt):
    """Run attempt() (returns a record with "load"), once more if the load was too high. All records, in order."""
    records = []
    for _ in range(2):
        record = attempt()
        record["flagged"] = flagged(record["load"])
        records.append(record)
        if not record["flagged"]:
            break
    return records


def chosen(records):
    """The attempt the table uses: one with a result and no problems first, then unflagged, then the lower load."""
    usable = [r for r in records if r.get("result")]
    return min(usable, key=lambda r: (bool(r["result"]["problems"]), r["flagged"], r["load"])) if usable else None


def entry_names(result):
    return sorted({e["entry"] for w in result["windows"] for e in w["entries"] if not e["entry"].startswith("SmsPerf.")})


def figures(result):
    """(window, entry) -> (unit, us, bytes, calls): per frame in a measured window, per call between windows."""
    sums = {}
    for w in result["windows"]:
        for e in w["entries"]:
            if e["entry"].startswith("SmsPerf.") or not e["calls"]:  # off-thread calls are not timed
                continue
            s = sums.setdefault((w["name"], e["entry"]), [w.get("transition", False), 0, 0, 0, 0])
            for i, value in enumerate((w["frames"], e["us_total"], e["bytes_total"], e["calls"]), 1):
                s[i] += value
    out = {}
    for key, (between, frames, us, size, calls) in sums.items():
        per = calls if between else frames
        out[key] = ("call" if between else "frame", us / per, size / per, calls)
    return out


def table_lines(launches, header=()):
    """launches: records with build, scenario, pass, round, attempt, load, flagged, result, error."""
    groups = {}
    for r in launches:
        groups.setdefault((r["scenario"], r["pass"], r["build"], r["round"]), []).append(r)
    values, high = {}, set()
    for (scenario, which, build, _), records in groups.items():
        best = chosen(records) if which == "cost" else None
        if best is None:
            continue
        if best["flagged"]:
            high.add((scenario, build))
        for key, figure in figures(best["result"]).items():
            values.setdefault((scenario, *key), {}).setdefault(build, []).append(figure)

    def mean(found, index):
        return f"{sum(f[index] for f in found) / len(found):.2f}" if found else "-"

    lines = ["# Timing: old build against new", "", *header, "",
             "us and bytes are per frame in a measured window and per call between windows (transition:), "
             "the mean over the rounds. `-`: not measured in that build. `high load`: a figure in the row comes from "
             f"a launch above {LOAD_LIMIT:.0f}% CPU load.", "",
             "| Scenario | Window | Entry point | Per | us old | us new | Bytes old | Bytes new | Calls old / new | Note |",
             "|---|---|---|---|---|---|---|---|---|---|"]
    for (scenario, window, entry), by in sorted(values.items()):
        old, new = by.get("old", []), by.get("new", [])
        note = "high load" if any((scenario, b) in high for b in by) else ""
        calls = " / ".join(f"{sum(f[3] for f in x) / len(x):.0f}" if x else "-" for x in (old, new))
        lines.append(f"| {scenario} | {window} | {entry} | {(old or new)[0][0]} | {mean(old, 1)} | {mean(new, 1)} | "
                     f"{mean(old, 2)} | {mean(new, 2)} | {calls} | {note} |")
    lines += ["", "## Launches", "", "| Scenario | Pass | Build | Round | Attempt | Seconds | CPU load | Problems |",
              "|---|---|---|---|---|---|---|---|"]
    for r in launches:
        problems = r.get("error") or "; ".join(r["result"]["problems"][:3]).replace("|", "/").replace("\n", " ")[:300]
        seconds = r["result"]["seconds"] if r.get("result") else "-"
        lines.append(f"| {r['scenario']} | {r['pass']} | {r['build']} | {r['round']} | {r['attempt']} | {seconds} | "
                     f"{r['load']:.0f}%{' HIGH' if r['flagged'] else ''} | {problems or 'none'} |")
    return lines


def plan(reused, rounds):
    """Every launch, in order: (scenario, pass, build, round)."""
    launches = []
    for s in SCENARIOS:
        launches += [(s, "count", b, 1) for b in BUILDS if (b, s) not in reused]
        launches += [(s, "cost", b, n) for n in range(1, rounds + 1) for b in BUILDS]
    return launches


def saved_count(directory, scenario):
    path = Path(directory) / "result.json"
    if not path.is_file():
        raise SystemExit(f"no result.json in {directory}")
    r = json.loads(path.read_text(encoding="utf-8-sig"))
    if (r.get("format"), r.get("scenario"), r.get("pass")) != (perf.RESULT_FORMAT, scenario, "count"):
        raise SystemExit(f"{directory} is not a current count result for {scenario}")
    if not entry_names(r):
        raise SystemExit(f"{directory} names no entry points")
    return r


def validate(o):
    """Everything that can be checked without building or launching."""
    reused = {}
    for argument in o.reuse_counts:
        key, _, directory = argument.partition("=")
        build, _, scenario = key.partition(":")
        if build not in BUILDS or scenario not in SCENARIOS or not directory or (build, scenario) in reused:
            raise SystemExit(f"invalid or repeated --reuse-counts {argument!r} (old|new:SCENARIO=RUN_DIR)")
        reused[build, scenario] = saved_count(directory, scenario)
    if o.rounds < 1:
        raise SystemExit("--rounds must be at least 1")
    commits = {}
    for build in BUILDS:
        r = subprocess.run(["git", "-C", str(perf.REPO), "rev-parse", "--verify", "--end-of-options",
                            f"{getattr(o, build)}^{{commit}}"], capture_output=True, text=True)
        if r.returncode:
            raise SystemExit(f"--{build}: no commit {getattr(o, build)!r}")
        commits[build] = r.stdout.strip()
    if not (perf.SIM / "SlayTheSpire2.exe").is_file():
        raise SystemExit(f"no staged game at {perf.SIM}")
    for f in ("pack.json.gz", "picks.json.gz"):
        if not (perf.STATS / f).is_file():
            raise SystemExit(f"missing stats file {perf.STATS / f}")
    if not shutil.which("dotnet"):
        raise SystemExit("dotnet is not on PATH")
    if o.out.exists() and (not o.out.is_dir() or any(o.out.iterdir())):
        raise SystemExit(f"{o.out} is not an empty folder")
    version = json.loads((perf.SIM / "release_info.json").read_text(encoding="utf-8-sig"))["version"]
    for (build, scenario), r in reused.items():
        if r.get("game") != version:
            raise SystemExit(f"reused {build}:{scenario} count is from game {r.get('game')}, staged is {version}")
    return reused, commits


def save(out, launches, header):
    (out / "launches.json").write_text(
        json.dumps([{k: v for k, v in r.items() if k != "result"} for r in launches], indent=1), encoding="utf-8")
    (out / "table.md").write_text("\n".join(table_lines(launches, header)) + "\n", encoding="utf-8")


def measure(o, reused, commits, job):
    games = {}
    for build in BUILDS:  # both built before any launch, so a build error costs no launch time
        games[build] = job / build / "game"
        perf.setup_game(games[build])
        source = perf.export(commits[build], job / build / "source")
        perf.build(source, job / build / "built", games[build])
        perf.install(source, job / build / "built", games[build])
        print(f"built {build} {commits[build][:7]}", flush=True)
    o.out.mkdir(parents=True, exist_ok=True)
    (o.out / "raw").mkdir()
    header = [f"Old {commits['old'][:7]}, new {commits['new'][:7]}. Rounds: {o.rounds}."]
    for (build, scenario), r in reused.items():
        same = r.get("mod_sha256") == perf.digest(games[build] / "mods/SlayMyStats/SlayMyStats.dll")
        header.append(f"Reused {build} {scenario} count: {'same' if same else 'a different'} mod dll as this build.")
    counts, launches = dict(reused), []
    for scenario, which, build, round_ in plan(reused, o.rounds):
        entries = None
        if which == "cost":
            if (build, scenario) not in counts:
                print(f"skipped timing {build} {scenario}: no count result", flush=True)
                continue
            entries = entry_names(counts[build, scenario])

        def attempt():
            record = {"scenario": scenario, "pass": which, "build": build, "round": round_, "result": None, "error": None,
                      "attempt": 1 + sum((r["scenario"], r["pass"], r["build"], r["round"]) ==
                                         (scenario, which, build, round_) for r in launches)}
            # Waited for here, so the wait is not part of the load reading.
            waited = time.monotonic()
            while perf.game_pids() and time.monotonic() - waited < perf.WAIT_SECONDS:
                time.sleep(15)
            before = system_times()
            try:
                record["result"] = perf.run(f"timing-{which}-{build}-{scenario}", games[build], which, scenario, entries)
            except (Exception, SystemExit) as e:  # one bad launch must not lose the rest
                record["error"] = f"{type(e).__name__}: {e}".replace("|", "/").replace("\n", " ")[:300]
            record["load"] = load_percent(before, system_times())
            record["flagged"] = flagged(record["load"])
            launches.append(record)
            if record["result"]:
                name = f"{len(launches):02d}-{scenario}-{which}-{build}.json"
                (o.out / "raw" / name).write_text(json.dumps(record["result"], indent=1), encoding="utf-8")
            save(o.out, launches, header)
            print(f"{time.strftime('%H:%M:%S')} {scenario} {which} {build}: load {record['load']:.0f}%"
                  f"{' HIGH' if record['flagged'] else ''}, "
                  f"{record['error'] or str(len(record['result']['problems'])) + ' problems'}", flush=True)
            return record

        best = chosen(with_repeat(attempt))
        if which == "count" and best and entry_names(best["result"]):
            counts[build, scenario] = best["result"]
    bad = [r for r in launches if r["error"] or r["result"]["problems"]]
    print(f"{len(launches)} launches, {len(bad)} with problems; table {o.out / 'table.md'}")
    return 1 if bad else 0


def main(argv=None):
    a = argparse.ArgumentParser()
    a.add_argument("out", type=Path)
    a.add_argument("--old", default="c643e11")
    a.add_argument("--new", default="HEAD")
    a.add_argument("--rounds", type=int, default=2)
    a.add_argument("--reuse-counts", action="append", default=[], metavar="BUILD:SCENARIO=DIR")
    a.add_argument("--dry-run", action="store_true")
    o = a.parse_args(argv)
    o.out = o.out.resolve()
    reused, commits = validate(o)
    launches = plan(reused, o.rounds)
    total = sum(COUNT_SECONDS[s] for s, *_ in launches)
    print(f"old {commits['old'][:7]}, new {commits['new'][:7]}, output {o.out}")
    for i, (scenario, which, build, round_) in enumerate(launches, 1):
        print(f"{i:2d}. {which:5s} {scenario:6s} {build} round {round_}: about {COUNT_SECONDS[scenario]} s")
    print(f"Estimate {total} s for {len(launches)} launches, up to {2 * total} s if every one is repeated. "
          "Timing durations are assumed equal to counting ones; copying the game and building are not included.")
    if perf.game_pids():
        print("A game is running now: a real run waits for it.")
        if not o.dry_run:
            raise SystemExit("start when no SlayTheSpire2 is running")
    if o.dry_run:
        return 0
    with perf.workspace() as directory:
        return measure(o, reused, commits, Path(directory))


if __name__ == "__main__":
    sys.exit(main())
