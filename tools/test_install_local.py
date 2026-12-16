"""python -m unittest discover tools -p test_install_local.py"""
import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import check_game_log
import install_local as il

HEAD, OLD = "a" * 40, "b" * 40


def fake_git(tags=None, gamma=HEAD, ancestor=True, version="v0.0.9-test.1"):
    """A git stand-in answering the few commands install_local asks."""
    def git(*args):
        if args[:1] == ("rev-parse",):
            return 0, HEAD + "\n"
        if args[:1] == ("show",):
            return 0, json.dumps({"version": version})
        if args[:2] == ("ls-remote", "--tags"):
            return 0, "".join(f"{sha}\t{ref}\n" for ref, sha in (tags or {}).items() if ref in args)
        if args[:1] == ("ls-remote",):
            return 0, f"{gamma}\t{args[2]}\n" if gamma else ""
        if args[:1] == ("fetch",):
            return 0, ""
        if args[:2] == ("merge-base", "--is-ancestor"):
            return (0 if ancestor else 1), ""
        raise AssertionError(args)
    return git


class PushDecision(unittest.TestCase):
    tag = "refs/tags/v0.0.9-test.1"

    def test_skip_when_head_is_the_pushed_version_commit(self):
        with mock.patch.object(il, "git", fake_git({self.tag: HEAD})):
            self.assertTrue(il.head_is_pushed("origin", "gamma")[0])

    def test_annotated_tag_is_peeled(self):
        with mock.patch.object(il, "git", fake_git({self.tag: OLD, self.tag + "^{}": HEAD})):
            self.assertTrue(il.head_is_pushed("origin", "gamma")[0])

    def test_push_when_tag_missing_or_elsewhere_or_gamma_lacks_head(self):
        for kw in ({"tags": {}}, {"tags": {self.tag: OLD}},
                   {"tags": {self.tag: HEAD}, "gamma": OLD, "ancestor": False},
                   {"tags": {self.tag: HEAD}, "gamma": ""}):
            with mock.patch.object(il, "git", fake_git(**kw)):
                self.assertFalse(il.head_is_pushed("origin", "gamma")[0], kw)

    def test_gamma_ahead_of_head_still_skips(self):
        with mock.patch.object(il, "git", fake_git({self.tag: HEAD}, gamma=OLD, ancestor=True)):
            self.assertTrue(il.head_is_pushed("origin", "gamma")[0])

    def test_push_checks_the_remote_tag_afterwards_and_does_not_bump_twice(self):
        calls = []
        with mock.patch.object(il, "run_cmd", lambda cmd, **kw: (calls.append(cmd), (0, ""))[1]):
            with mock.patch.object(il, "git", fake_git({self.tag: HEAD})):
                self.assertEqual(il.push_version("origin", "gamma"), "v0.0.9-test.1")
            self.assertEqual(len(calls), 1)  # one version.py push, no second run
            with mock.patch.object(il, "git", fake_git({})):
                with self.assertRaises(il.Fail):
                    il.push_version("origin", "gamma")
            with mock.patch.object(il, "git", fake_git({self.tag: OLD})), \
                    mock.patch.object(il.versiontool, "unchanged_since", lambda a, b: False):
                with self.assertRaises(il.Fail):
                    il.push_version("origin", "gamma")


