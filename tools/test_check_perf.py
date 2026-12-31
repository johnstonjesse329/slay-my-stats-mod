"""check_perf's verdicts on synthetic results; no game needed. usage: python tools/test_check_perf.py"""
import os
import subprocess
import unittest
from pathlib import Path

import check_perf as c

BUDGETS = {"transitions": [{}], "allow": [], "windows": {s: [] for s in c.SCENARIOS}, "windows_not_reached": {},
           "unpatched": {}, "not_reached": {}, "outside_windows": {},
           "timing_dependent": {}, "background": []}
HITS = {
    "node": "main: map_on: AdviceButton.Tick: search per frame 1 (allowed 0)",
    "file": "main: map_on: AdviceButton.Tick: file per frame 1 (allowed 0)",
    "task": "main: map_on: MapAdvicePatch.Offer.lambda: file off the main thread 1 (allowed 0)",
    "entry": "entry point MapAdvicePatch.Postfix.lambda (delegate given to Control.add_Resized in MapAdvicePatch.Postfix)"
             " never ran and has no written reason",
    "click": "main: transition:before:map_on: AdviceButton.Add.lambda: file in the window 1 (allowed 0)",
}


class Verdicts(unittest.TestCase):
    def test_caught_and_missed(self):
        other = "main: shop_on: ShopAdvicePatch.Postfix: json per frame 1 (allowed 0)"
        for name, hit in HITS.items():
            self.assertTrue(c.plant_verdict(name, [other, hit], [other], BUDGETS)[0], name)
            caught, line = c.plant_verdict(name, [other], [], BUDGETS)
            self.assertFalse(caught, name)
            self.assertIn("PLANT MISSED", line)
            self.assertFalse(c.plant_verdict(name, [], [], BUDGETS)[0], name)

    def test_failure_without_the_plant_does_not_count(self):
        for name, hit in HITS.items():
            caught, line = c.plant_verdict(name, [hit], [hit], BUDGETS)
            self.assertFalse(caught, name)
            self.assertIn("without the plant", line)
        moved = HITS["node"].replace("map_on", "map_off").replace("frame 1", "frame 2")
        self.assertFalse(c.plant_verdict("node", [HITS["node"]], [moved], BUDGETS)[0])

    def test_wrong_entry_or_category_is_missed(self):
        for name, line in (("node", HITS["file"]), ("file", HITS["node"]),
                           ("node", HITS["node"].replace("Tick", "Add")),
                           ("click", HITS["click"].replace("Add.lambda", "Tick"))):
            self.assertFalse(c.plant_verdict(name, [line], [], BUDGETS)[0], (name, line))

    def test_background_has_one_total_for_the_run(self):
        budgets = {**BUDGETS, "background": [{"entry": "U.D", "cat": "store", "totals": {"main_a": 8, "growth": 8}}]}

        def failures(*windows, off=None, frame=0, cat="store"):
            rows = [{"name": name, "transition": name.startswith("transition:"), "called": {},
                     "entries": [{"entry": "U.D", "ops": {cat: {"total": n, "off": n if off is None else off,
                                                                "max_frame": frame}}}]}
                    for name, n in windows]
            result = {"format": c.perf.RESULT_FORMAT, "scenario": "main_a", "pass": "count", "problems": [],
                      "inventory": {}, "called_ever": [], "windows": rows, "patch_classes": 0,
                      "patch_classes_applied": 0, "patch_failures": []}
            return [f for f in c.check({"main_a": result}, budgets) if "U.D" in f]

        for window in ("menu", "transition:before:menu", "combat_idle"):
            self.assertEqual(failures((window, 4), ("run_end", 4)), [])
        self.assertEqual(failures(("menu", 5), ("run_end", 4)), ["main_a: run: U.D: store in the whole run 9 (allowed 8)"])
        self.assertIn("allowed 0", failures(("menu", 1), cat="json")[0])
        self.assertIn("on the main thread", failures(("menu", 1), off=0, frame=1)[0])

    def test_real_background_entries_have_no_window_budgets(self):
        budgets = c.json.loads(c.BUDGETS.read_text(encoding="utf-8"))
        names = {b["entry"] for b in budgets["background"]}
        self.assertTrue(all(b["reason"] for b in budgets["background"]))
        self.assertFalse([a for k in ("allow", "transitions") for a in budgets[k] if a["entry"] in names])

    def test_checkpoint_writes_have_no_slack(self):
        budgets = c.json.loads(c.BUDGETS.read_text(encoding="utf-8"))
        entry = "RunCheckpoint.Save.lambda"
        real = [b for b in budgets["background"] if b["entry"] == entry]
        # 3 folders, 1 per write, 1 for the first log, 3 per append (derivation in the budget's reason).
        derived = {"main_a": 3 + 7 + 3 + 2, "main_b": 3 + 9 + 1 + 3 * 3, "growth": 3 + 11 + 1 + 2 * 3}
        self.assertEqual([b["totals"] for b in real], [derived])
        for scenario, total in derived.items():
            def failures(n):
                row = {"name": "run_end", "called": {},
                       "entries": [{"entry": entry, "ops": {"store": {"total": n, "off": n, "max_frame": 0}}}]}
                result = {"format": c.perf.RESULT_FORMAT, "scenario": scenario, "pass": "count", "problems": [],
                          "inventory": {}, "called_ever": [], "windows": [row], "patch_classes": 0,
                          "patch_classes_applied": 0, "patch_failures": []}
                return [f for f in c.check({scenario: result}, budgets) if f": run: {entry}" in f]

            self.assertEqual(failures(total), [])
            # One more save that writes costs at least the small file.
            self.assertEqual(failures(total + 1),
                             [f"{scenario}: run: {entry}: store in the whole run {total + 1} (allowed {total})"])

    def test_cache_plants_need_filled_budgets_and_their_own_category(self):
        for name, cat, wrong in (("copy-cache", "copy", "parse"), ("parse-cache", "parse", "copy")):
            hit = f"main_b: card_reward_on: CardAdvicePatch.Postfix: {cat} per frame 3 (allowed 1)"
            filled = {**BUDGETS, "transitions": [{"cat": cat}]}
            self.assertTrue(c.plant_verdict(name, [hit], [], filled)[0], name)
            self.assertFalse(c.plant_verdict(name, [hit.replace(cat, wrong)], [], filled)[0], name)
            self.assertFalse(c.plant_verdict(name, [hit], [hit], filled)[0], name)
            caught, line = c.plant_verdict(name, [hit], [], {**filled, "allow": [], "transitions": [{"cat": wrong}]})
            self.assertFalse(caught, name)
            self.assertIn("run --fill first", line)

    def test_cache_plants_change_the_build(self):
        for name in ("copy-cache", "parse-cache"):
            file, find, put = c.PLANTS[name]
            self.assertEqual((c.perf.REPO / "SlayMyStatsCode" / file).read_text(encoding="utf-8-sig").count(find), 1, name)
            self.assertNotEqual(find, put)

    def test_fill_writes_what_was_counted_and_nothing_else_passes(self):
        def results(copies, problems=()):
            def row(name, between=False):
                ops = {"copy": {"total": copies, "max_frame": 0 if between else copies, "off": 0},
                       "parse": {"total": 40, "max_frame": 0 if between else 40, "off": 0}}
                return {"name": name, "transition": between, "called": {"A.B": 1},
                        "entries": [{"entry": "A.B", "ops": ops}]}

            return {s: {"format": c.perf.RESULT_FORMAT, "scenario": s, "pass": "count", "problems": list(problems),
                        "inventory": {"A.B": "patch"}, "called_ever": ["A.B"], "patch_classes": 0,
                        "patch_classes_applied": 0, "patch_failures": [], "windows": [row("w"), row("transition:x", True)],
                        "canary": {"frames": 1, "shapes": 1, "per_body": {k: 1 for k in c.CATS}, "entries": [
                            {"entry": "SmsPerf.Canary.Tick", "ops": {k: {"max_frame": 1, "total": 1} for k in c.CATS}},
                            {"entry": "SmsPerf.Canary.Deferred.lambda", "ops": {"file": {"off": 1}}},
                            {"entry": "SmsPerf.Canary.Empty", "calls": 1, "bytes_total": 0}]},
                        "counters_patched": {k: 1 for k in c.CATS}, "game": "g", "mod_sha256": "m",
                        "profiler_sha256": "p", "growth": {"deck": 80, "relics": 25, "act": 3}}
                    for s in c.SCENARIOS}

        filled = c.fill(results(2), {**BUDGETS, "transitions": []})
        self.assertEqual(c.check(results(2), filled), [])
        over = c.check(results(3), filled)
        self.assertIn("main_a: w: A.B: copy per frame 3 (allowed 2), in the window 3 (allowed 2)", over)
        self.assertIn("main_a: transition:x: A.B: copy in the window 3 (allowed 2)", over)
        self.assertEqual(c.fill(results(2), filled), filled)
        with self.assertRaises(SystemExit):
            c.fill(results(2, ["window w was wrong"]), {**BUDGETS, "transitions": []})

    def test_click_needs_transition_budgets(self):
        self.assertFalse(c.plant_verdict("click", [HITS["click"]], [], {"transitions": []})[0])

    def test_seen_only_in_a_transition_is_outside_every_window(self):
        def result(scenario):
            window = {"name": "transition:x", "transition": True, "entries": [], "called": {"A.B": 1}}
            return {"format": c.perf.RESULT_FORMAT, "scenario": scenario, "pass": "count", "problems": [],
                    "inventory": {"A.B": "patch"}, "called_ever": ["A.B"], "windows": [window], "patch_classes": 0,
                    "patch_classes_applied": 0, "patch_failures": []}

        failures = c.check({s: result(s) for s in c.SCENARIOS}, BUDGETS)
        self.assertIn("entry point A.B ran only outside every window and has no written reason", failures)

    def test_timing_dependent(self):
        def results(ran, window=None):
            entries = [{"entry": "A.B", "ops": {"file": {"total": 1, "off": 1, "max_frame": 0}}}] if ran else []
            windows = [{"name": window, "entries": entries, "called": {"A.B": 1}}] if window else []
            return {s: {"format": c.perf.RESULT_FORMAT, "scenario": s, "pass": "count", "problems": [],
                        "inventory": {"A.B": "task", "C.D": "task"}, "called_ever": ["A.B"] if ran else [],
                        "windows": windows, "patch_classes": 0, "patch_classes_applied": 0, "patch_failures": []}
                    for s in c.SCENARIOS}

        declared = {**BUDGETS, "timing_dependent": {"A.B": "start-up delay"}}
        for ran in (False, True):
            failures = c.check(results(ran), declared)
            self.assertFalse([f for f in failures if "A.B" in f], failures)
            self.assertIn("entry point C.D (task) never ran and has no written reason", failures)
        for budgets in (BUDGETS, {**BUDGETS, "timing_dependent": {"A.B": ""}}):
            self.assertIn("entry point A.B (task) never ran and has no written reason", c.check(results(False), budgets))
        over = c.check(results(True, "menu"), declared)
        self.assertIn("main_a: menu: A.B: file in the window 1 (allowed 0), off the main thread 1 (allowed 0)", over)
        stale = c.check(results(False), {**BUDGETS, "timing_dependent": {"X.Y": "start-up delay"}})
        self.assertIn("timing_dependent has a reason for X.Y, which is not an entry point of this build", stale)

    def test_never_ran_is_judged_over_all_launches(self):
        def results(where):
            out = {}
            for s in c.SCENARIOS:
                window = {"name": "w", "entries": [], "called": {"A.B": 1} if s == where else {}}
                out[s] = {"format": c.perf.RESULT_FORMAT, "scenario": s, "pass": "count", "problems": [],
                          "inventory": {"A.B": "patch"}, "called_ever": ["A.B"] if s == where else [],
                          "windows": [window], "patch_classes": 0, "patch_classes_applied": 0, "patch_failures": []}
            return out

        never = "entry point A.B (patch) never ran and has no written reason"
        for where in c.SCENARIOS:
            self.assertNotIn(never, c.check(results(where), BUDGETS))
        self.assertIn(never, c.check(results(None), BUDGETS))

    def test_every_budgeted_window_is_in_its_launch(self):
        source = (c.perf.REPO / "tools/perf/Driver.cs").read_text(encoding="utf-8-sig").replace("\r\n", "\n")
        windows = c.json.loads(c.BUDGETS.read_text(encoding="utf-8"))["windows"]
        self.assertEqual(set(windows), set(c.SCENARIOS))
        self.assertFalse(set(windows["main_a"]) & set(windows["main_b"]))
        run = source[source.index("private static async Task Run()"):]
        a = run[run.index('if (_scenario == "main_a")\n        {'):run.index('else if (_scenario == "main_b")')]
        b = run[run.index('else if (_scenario == "main_b")'):run.index("foreach (string id")]
        calls = {"menu": 'Window("menu")', "ancient": "Ancient()", "map": "Map()", "map_lowhp": "MapLowHealth()",
                 "shop": "Shop()", "shop_item": "ShopItem()", "shop_buy": "ShopBuy()", "combat_idle": "CardReward()", "rewards": "CardReward()",
                 "combat_actions": "CardReward()", "card_reward": "CardReward()", "hover_relic": "CardReward()",
                 "hover_card": "CardReward()", "hover_mark": "RunPanel()", "run_panel": "RunPanel()",
                 "run_panel_open": "RunPanel()", "rest": "Rest()", "event": "Event()", "treasure": 'Window("treasure")',
                 "run_end": 'Window("run_end"'}
        for scenario, body in (("main_a", run[:run.index("await StartRun()")] + a), ("main_b", b)):
            for window in windows[scenario]:
                self.assertIn(calls[window.removesuffix("_off").removesuffix("_on")], body, (scenario, window))

    @unittest.skipUnless((c.perf.SIM / "data_sts2_windows_x86_64/sts2.dll").is_file(), "no staged game")
    def test_profiler_counter_targets_resolve(self):
        with c.perf.workspace() as directory:
            out = Path(directory)
            game = [f"-p:Sts2Path={c.perf.SIM}", f"-p:GameDir={c.perf.SIM}", "-p:InstallMod=false"]
            for project, to in (("SlayMyStats.csproj", "mod"), ("tools/perf_targets/PerfTargets.csproj", "targets")):
                built = subprocess.run(["dotnet", "build", str(c.perf.REPO / project), "-c", "Release", "-o", str(out / to),
                                        "-nologo", "-v", "q", "-nodeReuse:false", "-p:UseSharedCompilation=false", *game],
                                       capture_output=True, text=True, timeout=300)
                self.assertEqual(built.returncode, 0, built.stdout[-3000:])
            # 0Harmony is the game's own, so it is found the way the game finds it.
            ran = subprocess.run(["dotnet", str(out / "targets/PerfTargets.dll"), str(out / "mod/SlayMyStats.dll"),
                                  str(c.perf.SIM / "data_sts2_windows_x86_64")], capture_output=True, text=True, timeout=120,
                                 env={**os.environ, "DOTNET_JitMinOpts": "1", "DOTNET_TieredCompilation": "0",
                                      "DOTNET_ReadyToRun": "0", "DOTNET_TieredPGO": "0"})
            self.assertEqual(ran.returncode, 0, ran.stdout[-3000:] + ran.stderr[-3000:])


if __name__ == "__main__":
    unittest.main()
