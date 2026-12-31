"""Fail when the mod does more counted work than tools/perf_budgets.json allows. Local only: needs the game copy.

usage: python tools/check_perf.py                      the working tree
       python tools/check_perf.py --mod-ref c643e11    a clean export of one commit
       python tools/check_perf.py --plant node|file|task|entry|click --baseline main_a=DIR --baseline main_b=DIR --baseline growth=DIR
                                  build HEAD with one planted mistake; prints PLANT CAUGHT (exit 0) only if the
                                  expected entry and category fail and do not fail in the baseline (saved run folders
                                  of the unplanted build), else PLANT MISSED (exit 1)
       --reuse main_a=DIR --reuse main_b=DIR --reuse growth=DIR
                                                      check saved run folders instead of running the game
       --fill          write the copy (synergy table deep copies) and parse (synergy row reads) budgets from this run
       --plant copy-cache|parse-cache --baseline ...  switch that suggestion cache off; needs filled budgets
       --table FILE    also write the audit table          --cost    add the timing pass to the table

Budgets apply to the measured windows ("allow") and to the transition windows between them ("transitions",
totals only: screen opens, clicks, settle frames). "background" entries (started by a delay or on the thread pool,
so no window owns them) have one total per scenario (launch) for its whole run, all off the main thread. Bot-answer paths (bot_picks) are not measured.
Exit 1 on: a counted operation over its budget, an entry point that neither ran nor has a written reason, one
that ran only outside every window without a written reason, a reason naming no entry point, a window not reached, a counter whose canary is wrong, a method that newly fails to patch, or a mod error line.
Whether an entry point ran, and whether only outside every window, is judged over all launches together.

A pass of the whole check (no --plant, --reuse, --mod-ref or --mod-source) on a clean tree is recorded for
tools/perf_stamp.py. Every release needs that record.
"""
import argparse, fnmatch, json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parent / "perf"))
import run as perf  # noqa: E402
import table  # noqa: E402
import perf_stamp  # noqa: E402

BUDGETS = perf.REPO / "tools/perf_budgets.json"
CATS = ("file", "store", "godotfile", "search", "slots", "reflection", "json", "copy", "parse")
# Budgets --fill writes from a measured run: what the suggestion caches save.
FILLED = ("copy", "parse")
SCENARIOS = ("main_a", "main_b", "growth")
BASE = "HEAD"
ANCHOR = "() => !SwitchedOff && (bot != null || CardAdvicePatch.Solves != null)"
# name: (file, text to find once, what it becomes). The map's "is it live" lambda runs every frame the map is up.
PLANTS = {
    "node": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace("() => ", '() => screen.GetNodeOrNull("SmsPerfPlant") == null && ')),
    "file": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace("() => ", '() => !System.IO.File.Exists("smsperf-plant") && ')),
    "task": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace(
        "() => ", '() => System.Threading.Tasks.Task.Run(() => System.IO.File.Exists("smsperf-plant")) != null && ')),
    "entry": ("MapAdvicePatch.cs", "            Offer(__instance);\n        }\n        catch",
              "            __instance.Resized += () => MainFile.Logger.Info(\"planted\");\n            Offer(__instance);\n        }\n        catch"),
    # Runs only on the click, between two measured windows.
    "click": ("AdviceButton.cs", "                _words = AdviceClick.Activate(active.Toggle",
              "                _ = System.IO.File.Exists(\"smsperf-plant\");\n                _words = AdviceClick.Activate(active.Toggle"),
    # Each switches one suggestion cache off.
    "copy-cache": ("JobGate.cs", "internal static bool Uncached;", "internal static bool Uncached = true;"),
    "parse-cache": ("Synergy.cs", "internal static bool Uncached;", "internal static bool Uncached = true;"),
}
# The failure line each plant has to produce; any other failure says nothing about the plant. An entry is the
# bottom-most mod frame: the map's "is it live" lambda is called by AdviceButton.Tick, so its work is charged there.
EXPECTED = {
    "node": r"\w+: map\w*: AdviceButton\.Tick: search per frame ",
    "file": r"\w+: map\w*: AdviceButton\.Tick: file per frame ",
    "task": r"\w+: map\w*: MapAdvicePatch\.Offer\.lambda(#\d+)?: file .*off the main thread",
    "entry": r"entry point MapAdvicePatch\.Postfix\.lambda(#\d+)? \([^)]*add_Resized[^)]*\) never ran",
    "copy-cache": r"\w+: (transition:\S+|\w+): \S+: copy ",
    "parse-cache": r"\w+: (transition:\S+|\w+): \S+: parse ",
    "click": r"\w+: transition:\S+: AdviceButton\.Add\.lambda(#\d+)?: file ",
}