class Transaction(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(__import__("shutil").rmtree, self.tmp, True)
        self.staged, self.mods, self.backups = self.tmp / "staged", self.tmp / "game" / "mods" / "SlayMyStats", self.tmp / "bk"
        self.put(self.staged, "SlayMyStats.dll", "new dll")
        self.put(self.staged, "SlayMyStats.json", '{"version": "v2"}')
        self.put(self.staged, "THIRD_PARTY_NOTICES.md", "notices")
        self.put(self.staged, "SlayMyStats.config.json", "staged default config")
        self.put(self.staged, "botnet/fool/graph.json", "g2")
        self.put(self.staged, "botnet/vocab/vocab.json", "v2")
        self.logs = []

    def put(self, base, rel, text):
        p = base / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text)

    def installed(self):
        self.put(self.mods, "SlayMyStats.dll", "old dll")
        self.put(self.mods, "SlayMyStats.json", '{"version": "v1"}')
        self.put(self.mods, "botnet/fool/graph.json", "g1")
        self.put(self.mods, "botnet/stale/old.bin", "stale")
        self.put(self.mods, "SlayMyStats.config.json", "player config")
        self.put(self.mods, "SlayMyStats.config.json.bak-x", "bak")
        self.put(self.mods, "advice.json", "advice")

    def go(self, **kw):
        return il.transact(self.staged, self.mods, self.backups, log=self.logs.append, **kw)

    def test_happy_path(self):
        self.installed()
        md5 = self.go()
        self.assertEqual(md5, il.md5_file(self.staged / "SlayMyStats.dll"))
        self.assertEqual(il.entries(self.mods), il.entries(self.staged) | {})  # same managed files
        self.assertFalse((self.mods / "botnet/stale").exists())  # stale botnet file is gone
        self.assertEqual((self.mods / "SlayMyStats.config.json").read_text(), "player config")
        self.assertEqual((self.mods / "advice.json").read_text(), "advice")
        self.assertTrue((self.mods / "SlayMyStats.config.json.bak-x").exists())
        old = self.backups / "v1"
        self.assertEqual((old / "files/SlayMyStats.dll").read_text(), "old dll")
        self.assertEqual((old / "files/botnet/stale/old.bin").read_text(), "stale")
        self.assertEqual(json.loads((old / "snapshot.json").read_text())["absent"], ["THIRD_PARTY_NOTICES.md"])
        self.assertEqual([p.name for p in self.mods.iterdir() if p.name.startswith(".")], [])

    def test_first_install_records_absent(self):
        self.go()
        snap = json.loads((self.backups / "none" / "snapshot.json").read_text())
        self.assertEqual(sorted(snap["absent"]), sorted(il.MANAGED))
        self.assertTrue((self.mods / "SlayMyStats.dll").exists())

    def test_existing_backup_with_other_content_is_kept_and_a_stamped_one_added(self):
        self.installed()
        self.put(self.backups, "v1/snapshot.json", "{}")
        self.go()
        names = sorted(p.name for p in self.backups.iterdir())
        self.assertEqual(names[0], "v1")
        self.assertEqual(len(names), 2)
        self.assertTrue(names[1].startswith("v1-"))
        self.assertEqual((self.backups / "v1/snapshot.json").read_text(), "{}")

    def test_verify_failure_restores_everything_including_absent(self):
        self.installed()
        before = il.entries(self.mods)
        real = il.copy_managed

        def corrupt(staged, mods):
            real(staged, mods)
            (mods / "botnet/fool/graph.json").write_text("bit rot")
        with mock.patch.object(il, "copy_managed", corrupt):
            with self.assertRaises(il.Fail) as cm:
                self.go()
        self.assertIn("restored", cm.exception.args[1])
        self.assertEqual(il.entries(self.mods), before)
        self.assertFalse((self.mods / "THIRD_PARTY_NOTICES.md").exists())  # was absent, removed again
        self.assertEqual((self.mods / "SlayMyStats.config.json").read_text(), "player config")

    def test_copy_error_on_first_install_removes_what_was_added(self):
        def boom(staged, mods):
            (mods).mkdir(parents=True)
            (mods / "SlayMyStats.dll").write_text("half")
            raise OSError("disk full")
        with mock.patch.object(il, "copy_managed", boom):
            with self.assertRaises(il.Fail):
                self.go()
        self.assertEqual(il.entries(self.mods), {})

    def test_game_started_before_copy_changes_nothing(self):
        self.installed()
        before = il.entries(self.mods)

        def running():
            raise il.Fail("game started", "nothing changed")
        with self.assertRaises(il.Fail):
            self.go(recheck=running)
        self.assertEqual(il.entries(self.mods), before)

    def test_staged_lacking_a_managed_file_changes_nothing(self):
        self.installed()
        (self.staged / "SlayMyStats.dll").unlink()
        with self.assertRaises(il.Fail):
            self.go()
        self.assertFalse(self.backups.exists())

    def test_failed_snapshot_leaves_no_partial_and_a_rerun_works(self):
        self.installed()
        real = il.shutil.copytree

        def boom(*a, **k):
            raise OSError("locked")
        with mock.patch.object(il.shutil, "copytree", boom):
            with self.assertRaises(il.Fail) as cm:
                self.go()
        self.assertIn("nothing changed", cm.exception.args[1])
        self.assertEqual([p.name for p in self.backups.iterdir()], [])
        self.go()  # the rerun is not blocked
        self.assertEqual(il.entries(self.mods), il.entries(self.staged))

    def test_locked_file_restores_what_it_can_and_reports_incomplete(self):
        self.installed()
        real_replace = il.os.replace

        def replace(src, dst, *a):
            if Path(dst).name == "SlayMyStats.json":
                raise PermissionError("locked")
            return real_replace(src, dst, *a)
        with mock.patch.object(il.os, "replace", replace):
            with self.assertRaises(il.Fail) as cm:
                self.go()
        self.assertIn("restore incomplete", cm.exception.args[0])
        self.assertIn("snapshot", cm.exception.args[1])
        # everything else was put back, and no temp files are left
        self.assertEqual((self.mods / "SlayMyStats.dll").read_text(), "old dll")
        self.assertEqual((self.mods / "botnet/stale/old.bin").read_text(), "stale")
        self.assertEqual([p.name for p in self.mods.iterdir() if p.name.startswith(".")], [])

    def test_ctrl_c_during_copy_restores_then_reraises(self):
        self.installed()
        before = il.entries(self.mods)
        real = il.copy_managed

        def interrupt(staged, mods):
            real(staged, mods)
            raise KeyboardInterrupt
        with mock.patch.object(il, "copy_managed", interrupt):
            with self.assertRaises(KeyboardInterrupt):
                self.go()
        self.assertEqual(il.entries(self.mods), before)

    def test_copy_failure_removes_its_temp_files(self):
        self.installed()
        real = il.shutil.copytree

        def boom(src, dst, *a, **k):
            real(src, dst, *a, **k)
            raise OSError("late")
        with mock.patch.object(il.shutil, "copytree", boom):
            with self.assertRaises(il.Fail):
                self.go()
        self.assertEqual([p.name for p in self.mods.iterdir() if p.name.startswith(".")], [])

    def test_lock_refuses_a_second_holder(self):
        with il.Lock(self.tmp / "g1"):
            with self.assertRaises(il.Fail):
                with il.Lock(self.tmp / "g1"):
                    pass
        with il.Lock(self.tmp / "g1"):  # released
            pass


