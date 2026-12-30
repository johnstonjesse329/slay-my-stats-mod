"""check_perf's verdicts on synthetic results; no game needed. usage: python tools/test_check_perf.py"""
import unittest

import check_perf as c

BUDGETS = {"transitions": [{}], "allow": [], "windows": {"main": [], "growth": []}, "windows_not_reached": {},
           "unpatched": {}, "not_reached": {}, "outside_windows": {}}
HITS = {
    "node": "main: map_on: MapAdvicePatch.Offer.lambda: search per frame 1 (allowed 0)",
    "file": "main: map_on: MapAdvicePatch.Offer.lambda: file per frame 1 (allowed 0)",
    "task": "main: map_on: MapAdvicePatch.Offer.lambda: file off the main thread 1 (allowed 0)",
    "entry": "entry point MapAdvicePatch.Postfix.lambda (delegate given to Control.add_Resized in MapAdvicePatch.Postfix)"
             " never ran and has no written reason",
    "click": "main: transition:before:map_on: AdviceButton.Add.lambda: file in the window 1 (allowed 0)",
}


class Verdicts(unittest.TestCase):
    def test_caught_and_missed(self):
        other = "main: shop_on: ShopAdvicePatch.Postfix: json per frame 1 (allowed 0)"
        for name, hit in HITS.items():
            self.assertTrue(c.plant_verdict(name, [other, hit], BUDGETS)[0], name)
            caught, line = c.plant_verdict(name, [other], BUDGETS)
            self.assertFalse(caught, name)
            self.assertIn("PLANT MISSED", line)
            self.assertFalse(c.plant_verdict(name, [], BUDGETS)[0], name)

    def test_click_needs_transition_budgets(self):
        self.assertFalse(c.plant_verdict("click", [HITS["click"]], {"transitions": []})[0])

    def test_seen_only_in_a_transition_is_outside_every_window(self):
        def result(scenario):
            window = {"name": "transition:x", "transition": True, "entries": [], "called": {"A.B": 1}}
            return {"format": c.perf.RESULT_FORMAT, "scenario": scenario, "pass": "count", "problems": [],
                    "inventory": {"A.B": "patch"}, "called_ever": ["A.B"], "windows": [window], "patch_classes": 0,
                    "patch_classes_applied": 0, "patch_failures": []}

        failures = c.check({s: result(s) for s in c.SCENARIOS}, BUDGETS)
        self.assertIn("entry point A.B ran only outside every window and has no written reason", failures)


if __name__ == "__main__":
    unittest.main()