def failure_key(line):
    """A failure without its window and numbers, so the same fault in another window is still the same fault."""
    m = re.match(r"(\w+): (?:transition:(?:before|toggle_off):\w+|transition:\w+|\w+): (\S+): (\w+) ", line)
    return m.groups() if m else line


def plant_verdict(name, failures, baseline, budgets):
    """(caught, the line to print). baseline: the failures of the same check on the unplanted build."""
    # With no transition budgets the unplanted click fails the same way, so a match would prove nothing.
    if name == "click" and not budgets["transitions"]:
        return False, "PLANT MISSED click: unprovable while the transition budgets are empty"
    # Likewise a cache plant before its category has been filled from a measured run.
    cat = name.removesuffix("-cache") if name.endswith("-cache") else None
    if cat and not any(a["cat"] == cat for k in ("allow", "transitions") for a in budgets[k]):
        return False, f"PLANT MISSED {name}: unprovable while there are no {cat} budgets (run --fill first)"
    without = {failure_key(f) for f in baseline}
    matches = [f for f in failures if re.match(EXPECTED[name], f)]
    hits = [f for f in matches if failure_key(f) not in without]
    if hits:
        return True, f"PLANT CAUGHT {name}: {hits[0]}"
    if matches:
        return False, f"PLANT MISSED {name}: the expected failure is there without the plant: {matches[0]}"
    return False, f"PLANT MISSED {name}: {len(failures)} failure(s), none of them the expected one"


def plant(name, to):
    source = perf.export(BASE, to)
    file, find, put = PLANTS[name]
    path = source / "SlayMyStatsCode" / file
    text = path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    if text.count(find) != 1:
        raise SystemExit(f"plant {name}: the text to change is in {file} {text.count(find)} times, not once")
    path.write_text(text.replace(find, put), encoding="utf-8")
    return source


def canary(result, scenario):
    c = result.get("canary")
    if not c:
        return [f"{scenario}: no counter self-test"]
    entries = {e["entry"]: e for e in c["entries"]}
    out = []
    tick = entries.get("SmsPerf.Canary.Tick", {}).get("ops", {})
    for cat in CATS:
        want = c["per_body"][cat] * c["shapes"]
        got = tick.get(cat, {})
        if got.get("max_frame") != want or got.get("total") != want * c["frames"]:
            out.append(f"{scenario}: counter {cat} read {got.get('max_frame')} a frame and {got.get('total')} in all, "
                       f"expected {want} and {want * c['frames']}")
        if not result["counters_patched"].get(cat):
            out.append(f"{scenario}: counter {cat} patched no method")
    if entries.get("SmsPerf.Canary.Deferred.lambda", {}).get("ops", {}).get("file", {}).get("off") != 1:
        out.append(f"{scenario}: a file read moved off the main thread was not counted")
    empty = entries.get("SmsPerf.Canary.Empty", {})
    if empty.get("calls") != c["frames"]:
        out.append(f"{scenario}: the empty canary did not run once per frame")
    elif empty.get("bytes_total") != 0:
        out.append(f"{scenario}: the hooks themselves allocate")
    return out


def allowance(budgets, window, entry, cat):
    for a in budgets:
        if a["entry"] == entry and a["cat"] == cat and fnmatch.fnmatchcase(window, a["window"]):
            return a
    return {}


