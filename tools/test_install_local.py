"""python -m unittest discover tools -p test_install_local.py"""
import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import check_game_log
import install_local as il

HEAD, OLD = "a" * 40, "b" * 40


class NoLock:
    def __enter__(self):
        return self

    def __exit__(self, *exc):
        pass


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
            # same mod is no excuse: the tag must name this very commit
            with mock.patch.object(il, "git", fake_git({self.tag: OLD})), \
                    mock.patch.object(il.versiontool, "unchanged_since", lambda a, b: True):
                with self.assertRaises(il.Fail):
                    il.push_version("origin", "gamma")

    def test_guard_refuses_a_tag_at_another_commit_and_passes_at_head(self):
        with mock.patch.object(il, "git", fake_git({self.tag: HEAD})):
            il.require_tag_at_head("origin", "v0.0.9-test.1")
        for tags in ({self.tag: OLD}, {}):
            with mock.patch.object(il, "git", fake_git(tags)):
                with self.assertRaises(il.Fail) as ctx:
                    il.require_tag_at_head("origin", "v0.0.9-test.1")
                self.assertIn("share a version name", str(ctx.exception))

    def test_guard_refuses_a_local_tag_at_another_commit(self):
        def git(*args):
            if args[:2] == ("rev-parse", "refs/tags/v0.0.9-test.1^{commit}"):
                return 0, OLD + "\n"
            return fake_git({self.tag: HEAD})(*args)
        with mock.patch.object(il, "git", git):
            with self.assertRaises(il.Fail):
                il.require_tag_at_head("origin", "v0.0.9-test.1")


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
                mock.patch.object(il, "InstallLock", NoLock), mock.patch.object(il, "release_gate", lambda dry_run=False: None), \
                mock.patch.object(il, "head_is_pushed", side_effect=AssertionError("reached step 2")):
            self.assertEqual(il.main(["--game-dir", "x", "--backup-root", "y"]), 1)


class Install(unittest.TestCase):
    def test_game_running_refuses_before_anything(self):
        args = il.argparse.Namespace(game_dir="x", backup_root="y", remote="origin", branch="gamma", dry_run=False)
        with mock.patch.object(il, "game_running", lambda: True), \
                mock.patch.object(il, "InstallLock", NoLock), mock.patch.object(il, "release_gate", lambda dry_run=False: None), \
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


GIT_ENV = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}