class DirtyTree(unittest.TestCase):
    def status(self, text):
        return mock.patch.object(il, "git", lambda *a: (0, text))

    def test_shipped_paths_listed_untracked_included(self):
        out = " M SlayMyStatsCode/Ruler.cs\n?? SlayMyStatsCode/New.cs\n M README.md\n?? tools/x.py\nR  a.cs -> b.cs\n"
        with self.status(out):
            self.assertEqual(il.uncommitted_shipped(), ["SlayMyStatsCode/Ruler.cs", "SlayMyStatsCode/New.cs", "b.cs"])

    def test_own_state_folder_is_not_dirty_but_changed_source_is(self):
        with self.status("?? .install/last.json\n"):
            self.assertEqual(il.uncommitted_shipped(), [])
        with self.status("?? .install/last.json\n M SlayMyStatsCode/Ruler.cs\n"):
            self.assertEqual(il.uncommitted_shipped(), ["SlayMyStatsCode/Ruler.cs"])

    def test_clean_or_unshipped_only_passes_and_dirty_stops_before_step_2(self):
        with self.status(" M README.md\n?? tools/x.py\n"):
            self.assertEqual(il.uncommitted_shipped(), [])
        with mock.patch.object(il, "game_running", lambda: False), self.status("?? SlayMyStatsCode/New.cs\n"), \
                mock.patch.object(il, "head_is_pushed", side_effect=AssertionError("reached step 2")):
            self.assertEqual(il.main(["--game-dir", "x", "--backup-root", "y"]), 1)


class Install(unittest.TestCase):
    def test_game_running_refuses_before_anything(self):
        args = il.argparse.Namespace(game_dir="x", backup_root="y", remote="origin", branch="gamma", dry_run=False)
        with mock.patch.object(il, "game_running", lambda: True), \
                mock.patch.object(il, "run_cmd", side_effect=AssertionError("ran a command")):
            self.assertEqual(il.main(["--game-dir", "x", "--backup-root", "y"]), 1)

    def test_tasklist_parse(self):
        with mock.patch.object(il, "run_cmd", lambda *a, **k: (0, '"SlayTheSpire2.exe","12","Console"\n')):
            self.assertTrue(il.game_running())
        with mock.patch.object(il, "run_cmd", lambda *a, **k: (0, "INFO: No tasks are running.\n")):
            self.assertFalse(il.game_running())


class SessionStart(unittest.TestCase):
    def test_timestamp_line_and_cutoff(self):
        lines = ["x", "Timestamp: 12/14/2026 19:18:10", "y"]
        self.assertEqual(str(check_game_log.session_start(lines)), "2026-12-14 19:18:10")
        self.assertIsNone(check_game_log.session_start(["nothing"]))
        a = check_game_log.local_naive("2026-12-14T10:00:00Z")
        b = check_game_log.local_naive("2026-12-14T10:00:00+00:00")
        self.assertEqual(a, b)
        self.assertEqual(check_game_log.local_naive("2026-12-14T10:00:00"), a)


if __name__ == "__main__":
    unittest.main()