def check(results, budgets):
    failures = []
    background = {b["entry"] for b in budgets["background"]}
    for scenario, r in results.items():
        run_totals = {}
        if (r.get("format"), r.get("scenario"), r.get("pass")) != (perf.RESULT_FORMAT, scenario, "count"):
            failures.append(f"{scenario}: expected a current count result for this scenario")
            continue
        failures += [f"{scenario}: {p}" for p in r["problems"]]
        if scenario == "growth":
            growth = r.get("growth", {})
            if growth.get("deck", 0) < 80 or growth.get("relics", 0) < 25 or growth.get("act") != 3:
                failures.append(f"{scenario}: expected a deck of at least 80, at least 25 relics, and act 3, got {growth}")
        if "inventory" not in r:
            failures.append(f"{scenario}: the run did not get as far as instrumenting the mod")
            continue
        if r["patch_classes"] != r["patch_classes_applied"]:
            failures.append(f"{scenario}: {r['patch_classes_applied']} of {r['patch_classes']} patch classes applied")
        for line in r["patch_failures"]:
            if line.split(":")[0] not in budgets["unpatched"]:
                failures.append(f"{scenario}: could not instrument {line}")
        failures += canary(r, scenario)
        seen = {w["name"] for w in r["windows"]}
        for name in budgets["windows"][scenario]:
            if name not in seen and not budgets["windows_not_reached"].get(name):
                failures.append(f"{scenario}: window {name} was not reached")
        for w in r["windows"]:
            # A transition has no steady frame, so only its totals are budgeted.
            between = w.get("transition", False)
            keys = (("total", "in the window"), ("off", "off the main thread"))
            if not between:
                keys = (("max_frame", "per frame"), *keys)
            for e in w["entries"]:
                for cat, got in e["ops"].items():
                    if e["entry"] in background:
                        key = (e["entry"], cat)
                        run_totals[key] = run_totals.get(key, 0) + got["total"]
                        if got["max_frame"] or got["total"] != got["off"]:
                            failures.append(f"{scenario}: {w['name']}: {e['entry']}: {cat} on the main thread "
                                            f"{got['total'] - got['off']} (background work, allowed 0)")
                        continue
                    allowed = allowance(budgets["transitions" if between else "allow"], w["name"], e["entry"], cat)
                    over = [f"{what} {got[key]} (allowed {allowed.get(key, 0)})"
                            for key, what in keys
                            if got[key] > allowed.get(key, 0)]
                    if over:
                        failures.append(f"{scenario}: {w['name']}: {e['entry']}: {cat} " + ", ".join(over))
        for (entry, cat), total in sorted(run_totals.items()):
            allowed = next((b["totals"].get(scenario, 0) for b in budgets["background"]
                            if b["entry"] == entry and b["cat"] == cat), 0)
            if total > allowed:
                failures.append(f"{scenario}: run: {entry}: {cat} in the whole run {total} (allowed {allowed})")
    for key in ("game", "mod_sha256", "profiler_sha256"):
        values = {r.get(key) for r in results.values()}
        if len(values) != 1 or not next(iter(values), None):
            failures.append(f"scenarios disagree on or lack {key}")
    if set(results) == set(SCENARIOS) and all("inventory" in r for r in results.values()):
        ran = set().union(*(set(r.get("called_ever", [])) for r in results.values()))
        inventory = {k: v for r in results.values() for k, v in r["inventory"].items()}
        # A start-up delay decides whether and where these are seen; what they do when seen is still budgeted above.
        timed = {name for name, reason in budgets["timing_dependent"].items() if reason}
        for name, how in sorted(inventory.items()):
            if name not in ran and name not in timed and not budgets["not_reached"].get(name):
                failures.append(f"entry point {name} ({how}) never ran and has no written reason")
        windowed = set().union(*(set(w["called"]) for r in results.values() for w in r.get("windows", []) if not w.get("transition")))
        for name in sorted(set(inventory) & ran - windowed - timed):
            if not budgets["outside_windows"].get(name):
                failures.append(f"entry point {name} ran only outside every window and has no written reason")
        for key in ("not_reached", "outside_windows", "timing_dependent"):
            failures += [f"{key} has a reason for {name}, which is not an entry point of this build"
                         for name in sorted(set(budgets[key]) - set(inventory))]
    else:
        failures.append("entry point completeness not checked: it needs every scenario")
    return failures


def fill(results, budgets):
    """Replaces the copy and parse budgets with what these runs counted. Refuses a run that fails on anything else."""
    bare = {**budgets, **{k: [b for b in budgets[k] if b.get("cat") not in FILLED] for k in ("allow", "transitions", "background")}}
    other = [f for f in check(results, bare) if not any(failure_key(f)[2:] == (cat,) for cat in FILLED
                                                       if isinstance(failure_key(f), tuple))]
    if other:
        raise SystemExit("nothing filled; the run fails on something else:\n" + "\n".join(other))
    background = {b["entry"] for b in budgets["background"]}
    rows, totals = {}, {}
    for scenario, r in results.items():
        for w in r["windows"]:
            between = w.get("transition", False)
            for e in w["entries"]:
                for cat in FILLED:
                    got = e["ops"].get(cat)
                    if not got:
                        continue
                    if e["entry"] in background:
                        run = totals.setdefault((e["entry"], cat), {})
                        run[scenario] = run.get(scenario, 0) + got["total"]
                        continue
                    key = ("transitions" if between else "allow", w["name"], e["entry"], cat)
                    row = rows.setdefault(key, {})
                    # The same window name in two launches gets the larger of the two.
                    for field in ("total", "off") if between else ("max_frame", "total", "off"):
                        row[field] = max(row.get(field, 0), got[field])
    for (kind, window, entry, cat), counts in sorted(rows.items()):
        bare[kind].append({"window": window, "entry": entry, "cat": cat, **counts,
                           "reason": f"measured: synergy {'table copies' if cat == 'copy' else 'row parses'} with the caches on"})
    for (entry, cat), run in sorted(totals.items()):
        bare["background"].append({"entry": entry, "cat": cat, "totals": run,
                                   "reason": "measured with the caches on"})
    return bare