class ReleaseGate(unittest.TestCase):
    """The release gate and the install lock against a throwaway repo (real git, no game folder, no network)."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp())
        self.addCleanup(__import__("shutil").rmtree, self.tmp, True)
        self.repo = self.tmp / "repo"
        self.repo.mkdir()
        env = mock.patch.dict(os.environ, GIT_ENV)
        env.start()
        self.addCleanup(env.stop)
        self.sh("git", "init", "-q", "-b", "main")
        self.commit("base", {"SlayMyStats.json": '{"version": "v0.0.1"}', "a.cs": "a"})
        for name, val in (("ROOT", self.repo), ("ADHOC_LOG", self.repo / ".install" / "adhoc.log")):
            p = mock.patch.object(il, name, val)
            p.start()
            self.addCleanup(p.stop)
        self.cd = self.repo / ".git"
        self.tip = self.sh("git", "rev-parse", "HEAD")

    def sh(self, *args):
        p = subprocess.run(args, cwd=self.repo, capture_output=True, text=True)
        self.assertEqual(p.returncode, 0, p.stderr)
        return p.stdout.strip()

    def commit(self, msg, files):
        for name, text in files.items():
            (self.repo / name).write_text(text)
        self.sh("git", "add", "-A")
        self.sh("git", "commit", "-qm", msg)
        return self.sh("git", "rev-parse", "HEAD")

    def queue(self, tip=None, state="active", **extra):
        c = {"id": "20261215-1", "base": self.tip, "tip": tip or self.tip, "members": {"x": self.tip}, "bounced": {},
             "state": state, "invalid_reason": "", "approved": None, "built_at": "t"}
        (self.cd / il.QUEUE_FILE).write_text(json.dumps({"version": 1, "entries": {}, "candidate": {**c, **extra},
                                                         "history": []}), "utf-8")

    def state(self):
        return json.loads((self.cd / il.QUEUE_FILE).read_text("utf-8"))

    def test_head_equal_to_the_active_tip_passes(self):
        self.queue()
        self.assertEqual(il.release_gate()["id"], "20261215-1")

    def test_a_file_with_both_keys_uses_the_later_built_one_and_keeps_the_other(self):
        for newer, older in (("candidate", "release"), ("release", "candidate")):
            with self.subTest(newer=newer):
                self.queue(built_at="2026-01-02")
                data = self.state()
                c = data.pop("candidate")
                stale = {**c, "id": "20260101-1", "tip": "c" * 40, "built_at": "2026-01-01"}
                data.update({newer: c, older: stale})
                (self.cd / il.QUEUE_FILE).write_text(json.dumps(data), "utf-8")
                got = il.release_gate()
                self.assertEqual(got["id"], "20261215-1")
                self.assertIn("recorded: release", il.record_gamma(got))
                after = self.state()
                self.assertNotIn("release", after)
                self.assertIn("gamma_deployed_at", after["candidate"])
                self.assertEqual(after["history"], [stale])

    def test_a_null_release_key_does_not_hide_the_candidate(self):
        self.queue()
        (self.cd / il.QUEUE_FILE).write_text(json.dumps({**self.state(), "release": None}), "utf-8")
        self.assertEqual(il.release_gate()["id"], "20261215-1")

    def test_refuses_without_a_release_or_a_queue_file(self):
        with self.assertRaisesRegex(il.Fail, "release.py ready"):
            il.release_gate()
        self.queue(state="invalid", invalid_reason="x was dropped")
        with self.assertRaisesRegex(il.Fail, "invalid.*x was dropped"):
            il.release_gate()

    def test_refuses_another_head_naming_ready_and_train(self):
        self.queue()
        self.commit("feature", {"a.cs": "b"})
        with self.assertRaises(il.Fail) as cm:
            il.release_gate()
        self.assertIn("release.py ready", cm.exception.args[0])
        self.assertIn("release.py merge", cm.exception.args[0])
        self.assertIn("nothing pushed", cm.exception.args[1])

    def test_a_version_commit_on_top_of_the_tip_passes_but_other_changes_do_not(self):
        self.queue()
        self.commit("Version v0.0.2-test.1", {"SlayMyStats.json": '{"version": "v0.0.2-test.1"}'})
        self.assertTrue(il.release_gate())
        self.commit("Version v0.0.2-test.2", {"a.cs": "sneaked in", "SlayMyStats.json": '{"version": "v0.0.2-test.2"}'})
        with self.assertRaises(il.Fail):
            il.release_gate()

    def test_adhoc_hatch_skips_with_a_warning_and_a_log_line(self):
        self.queue()
        self.commit("feature", {"a.cs": "b"})
        with mock.patch.dict(os.environ, {"SHIP_ALLOW_ADHOC": "1"}), mock.patch("builtins.print") as pr:
            self.assertIsNone(il.release_gate())
        self.assertIn("WARNING", pr.call_args[0][0])
        self.assertIn("SHIP_ALLOW_ADHOC", il.ADHOC_LOG.read_text())

    def test_refusal_pushes_nothing_and_touches_nothing(self):
        self.queue()
        self.commit("feature", {"a.cs": "b"})
        calls = []
        with mock.patch.object(il, "game_running", side_effect=AssertionError("reached step 1")), \
                mock.patch.object(il, "push_version", side_effect=AssertionError("pushed")), \
                mock.patch.object(il, "transact", side_effect=AssertionError("installed")):
            self.assertEqual(il.main(["--game-dir", str(self.tmp / "g"), "--backup-root", str(self.tmp / "b")]), 1)
        self.assertFalse((self.tmp / "g").exists())
        self.assertEqual(list(self.cd.glob("install-local.holder")), [])   # the lock was released

    def test_dry_run_reports_the_verdict_and_changes_nothing(self):
        self.queue()
        self.commit("feature", {"a.cs": "b"})
        with mock.patch("builtins.print") as pr:
            self.assertEqual(il.main(["--dry-run"]), 0)
        self.assertTrue(any("WOULD REFUSE" in str(c.args[0]) for c in pr.call_args_list))
        self.assertFalse((self.cd / il.INSTALL_HOLDER).exists())

    def test_second_install_refuses_and_names_the_holder(self):
        with il.InstallLock():
            holder = (self.cd / il.INSTALL_HOLDER).read_text()
            self.assertIn(f"pid {os.getpid()}", holder)
            self.assertIn(self.sh("git", "rev-parse", "HEAD")[:10], holder)
            with self.assertRaises(il.Fail) as cm:
                with il.InstallLock():
                    pass
            self.assertIn(f"pid {os.getpid()}", cm.exception.args[0])
        with il.InstallLock():   # released
            pass

    def run_install(self, rc_or_fail, before_copy=None):
        """install() with the steps stubbed: returns its exit code; rc_or_fail is what the transaction does.
        before_copy runs where transact would take its backup, then transact's recheck hook runs."""
        staged = self.tmp / "staged"
        staged.mkdir(exist_ok=True)
        (staged / "SlayMyStats.json").write_text('{"version": "v0.0.1"}')
        stack = __import__("contextlib").ExitStack()
        self.addCleanup(stack.close)
        for name, rv in (("game_running", False), ("uncommitted_shipped", []), ("head_is_pushed", (True, "pushed")),
                         ("require_tag_at_head", None), ("check_step", None)):
            stack.enter_context(mock.patch.object(il, name, lambda *a, _rv=rv, **k: _rv))
        stack.enter_context(mock.patch.object(il, "STAGED", staged))
        stack.enter_context(mock.patch.object(il, "LAST", self.repo / ".install" / "last.json"))

        def transact(staged, mods, backup_root, recheck=None, **k):
            if before_copy:
                before_copy()
                recheck()
            if isinstance(rc_or_fail, BaseException):
                raise rc_or_fail
            return "md5"
        stack.enter_context(mock.patch.object(il, "transact", transact))
        try:
            return il.main(["--game-dir", str(self.tmp / "g"), "--backup-root", str(self.tmp / "b")])
        finally:
            stack.close()

    def test_a_verified_install_records_gamma_in_the_queue(self):
        self.queue(approved=None)
        self.assertEqual(self.run_install(None), 0)
        c = self.state()["candidate"]
        self.assertRegex(c["gamma_deployed_at"], r"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$")
        self.assertEqual((c["state"], c["tip"], c["id"]), ("active", self.tip, "20261215-1"))
        self.assertEqual([p.name for p in self.cd.glob("release-queue.json.*")], [])

    def test_a_failed_or_interrupted_install_records_nothing(self):
        for err in (il.Fail("verify failed", "restored"), KeyboardInterrupt()):
            self.queue()
            with self.subTest(type(err).__name__):
                try:
                    rc = self.run_install(err)
                except KeyboardInterrupt:
                    rc = "interrupted"
                self.assertIn(rc, (1, "interrupted"))
                self.assertNotIn("gamma_deployed_at", self.state()["candidate"])
                self.assertFalse((self.cd / il.INSTALL_HOLDER).exists())

    def test_the_release_changing_during_the_install_is_not_recorded(self):
        self.queue()
        cand = il.release_gate()
        self.queue(state="invalid", invalid_reason="b was dropped")
        self.assertIn("not recorded", il.record_gamma(cand))
        self.assertNotIn("gamma_deployed_at", self.state()["candidate"])

    def test_a_release_invalidated_before_the_copy_is_not_installed(self):
        self.queue()
        copied = []
        rc = self.run_install(None, before_copy=lambda: self.queue(state="invalid", invalid_reason="a was held"))
        # the stub's md5 return is the copy: it must not be reached
        self.assertEqual(rc, 1)
        self.assertFalse((self.repo / ".install" / "last.json").exists())
        self.assertNotIn("gamma_deployed_at", self.state()["candidate"])

    def test_a_replaced_release_is_not_installed_either(self):
        self.queue()
        rc = self.run_install(None, before_copy=lambda: self.queue(tip="c" * 40))
        self.assertEqual(rc, 1)
        self.assertFalse((self.repo / ".install" / "last.json").exists())

    def test_an_unchanged_release_still_installs(self):
        self.queue()
        self.assertEqual(self.run_install(None, before_copy=lambda: None), 0)


