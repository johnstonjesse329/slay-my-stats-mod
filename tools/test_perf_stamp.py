"""The release gate on the limit check: perf_stamp and what check_perf records; no game. usage: python tools/test_perf_stamp.py"""
import contextlib
import io
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import check_perf
import perf_stamp
import version


def git(*args):
    subprocess.run(["git", *args], check=True, capture_output=True)


class Repo(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.addCleanup(os.chdir, os.getcwd())
        os.chdir(self.dir)
        git("init", "--quiet")
        for k, v in (("user.name", "t"), ("user.email", "t@example.com")):
            git("config", k, v)
        for path, text in (("SlayMyStatsCode/A.cs", "1"), ("tools/perf_budgets.json", "{}"), ("tools/perf/run.py", "1"),
                           (version.MANIFEST, '{"version": "v0.0.1-test.1"}'), ("README.md", "1")):
            self.commit(path, text)

    def commit(self, path, text):
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        Path(path).write_text(text)
        git("add", "--", path)
        git("commit", "--quiet", "-m", path)

    def passed(self):
        perf_stamp.record(".", perf_stamp.key("."))


class Gate(Repo):
    def test_no_stamp_refuses_and_names_the_command(self):
        self.assertIn("python tools/check_perf.py", perf_stamp.refusal("."))

    def test_stamp_allows_and_survives_a_version_number_and_docs(self):
        self.passed()
        self.assertIsNone(perf_stamp.refusal("."))
        self.commit(version.MANIFEST, '{"version": "v0.0.1"}')
        self.commit("README.md", "2")
        self.assertIsNone(perf_stamp.refusal("."))

    def test_stamp_for_other_sources_tooling_or_budgets_refuses(self):
        for path, text in (("SlayMyStatsCode/A.cs", "2"), ("tools/perf_budgets.json", '{"a": 1}'),
                           ("tools/perf/run.py", "2"), (version.MANIFEST, '{"version": "v0.0.1-test.1", "x": 1}')):
            self.passed()
            self.assertIsNone(perf_stamp.refusal("."), path)
            self.commit(path, text)
            self.assertIn("Release refused", perf_stamp.refusal("."), path)

    def test_uncommitted_and_untracked_code_refuses(self):
        self.passed()
        Path("SlayMyStatsCode/New.cs").write_text("1")
        self.assertIn("uncommitted", perf_stamp.refusal("."))
        self.assertIsNone(perf_stamp.clean_key("."))
        os.remove("SlayMyStatsCode/New.cs")
        Path("SlayMyStatsCode/A.cs").write_text("2")
        self.assertIn("uncommitted", perf_stamp.refusal("."))

    def test_untracked_build_inputs_refuse_even_when_ignored(self):
        self.commit(".gitignore", "Directory.Build.props\n*.user\nProperties/\nobj/\n")
        self.passed()
        for path in ("Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", "global.json",
                     "NuGet.config", "SlayMyStats.csproj.user", "SlayMyStatsCode/Properties/Extra.cs"):
            Path(path).parent.mkdir(parents=True, exist_ok=True)
            Path(path).write_text("1")
            self.assertIn(path, perf_stamp.refusal(".") or "", path)
            os.remove(path)
        Path("obj").mkdir()
        Path("obj/Generated.cs").write_text("1")
        Path("obj/SlayMyStats.csproj.nuget.g.props").write_text("1")
        self.assertIsNone(perf_stamp.refusal("."))

    def test_refusal_exit_code_is_not_a_crash(self):
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(perf_stamp.main(["require"]), 3)

    def test_release_push_refuses_before_changing_anything(self):
        with self.assertRaises(SystemExit) as e:
            version.push("origin", "main", release=True)
        self.assertIn("Release refused", str(e.exception))
        self.assertEqual(Path(version.MANIFEST).read_text(), '{"version": "v0.0.1-test.1"}')


class Recording(Repo):
    def run_check(self, *args, code=0, during=lambda: None):
        def audit(*_):
            during()
            return code
        with mock.patch.object(check_perf, "audit", audit), mock.patch.object(check_perf.perf, "REPO", self.dir), \
                mock.patch.object(check_perf.perf, "workspace", lambda: contextlib.nullcontext(str(self.dir))), \
                mock.patch.object(check_perf, "BUDGETS", self.dir / "tools/perf_budgets.json"), \
                mock.patch.object(sys, "argv", ["check_perf.py", *args]), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(check_perf.main(), code)
        return perf_stamp.stamp(".", perf_stamp.key(".")).is_file()

    def test_full_pass_is_recorded(self):
        self.assertTrue(self.run_check())

    def test_failed_partial_planted_or_other_source_runs_are_not(self):
        self.assertFalse(self.run_check(code=1))
        baseline = [x for s in check_perf.SCENARIOS for x in ("--baseline", f"{s}=d")]
        for args in (["--plant", "file", *baseline], ["--reuse", "main_a=d"],
                     [x for s in check_perf.SCENARIOS for x in ("--reuse", f"{s}=d")],
                     ["--mod-ref", "HEAD"], ["--mod-source", "d"]):
            self.assertFalse(self.run_check(*args), args)

    def test_a_dirty_tree_or_an_edit_during_the_run_is_not(self):
        self.assertFalse(self.run_check(during=lambda: Path("SlayMyStatsCode/A.cs").write_text("9")))
        self.assertFalse(self.run_check())


if __name__ == "__main__":
    unittest.main()