def saved(directory):
    return json.loads((Path(directory) / "result.json").read_text(encoding="utf-8-sig"))


def load_or_run(o, reuse, job):
    game = job / "game" if job is not None else None
    source, label = Path(o.mod_source or perf.REPO), "tree"
    if o.mod_ref:
        source, label = perf.export(o.mod_ref, job / "source"), "ref"
    if o.plant:
        source, label = plant(o.plant, job / "source"), f"plant-{o.plant}"
    if set(reuse) != set(SCENARIOS):
        built = job / "build"
        perf.setup_game(game)
        perf.build(source, built, game)
        perf.install(source, built, game)
    results = {}
    for s in SCENARIOS:
        if s in reuse:
            results[s] = saved(reuse[s])
        else:
            results[s] = perf.run(f"check-{label}-{s}", game, "count", s)
            print(f"{s}: {results[s]['seconds']} s, {len(results[s]['windows'])} windows", flush=True)
    return game, label, results


def main():
    a = argparse.ArgumentParser()
    source = a.add_mutually_exclusive_group()
    source.add_argument("--mod-source")
    source.add_argument("--mod-ref")
    source.add_argument("--plant", choices=sorted(PLANTS))
    a.add_argument("--reuse", action="append", default=[], metavar="SCENARIO=DIR")
    a.add_argument("--baseline", action="append", default=[], metavar="SCENARIO=DIR")
    a.add_argument("--table", type=Path)
    a.add_argument("--cost", action="store_true")
    a.add_argument("--fill", action="store_true")
    o = a.parse_args()
    def folders(arguments, option):
        out = {}
        for argument in arguments:
            scenario, separator, directory = argument.partition("=")
            if not separator or not directory or scenario not in SCENARIOS or scenario in out:
                a.error(f"invalid or repeated {option} argument {argument!r}")
            out[scenario] = directory
        return out

    reuse = folders(o.reuse, "reuse")
    o.baseline = folders(o.baseline, "baseline")
    if set(o.baseline) != (set(SCENARIOS) if o.plant else set()):
        a.error("--plant takes --baseline for every scenario, and nothing else takes it")
    if o.fill and (o.plant or o.mod_ref or o.mod_source):
        a.error("--fill writes budgets for the working tree only")
    if reuse and o.plant:
        a.error("--plant requires fresh measurements")
    if set(reuse) == set(SCENARIOS) and (o.mod_ref or o.mod_source or o.cost):
        a.error("reusing every scenario audits the saved build and cannot select a source or run a timing pass")
    print("check_perf: NOT MEASURED: bot-answer paths (bot_picks, on by default for players)", flush=True)
    budgets = json.loads(BUDGETS.read_text(encoding="utf-8"))
    if set(reuse) == set(SCENARIOS):
        print("Checking saved count results")
        return audit(o, reuse, None, budgets)
    whole = not (o.plant or o.fill or reuse or o.mod_ref or o.mod_source)
    before = perf_stamp.clean_key(perf.REPO) if whole else None
    with perf.workspace() as directory:
        code = audit(o, reuse, Path(directory), budgets)
    if whole and code == 0:
        if before and before == perf_stamp.clean_key(perf.REPO):
            perf_stamp.record(perf.REPO, before)
            print("check_perf: pass recorded; this code can be released")
        else:
            print("check_perf: pass NOT recorded (uncommitted changes); commit and run it again before releasing")
    return code


def audit(o, reuse, job, budgets):
    game, label, results = load_or_run(o, reuse, job)
    if o.fill:
        BUDGETS.write_text(json.dumps(fill(results, budgets), indent=1) + "\n", encoding="utf-8", newline="\n")
        print(f"check_perf: copy and parse budgets written to {BUDGETS.name}; review the diff, commit, then run the check")
        return 0
    failures = check(results, budgets)
    cost = {}
    if o.cost and not failures:
        for s in SCENARIOS:
            entries = sorted({e["entry"] for w in results[s]["windows"] for e in w["entries"]})
            cost[s] = perf.run(f"cost-{label}-{s}", game, "cost", s, entries)
            failures += [f"{s} timing pass: {p}" for p in cost[s]["problems"]]
    if o.table:
        table.write(o.table, results, cost, budgets, failures)
    for line in failures:
        print("FAIL", line)
    print(f"check_perf: {len(failures)} failure(s)")
    if o.plant:
        before = {s: saved(d) for s, d in o.baseline.items()}
        for key in ("game", "profiler_sha256"):
            if {r.get(key) for r in before.values()} != {r.get(key) for r in results.values()}:
                raise SystemExit(f"the baseline runs differ from this run in {key}")
        caught, line = plant_verdict(o.plant, failures, check(before, budgets), budgets)
        print(line)
        return 0 if caught else 1
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