RACER = """
import sys, time
from pathlib import Path
sys.path.insert(0, sys.argv[1])
import install_local as il
lock, counter, start = Path(sys.argv[2]), Path(sys.argv[3]), float(sys.argv[4])
while time.time() < start:
    pass
for _ in range(5):
    with il.FileLock(lock):
        n = int(counter.read_text() or 0)
        time.sleep(0.01)
        counter.write_text(str(n + 1))
"""


class LockRace(unittest.TestCase):
    def test_two_processes_racing_on_a_fresh_lock_path_both_get_in_turn(self):
        import sys
        import time
        tmp = Path(tempfile.mkdtemp())
        self.addCleanup(__import__("shutil").rmtree, tmp, True)
        counter = tmp / "counter"
        counter.write_text("0")
        start = time.time() + 1.5
        procs = [subprocess.Popen([sys.executable, "-c", RACER, str(Path(il.__file__).parent), str(tmp / "fresh" / "q.lock"),
                                   str(counter), str(start)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
                 for _ in range(3)]
        outs = [p.communicate(timeout=120)[0] for p in procs]
        self.assertEqual([p.returncode for p in procs], [0, 0, 0], outs)
        self.assertEqual(counter.read_text(), "15")   # no lost update: the lock held every time


if __name__ == "__main__":
    unittest.main()
