"""Fail when the mod does more counted work than tools/perf_budgets.json allows. Local only: needs the game copy.

usage: python tools/check_perf.py                      the working tree
       python tools/check_perf.py --mod-ref c643e11    a clean export of one commit
       python tools/check_perf.py --plant node|file|task|entry
                                  build c643e11 with one planted mistake; the check must then exit 1
       --reuse main=DIR --reuse growth=DIR             check saved run folders instead of running the game
       --table FILE    also write the audit table          --cost    add the timing pass to the table

Exit 1 on: a counted operation over its budget, an entry point that neither ran nor has a written reason, a
window not reached, a counter whose canary is wrong, a method that newly fails to patch, or a mod error line.
"""
import argparse, fnmatch, json, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "perf"))
import run as perf  # noqa: E402
import table  # noqa: E402

BUDGETS = perf.REPO / "tools/perf_budgets.json"
CATS = ("file", "store", "godotfile", "search", "slots", "reflection", "json")
SCENARIOS = ("main", "growth")
BASE = "c643e11"
ANCHOR = "() => !SwitchedOff && (bot != null || CardAdvicePatch.Solves != null)"
# name: (file, text to find once, what it becomes). The map's "is it live" lambda runs every frame the map is up.
PLANTS = {
    "node": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace("() => ", '() => screen.GetNodeOrNull("SmsPerfPlant") == null && ')),
    "file": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace("() => ", '() => !System.IO.File.Exists("smsperf-plant") && ')),
    "task": ("MapAdvicePatch.cs", ANCHOR, ANCHOR.replace(
        "() => ", '() => System.Threading.Tasks.Task.Run(() => System.IO.File.Exists("smsperf-plant")) != null && ')),
    "entry": ("MapAdvicePatch.cs", "            Offer(__instance);\n        }\n        catch",
              "            __instance.Resized += () => MainFile.Logger.Info(\"planted\");\n            Offer(__instance);\n        }\n        catch"),
}


def plant(name):
    source = perf.export(BASE, perf.WORK / "scratch" / f"plant-{name}")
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
    if entries.get("SmsPerf.Canary.Empty", {}).get("bytes_total") != 0:
        out.append(f"{scenario}: the hooks themselves allocate")
    return out


def allowance(budgets, window, entry, cat):
    for a in budgets["allow"]:
        if a["entry"] == entry and a["cat"] == cat and fnmatch.fnmatchcase(window, a["window"]):
            return a
    return {}


def check(results, budgets):
    failures = []
    for scenario, r in results.items():
        failures += [f"{scenario}: {p}" for p in r["problems"]]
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
            for e in w["entries"]:
                for cat, got in e["ops"].items():
                    allowed = allowance(budgets, w["name"], e["entry"], cat)
                    over = [f"{what} {got[key]} (allowed {allowed.get(key, 0)})"
                            for key, what in (("max_frame", "per frame"), ("total", "in the window"), ("off", "off the main thread"))
                            if got[key] > allowed.get(key, 0)]
                    if over:
                        failures.append(f"{scenario}: {w['name']}: {e['entry']}: {cat} " + ", ".join(over))
    if set(results) == set(SCENARIOS) and all("inventory" in r for r in results.values()):
        ran = set().union(*(set(r.get("called_ever", [])) for r in results.values()))
        inventory = {k: v for r in results.values() for k, v in r["inventory"].items()}
        for name, how in sorted(inventory.items()):
            if name not in ran and not budgets["not_reached"].get(name):
                failures.append(f"entry point {name} ({how}) never ran and has no written reason")
    else:
        failures.append("entry point completeness not checked: it needs both scenarios")
    return failures


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--mod-source", default=str(perf.REPO))
    a.add_argument("--mod-ref")
    a.add_argument("--plant", choices=sorted(PLANTS))
    a.add_argument("--reuse", action="append", default=[], metavar="SCENARIO=DIR")
    a.add_argument("--table", type=Path)
    a.add_argument("--cost", action="store_true")
    o = a.parse_args()
    budgets = json.loads(BUDGETS.read_text(encoding="utf-8"))
    reuse = dict(x.split("=", 1) for x in o.reuse)
    source, label = Path(o.mod_source), "tree"
    if o.mod_ref:
        source, label = perf.export(o.mod_ref, perf.WORK / "scratch" / o.mod_ref), o.mod_ref
    if o.plant:
        source, label = plant(o.plant), f"plant-{o.plant}"
    built = perf.WORK / f"build-{label}"
    if set(reuse) != set(SCENARIOS):
        perf.build(source, built)
    results = {}
    for s in SCENARIOS:
        if s in reuse:
            results[s] = json.loads((Path(reuse[s]) / "result.json").read_text(encoding="utf-8-sig"))
        else:
            results[s] = perf.run(f"check-{label}-{s}", source, built, "count", s)
            print(f"{s}: {results[s]['seconds']} s, {len(results[s]['windows'])} windows", flush=True)
    failures = check(results, budgets)
    cost = {}
    if o.cost and not failures:
        for s in SCENARIOS:
            entries = sorted({e["entry"] for w in results[s]["windows"] for e in w["entries"]})
            cost[s] = perf.run(f"cost-{label}-{s}", source, built, "cost", s, entries)
            failures += [f"{s} timing pass: {p}" for p in cost[s]["problems"]]
    if o.table:
        table.write(o.table, results, cost, budgets)
    for line in failures:
        print("FAIL", line)
    print(f"check_perf: {len(failures)} failure(s)")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
