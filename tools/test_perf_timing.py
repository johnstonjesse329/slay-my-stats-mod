"""The timing comparison's table, load flag and launch order; no game needed. usage: python tools/test_perf_timing.py"""
import argparse
import json
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent / "perf"))
import timing as t  # noqa: E402


def result(us, frames=10, problems=()):
    entry = {"entry": "A.Tick", "calls": 20, "us_total": us, "bytes_total": 400}
    return {"seconds": 5, "problems": list(problems), "windows": [
        {"name": "map_on", "frames": frames, "entries": [entry, {**entry, "entry": "SmsPerf.Canary.Empty"}]},
        {"name": "transition:before:map_on", "transition": True, "frames": 0, "entries": [entry]}]}


def record(build, us, load=10.0, round_=1, **more):
    return {"scenario": "main_a", "pass": "cost", "build": build, "round": round_, "attempt": 1, "load": load,
            "flagged": t.flagged(load), "result": result(us), "error": None, **more}


class Load(unittest.TestCase):
    def test_percent_and_limit(self):
        self.assertEqual(t.load_percent((0, 0), (25, 100)), 75)
        self.assertFalse(t.flagged(50.0))
        self.assertTrue(t.flagged(50.1))

    def test_repeated_once_only_when_high(self):
        for loads, runs in (([10, 90], 1), ([90, 10], 2), ([90, 90, 10], 2)):
            left = list(loads)
            records = t.with_repeat(lambda: {"load": left.pop(0)})
            self.assertEqual(len(records), runs, loads)

    def test_chosen(self):
        high, low = record("old", 1, load=90), record("old", 2)
        self.assertIs(t.chosen([high, low]), low)
        failed = record("old", 3)
        failed["result"] = result(3, problems=["cap"])
        self.assertIs(t.chosen([high, failed]), high)
        self.assertIsNone(t.chosen([{"result": None}]))


class Table(unittest.TestCase):
    def rows(self, launches):
        return [line for line in t.table_lines(launches) if "A.Tick" in line or "Canary" in line]

    def test_per_frame_per_call_and_mean_of_rounds(self):
        rows = self.rows([record("old", 100), record("new", 50), record("old", 300, round_=2)])
        self.assertEqual(rows, [
            "| main_a | map_on | A.Tick | frame | 20.00 | 5.00 | 40.00 | 40.00 | 20 / 20 |  |",
            "| main_a | transition:before:map_on | A.Tick | call | 10.00 | 2.50 | 20.00 | 20.00 | 20 / 20 |  |"])

    def test_missing_build_and_high_load(self):
        row = self.rows([record("new", 50, load=80)])[0]
        self.assertIn("| - | 5.00 | - | 40.00 | - / 20 | high load |", row)

    def test_repeat_replaces_high_attempt(self):
        row = self.rows([record("old", 1000, load=90), record("old", 100, attempt=2)])[0]
        self.assertIn("| 10.00 |", row)
        self.assertNotIn("high load", row)


class Plan(unittest.TestCase):
    def test_order_and_reuse(self):
        launches = t.plan({("new", "main_a"): {}}, 2)
        self.assertEqual([(w, b) for s, w, b, _ in launches if s == "main_a"],
                         [("count", "old"), ("cost", "old"), ("cost", "new"), ("cost", "old"), ("cost", "new")])
        self.assertEqual(len(t.plan({}, 1)), 12)


class Measure(unittest.TestCase):
    """The whole sitting with the game, git and dotnet stood in for: one failed launch loses only itself."""

    def test_writes_outputs_and_goes_on_after_a_failure(self):
        def run(name, game, which, scenario, entries=None):
            if name == "timing-cost-new-main_a":
                raise SystemExit("could not pin the game to one core")
            self.assertEqual(entries, ["A.Tick"] if which == "cost" else None)
            return result(100)

        with tempfile.TemporaryDirectory() as folder, mock.patch.multiple(
                t.perf, setup_game=mock.DEFAULT, export=mock.DEFAULT, build=mock.DEFAULT, install=mock.DEFAULT,
                digest=mock.DEFAULT, game_pids=mock.Mock(return_value=set()), run=run), mock.patch("builtins.print"), \
                mock.patch.object(t, "load_percent", return_value=10.0):  # this machine's load is not the test's
            out = Path(folder) / "out"
            code = t.measure(argparse.Namespace(out=out, rounds=1), {}, {"old": "a" * 40, "new": "b" * 40}, Path(folder))
            self.assertEqual(code, 1)
            self.assertEqual(len(list((out / "raw").iterdir())), 11)
            self.assertEqual(len(json.loads((out / "launches.json").read_text())), 12)
            table = (out / "table.md").read_text()
            self.assertIn("could not pin", table)
            self.assertIn("| growth | map_on | A.Tick | frame | 10.00 | 10.00 |", table)


if __name__ == "__main__":
    unittest.main()
