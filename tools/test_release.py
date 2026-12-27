"""tools/release.py (ready queue, merge onto gamma, ship gate) against throwaway git repos with a bare origin.

    python -m unittest tools.test_release      (or: python tools/test_release.py)

No network, no AWS. The throwaway repo has tools/ship.py, so release.py treats it as the site repo.
"""
import io
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

TOOLS = Path(__file__).resolve().parent
sys.path.insert(0, str(TOOLS))
import release  # noqa: E402

GIT_ENV = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@t"}


def sh(cwd, *args):
    p = subprocess.run(args, cwd=cwd, capture_output=True, text=True, env={**os.environ, **GIT_ENV})
    assert p.returncode == 0, f"{args}: {p.stderr}"
    return p.stdout.strip()


class Env(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        t = self.root = Path(self.tmp.name)
        p = mock.patch.dict(os.environ, GIT_ENV)
        p.start()
        self.addCleanup(p.stop)
        self.origin, self.work = t / "origin.git", t / "work"
        sh(t, "git", "init", "-q", "--bare", "-b", "main", str(self.origin))
        sh(t, "git", "clone", "-q", str(self.origin), str(self.work))
        sh(self.work, "git", "checkout", "-q", "-b", "main")
        (self.work / "tools").mkdir()
        (self.work / "tools" / "ship.py").write_text("")
        self.write("shared.txt", "line1\nline2\nline3\n")
        self.write("ok.py", "x = 1\n")
        self.commit("base")
        sh(self.work, "git", "push", "-q", "origin", "main")
        sh(self.work, "git", "branch", "gamma")
        sh(self.work, "git", "push", "-q", "origin", "gamma")
        self.say = io.StringIO()

    def out(self):
        return self.say.getvalue()

    def write(self, name, text, repo=None):
        f = Path(repo or self.work) / name
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(text)

    def commit(self, msg):
        sh(self.work, "git", "add", "-A")
        sh(self.work, "git", "commit", "-qm", msg)
        return sh(self.work, "git", "rev-parse", "HEAD")

    def branch(self, name, files, frm="origin/main", push=True):
        """A branch cut from `frm` with one commit per (file, text); pushed unless push=False."""
        sh(self.work, "git", "fetch", "-q", "origin")
        sh(self.work, "git", "checkout", "-q", "-B", name, frm)
        for f, text in files.items():
            self.write(f, text)
            self.commit(f"{name}: {f}")
        if push:
            sh(self.work, "git", "push", "-q", "-f", "origin", name)
        return sh(self.work, "git", "rev-parse", "HEAD")

    def ready(self, name, **kw):
        return release.cmd_ready(self.work, name, "summary " + name, kw.pop("with_", []), say=self.sayfn, **kw)

    def sayfn(self, msg=""):
        self.say.write(str(msg) + "\n")

    def merge(self):
        wt = self.root / "release-wt"
        rc = release.cmd_merge(self.work, wt, say=self.sayfn)
        return rc, wt

    def state(self):
        return release.read_state(self.work)

    def rel(self):
        return self.state()["release"]


class Ready(Env):
    def test_refuses_unpushed(self):
        self.branch("feat", {"f.txt": "f"}, push=False)
        with self.assertRaisesRegex(release.Refused, "not pushed"):
            self.ready("feat")
        self.assertEqual(self.state()["entries"], {})

    def test_pins_pushed_sha_and_rerun_updates_it(self):
        sha = self.branch("feat", {"f.txt": "f"})
        self.ready("feat")
        self.assertEqual(self.state()["entries"]["feat"]["sha"], sha)
        sha2 = self.branch("feat", {"f.txt": "f", "g.txt": "g"})
        self.ready("feat")
        self.assertEqual(self.state()["entries"]["feat"]["sha"], sha2)

    def test_refuses_a_branch_built_on_another_queued_branch_and_accepts_with(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.branch("b", {"b.txt": "b"}, frm="origin/a")
        with self.assertRaisesRegex(release.Refused, "--with a"):
            self.ready("b")
        self.ready("b", with_=["a"])
        e = self.state()["entries"]
        self.assertEqual(e["b"]["with"], ["a"])
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(set(self.rel()["members"]), {"a", "b"})

    def test_refuses_a_branch_containing_a_gamma_merge(self):
        self.branch("old", {"old.txt": "o"})
        sh(self.work, "git", "checkout", "-q", "-B", "gamma", "origin/gamma")
        sh(self.work, "git", "merge", "-q", "--no-ff", "-m", "Merge old into gamma", "origin/old")
        sh(self.work, "git", "push", "-q", "origin", "gamma")
        self.branch("fromgamma", {"new.txt": "n"}, frm="origin/gamma")
        with self.assertRaisesRegex(release.Refused, "gamma|merge"):
            self.ready("fromgamma")

    def test_refuses_a_branch_that_merged_another_branch(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("c", {"c.txt": "c"})
        sh(self.work, "git", "merge", "-q", "--no-ff", "-m", "Merge a", "origin/a")
        sh(self.work, "git", "push", "-q", "-f", "origin", "c")
        with self.assertRaisesRegex(release.Refused, "merge"):
            self.ready("c")

    def combined(self, with_merge="a"):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.branch("combo", {"c.txt": "c"})
        sh(self.work, "git", "merge", "-q", "--no-ff", "-m", "Merge " + with_merge, "origin/" + with_merge)
        sh(self.work, "git", "push", "-q", "-f", "origin", "combo")

    def test_a_merge_of_a_declared_partner_is_accepted_and_the_group_merges(self):
        self.combined("a")
        self.ready("a")
        self.ready("b")
        self.ready("combo", with_=["a", "b"])
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(set(self.rel()["members"]), {"a", "b", "combo"})
        self.assertTrue((wt / "a.txt").exists() and (wt / "b.txt").exists() and (wt / "c.txt").exists())

    def test_a_merge_of_an_undeclared_branch_is_still_refused(self):
        self.combined("a")
        self.ready("b")
        with self.assertRaisesRegex(release.Refused, "merge"):
            self.ready("combo", with_=["b"])

    def test_a_group_where_one_member_contains_the_others_merges_cleanly(self):
        self.combined("a")
        self.ready("combo", with_=["a"])
        self.ready("a", with_=["combo"])
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(set(self.rel()["members"]), {"a", "combo"})
        self.assertEqual(self.rel()["bounced"], {})

    def test_a_merge_of_main_is_fine(self):
        self.branch("feat", {"f.txt": "f"})
        sh(self.work, "git", "checkout", "-q", "main")
        self.write("later.txt", "l")
        self.commit("main moves")
        sh(self.work, "git", "push", "-q", "origin", "main")
        sh(self.work, "git", "checkout", "-q", "feat")
        sh(self.work, "git", "merge", "-q", "--no-ff", "-m", "Merge main", "origin/main")
        sh(self.work, "git", "push", "-q", "origin", "feat")
        self.ready("feat")

    def test_refuses_a_branch_with_no_new_commits(self):
        sh(self.work, "git", "push", "-q", "origin", "main:refs/heads/empty")
        with self.assertRaisesRegex(release.Refused, "nothing to release"):
            self.ready("empty")

    def test_a_held_entry_needs_requeue(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        with self.assertRaisesRegex(release.Refused, "requeue"):
            self.ready("a")
        release.cmd_ready(self.work, "a", "", [], say=self.sayfn, requeue=True)
        self.assertEqual(self.state()["entries"]["a"]["state"], "ready")

    def test_re_ready_of_a_member_with_a_new_sha_invalidates(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.assertEqual(self.merge()[0], 0)
        self.assertEqual(self.rel()["state"], "active")
        self.branch("a", {"a.txt": "a", "a2.txt": "a2"})
        self.ready("a")
        self.assertEqual(self.rel()["state"], "invalid")

    def test_re_ready_of_a_member_with_a_changed_with_set_invalidates(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")
        self.assertEqual(self.merge()[0], 0)
        self.assertEqual(self.rel()["state"], "active")
        self.ready("a", with_=["b"])        # same sha, different --with set
        self.assertEqual(self.rel()["state"], "invalid")
        self.assertIn("--with", self.rel()["invalid_reason"])

    def test_the_same_with_set_again_keeps_the_release(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.assertEqual(self.merge()[0], 0)
        self.ready("a")
        self.assertEqual(self.rel()["state"], "active")

    def test_a_branch_cut_from_pushed_but_unqueued_work_is_refused(self):
        self.branch("a", {"a.txt": "a"})                      # pushed, never queued
        self.branch("b", {"b.txt": "b"}, frm="origin/a")
        with self.assertRaisesRegex(release.Refused, "origin/a also holds.*--with a"):
            self.ready("b")
        self.assertEqual(self.state()["entries"], {})

    def test_the_branch_below_is_fine_when_a_later_branch_was_cut_from_it(self):
        self.branch("b", {"b.txt": "b"})
        self.branch("c", {"c.txt": "c"}, frm="origin/b")      # c is a descendant of b
        self.ready("b")
        self.assertIn("b", self.state()["entries"])

    def test_with_the_other_branch_the_stacked_branch_is_accepted(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"}, frm="origin/a")
        self.ready("b", with_=["a"])

    def test_a_clean_branch_already_merged_into_gamma_is_accepted(self):
        self.branch("old", {"old.txt": "o"})
        sh(self.work, "git", "checkout", "-q", "-B", "gamma", "origin/gamma")
        sh(self.work, "git", "merge", "-q", "--no-ff", "-m", "Merge old into gamma", "origin/old")
        sh(self.work, "git", "push", "-q", "origin", "gamma")
        self.ready("old")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())

    def test_a_fix_to_a_branch_already_on_gamma_through_a_release_is_accepted(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        rc, wt = self.merge()
        sh(wt, "git", "push", "-q", "origin", "HEAD:refs/heads/gamma", "-f")
        self.branch("a", {"fix.txt": "fix"}, frm="origin/a")
        self.ready("a")


class Merge(Env):
    def test_stale_entry_is_skipped_with_a_reason(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")
        self.branch("a", {"a.txt": "a", "more.txt": "m"})   # moves past the pinned sha
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(set(self.rel()["members"]), {"b"})
        self.assertIn("stale", self.out())
        self.assertFalse((wt / "a.txt").exists())
        self.assertEqual(self.state()["entries"]["a"]["state"], "ready")   # skipped, not bounced

    def test_a_branch_deleted_on_origin_is_skipped_as_deleted(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")
        sh(self.work, "git", "push", "-q", "origin", "--delete", "a")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(set(self.rel()["members"]), {"b"})
        self.assertIn("deleted on origin", self.out())
        self.assertFalse((wt / "a.txt").exists())

    def test_conflicting_entry_is_bounced_and_leaves_no_files(self):
        self.branch("a", {"shared.txt": "line1\nA\nline3\n", "a.txt": "a"})
        self.branch("b", {"shared.txt": "line1\nB\nline3\n", "b_only.txt": "b"})
        self.ready("a")
        self.ready("b")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        c = self.rel()
        self.assertEqual(set(c["members"]), {"a"})
        self.assertIn("merge conflict", c["bounced"]["b"])
        self.assertFalse((wt / "b_only.txt").exists())
        self.assertEqual((wt / "shared.txt").read_text(), "line1\nA\nline3\n")
        self.assertEqual(sh(wt, "git", "status", "--porcelain"), "")
        self.assertEqual(self.state()["entries"]["b"]["state"], "bounced")

    def test_entry_check_failure_resets_to_the_last_accepted_tip(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"bad.py": "def (:\n", "b_ok.txt": "b"})
        self.ready("a")
        self.ready("b")
        rc, wt = self.merge()
        c = self.rel()
        self.assertEqual(set(c["members"]), {"a"})
        self.assertIn("entry check failed", c["bounced"]["b"])
        self.assertFalse((wt / "bad.py").exists())
        self.assertFalse((wt / "b_ok.txt").exists())
        self.assertEqual(sh(wt, "git", "rev-parse", "HEAD"), c["tip"])
        self.assertEqual(sh(wt, "git", "rev-parse", "HEAD^1"), c["base"])

    def test_an_unqueued_branch_never_lands_and_a_held_one_drops_off(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.branch("c", {"c.txt": "c"})      # pushed, never made ready
        self.ready("a")
        self.ready("b")
        rc, wt = self.merge()
        self.assertEqual(set(self.rel()["members"]), {"a", "b"})
        self.assertFalse((wt / "c.txt").exists())
        first = self.rel()["id"]
        release.cmd_set_state(self.work, "b", "held", "maintainer", say=self.sayfn)
        self.assertEqual(self.rel()["state"], "invalid")
        rc, wt = self.merge()
        c = self.rel()
        self.assertNotEqual(c["id"], first)
        self.assertEqual(set(c["members"]), {"a"})
        self.assertFalse((wt / "b.txt").exists())
        self.assertIn(first, [h["id"] for h in self.state()["history"]])

    def test_drop_of_a_member_invalidates(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.merge()
        release.cmd_set_state(self.work, "a", "dropped", "dropped", say=self.sayfn)
        self.assertEqual(self.rel()["state"], "invalid")

    def test_a_new_merge_supersedes_the_previous_release(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.merge()
        first = self.rel()["id"]
        self.merge()
        self.assertNotEqual(self.rel()["id"], first)
        self.assertEqual(self.state()["history"][-1]["state"], "invalid")
        self.assertIn("superseded", self.state()["history"][-1]["invalid_reason"])

    def test_a_second_merge_while_one_runs_is_refused(self):
        cd = release.common_dir(self.work)
        with release.FileLock(cd / release.SHIPPER_LOCK, wait=0):
            (cd / release.SHIPPER_HOLDER).write_text("pid 1 since then")
            with self.assertRaisesRegex(release.Refused, r"another release merge is running \(holder: pid 1"):
                release.cmd_merge(self.work, self.root / "wt2", say=self.sayfn)

    def test_the_release_is_a_detached_fast_forward_of_gamma(self):
        sh(self.work, "git", "checkout", "-q", "gamma")
        self.write("g.txt", "g")
        self.commit("already on gamma")
        sh(self.work, "git", "push", "-q", "origin", "gamma")
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        c = self.rel()
        gamma = sh(self.work, "git", "rev-parse", "origin/gamma")
        self.assertEqual(c["base"], gamma)
        self.assertEqual(set(c["members"]), {"a", "b"})
        sh(self.work, "git", "merge-base", "--is-ancestor", gamma, c["tip"])   # fast-forward of gamma
        self.assertTrue((wt / "g.txt").exists())
        self.assertEqual(sh(wt, "git", "branch", "--show-current"), "")        # detached HEAD
        self.assertEqual(sh(self.work, "git", "branch", "--list", "train/*", "release/*"), "")
        self.assertIn(f"Merge a ({c['members']['a'][:7]}) into gamma", sh(wt, "git", "log", "--format=%s", f"{gamma}..HEAD"))
        self.assertIn("worktree", self.out())

    def test_a_second_merge_reuses_the_worktree(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.merge()
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(sh(wt, "git", "branch", "--show-current"), "")

    def built_file(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        self.merge()
        f = release.common_dir(self.work) / release.QUEUE_FILE
        return f, json.loads(f.read_text())

    def test_the_file_keeps_the_candidate_key_through_a_read_and_write(self):
        f, data = self.built_file()
        self.assertNotIn("release", data)
        self.assertEqual(data["candidate"]["state"], "active")
        ok, why = release.check_ship(self.work, "gamma", data["candidate"]["tip"])
        self.assertTrue(ok, why)
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        after = json.loads(f.read_text())
        self.assertNotIn("release", after)
        self.assertEqual((after["candidate"]["id"], after["candidate"]["state"]), (data["candidate"]["id"], "invalid"))

    def test_a_file_with_both_keys_resolves_to_the_later_built_one(self):
        f, data = self.built_file()
        c = data["candidate"]
        stale = {**c, "id": "20200101-1", "tip": "c" * 40, "built_at": "2020-01-01T00:00:00Z"}
        for older, newer in (("release", "candidate"), ("candidate", "release")):
            with self.subTest(newer=newer):
                f.write_text(json.dumps({**data, older: stale, newer: c}))
                s = self.state()
                self.assertEqual(s["release"], c)
                self.assertEqual(s["history"], [stale])
                release.cmd_set_state(self.work, "a", "ready", "", say=self.sayfn)
                after = json.loads(f.read_text())
                self.assertNotIn("release", after)
                self.assertEqual(after["candidate"]["id"], c["id"])
                self.assertEqual(after["history"], [stale])

    def test_a_null_release_key_does_not_hide_the_candidate(self):
        f, data = self.built_file()
        f.write_text(json.dumps({**data, "release": None}))
        self.assertEqual(self.rel()["id"], data["candidate"]["id"])

    def test_merge_excludes_an_older_tool_holding_its_lock(self):
        with release.FileLock(release.common_dir(self.work) / "release-train.lock", wait=0):
            with self.assertRaisesRegex(release.Refused, "another release merge is running"):
                release.cmd_merge(self.work, self.root / "wt2", say=self.sayfn)

    def test_merge_without_a_gamma_branch_says_how_to_create_it(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        sh(self.work, "git", "push", "-q", "origin", "--delete", "gamma")
        with self.assertRaisesRegex(release.Refused, "origin/gamma does not exist.*git push origin origin/main:refs/heads/gamma"):
            self.merge()

    def manifest(self, version, **fields):
        f = {"name": "n", "description": "d", "author": "a", "min_game_version": "1", **fields}
        return ('{\n  "name": "%s",\n  "author": "%s",\n  "description": "%s",\n  "version": "%s",\n'
                '  "min_game_version": "%s"\n}\n') % (f["name"], f["author"], f["description"], version,
                                                    f["min_game_version"])

    def installed_round(self, **gamma_fields):
        """main has a manifest; branch a is merged and "installed": gamma gets a version commit."""
        self.write("SlayMyStats.json", self.manifest("v0.0.1"))
        self.commit("manifest")
        sh(self.work, "git", "push", "-q", "origin", "HEAD:refs/heads/main", "HEAD:refs/heads/gamma")
        self.branch("a", {"SlayMyStats.json": self.manifest("v0.0.2-test.1"), "a.txt": "a"})
        self.ready("a")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.write("SlayMyStats.json", self.manifest("v0.0.2-test.2", **gamma_fields), wt)
        sh(wt, "git", "commit", "-qam", "Version v0.0.2-test.2")
        sh(wt, "git", "push", "-q", "origin", "HEAD:refs/heads/gamma")

    def merge_b(self, **fields):
        self.branch("b", {"SlayMyStats.json": self.manifest("v0.0.2-test.3", **fields), "b.txt": "b"})
        self.ready("b")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(sh(wt, "git", "status", "--porcelain"), "")
        return wt

    def assert_b_merged(self, wt, **fields):
        self.assertEqual(set(self.rel()["members"]), {"a", "b"}, self.out())
        self.assertEqual((wt / "SlayMyStats.json").read_text(), self.manifest("v0.0.2-test.2", **fields))
        self.assertTrue((wt / "b.txt").exists())
        self.assertIn("Merge b (", sh(wt, "git", "log", "-1", "--format=%s"))

    def test_a_version_only_conflict_keeps_gammas_version(self):
        self.installed_round()
        self.assert_b_merged(self.merge_b())

    def test_another_field_changed_on_the_branch_merges(self):
        self.installed_round()
        self.assert_b_merged(self.merge_b(description="other"), description="other")

    def test_the_line_next_to_the_version_changed_on_the_branch_merges(self):
        self.installed_round(name="gamma name")
        self.assert_b_merged(self.merge_b(min_game_version="2"), name="gamma name", min_game_version="2")

    def test_the_same_field_changed_differently_on_both_sides_bounces(self):
        self.installed_round(description="gamma's")
        self.merge_b(description="branch's")
        self.assertIn("merge conflict: SlayMyStats.json", self.rel()["bounced"]["b"])

    def test_a_conflict_in_another_file_still_bounces(self):
        self.installed_round()
        self.branch("c", {"SlayMyStats.json": self.manifest("v0.0.2-test.4"), "a.txt": "c"})
        self.ready("c")
        rc, wt = self.merge()
        self.assertIn("merge conflict", self.rel()["bounced"]["c"])
        self.assertEqual(sh(wt, "git", "status", "--porcelain"), "")

    def test_a_refused_commit_after_the_version_resolution_says_so(self):
        self.installed_round()
        hook = release.common_dir(self.work) / "hooks" / "pre-commit"
        self.branch("b", {"SlayMyStats.json": self.manifest("v0.0.2-test.3")})
        self.ready("b")
        hook.write_text("#!/bin/sh\necho hook says no >&2\nexit 1\n", newline="\n")
        hook.chmod(0o755)
        rc, wt = self.merge()
        why = self.rel()["bounced"]["b"]
        self.assertIn("the merge commit failed", why)
        self.assertIn("hook says no", why)
        self.assertEqual(sh(wt, "git", "status", "--porcelain"), "")

    def test_a_worktree_with_the_old_installer_is_warned_about(self):
        self.branch("a", {"tools/version.py": "# fast-forward only\n"})
        self.ready("a")
        self.merge()
        self.assertNotIn("WARNING", self.out())
        self.branch("b", {"tools/version.py": "lease = '--force-with-lease=gamma'\n"})
        self.ready("b")
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        self.assertIn("can rewrite gamma", self.out())

    def test_work_installed_before_the_branch_moved_on_is_still_reported(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        rc, wt = self.merge()
        sh(wt, "git", "push", "-q", "origin", "HEAD:refs/heads/gamma")
        self.branch("a", {"more.txt": "m"}, frm="origin/a")
        self.ready("a")
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        self.assertIn("work from it is still in gamma", self.out())
        self.assertIn("revert of the revert", self.out())

    def test_holding_or_dropping_work_already_on_gamma_says_it_is_still_there(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")
        rc, wt = self.merge()
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        self.assertNotIn("still in gamma", self.out())          # not on gamma yet
        release.cmd_set_state(self.work, "a", "ready", "", say=self.sayfn)
        self.merge()
        sh(wt, "git", "push", "-q", "origin", "HEAD:refs/heads/gamma")
        for name, state in (("a", "held"), ("b", "dropped")):
            self.say.truncate(0), self.say.seek(0)
            release.cmd_set_state(self.work, name, state, state, say=self.sayfn)
            self.assertIn(f"{name} ({self.state()['entries'][name]['sha'][:7]}): work from it is still in gamma; revert it", self.out())
        self.branch("c", {"c.txt": "c"})
        self.ready("c")
        self.say.truncate(0), self.say.seek(0)
        self.merge()
        self.assertIn("a (", self.out())
        self.assertEqual(self.out().count("still in gamma"), 2)

    def test_infra_change_is_flagged_and_next_command_printed(self):
        self.branch("a", {"infra/stack.py": "x = 1\n"})
        self.ready("a")
        self.merge()
        self.assertIn("infra changed: show the maintainer every [-] line", self.out())
        self.assertIn("tools/ship.py gamma", self.out())

    def test_a_group_goes_in_whole_or_not_at_all(self):
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"}, frm="origin/a")
        self.ready("a")
        self.ready("b", with_=["a"])
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        rc, wt = self.merge()
        self.assertEqual(rc, 1)
        self.assertEqual(self.rel()["members"], {})
        self.assertIn("incomplete", self.out())
        self.assertFalse((wt / "b.txt").exists())


class MidMerge(Env):
    """A ready/drop/hold that lands while the merge is building (ENTRY_CHECK can take minutes) is neither
    blocked nor lost: the release it touches is written invalid, with that reason."""

    def merge_with(self, during):
        real = release.entry_check

        def check(*a, **k):
            if not getattr(check, "done", False):
                check.done = True
                during()          # runs with the shipper lock held and the queue lock free
            return real(*a, **k)
        with mock.patch.object(release, "entry_check", check):
            return release.cmd_merge(self.work, worktree=str(self.root / "release-wt"), say=self.sayfn)

    def setUp(self):
        super().setUp()
        self.branch("a", {"a.txt": "a"})
        self.branch("b", {"b.txt": "b"})
        self.ready("a")
        self.ready("b")

    def rel(self):
        return self.state()["release"]

    def state(self):
        return release.read_state(self.work)

    def test_a_drop_mid_merge_makes_the_release_invalid(self):
        rc = self.merge_with(lambda: release.cmd_set_state(self.work, "b", "dropped", "dropped", say=self.sayfn))
        c = self.rel()
        self.assertEqual(rc, 1, self.out())
        self.assertEqual(c["state"], "invalid")
        self.assertIn("b was dropped", c["invalid_reason"])
        self.assertEqual(self.state()["entries"]["b"]["state"], "dropped")   # the drop was not lost

    def test_a_hold_mid_merge_makes_the_release_invalid(self):
        self.merge_with(lambda: release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn))
        c = self.rel()
        self.assertEqual(c["state"], "invalid")
        self.assertIn("a was held", c["invalid_reason"])
        self.assertEqual(self.state()["entries"]["a"]["state"], "held")

    def test_a_new_sha_mid_merge_makes_the_release_invalid(self):
        def move():
            self.branch("a", {"a.txt": "a", "more.txt": "m"})
            self.ready("a")
        self.merge_with(move)
        c = self.rel()
        self.assertEqual(c["state"], "invalid")
        self.assertIn("a moved to", c["invalid_reason"])
        self.assertEqual(self.state()["entries"]["a"]["state"], "ready")

    def test_a_new_entry_mid_merge_is_kept_and_does_not_invalidate(self):
        def add():
            self.branch("c", {"c.txt": "c"})
            self.ready("c")
        rc = self.merge_with(add)
        self.assertEqual(rc, 0, self.out())
        self.assertEqual(self.rel()["state"], "active")
        self.assertEqual(set(self.rel()["members"]), {"a", "b"})
        self.assertEqual(self.state()["entries"]["c"]["state"], "ready")

    def test_a_changed_with_set_mid_merge_makes_the_release_invalid(self):
        self.merge_with(lambda: self.ready("a", with_=["b"]))
        c = self.rel()
        self.assertEqual(c["state"], "invalid")
        self.assertIn("--with set changed", c["invalid_reason"])

    def test_an_unchanged_merge_stays_active(self):
        self.assertEqual(self.merge_with(lambda: None), 0, self.out())
        self.assertEqual(self.rel()["state"], "active")


class Settings(Env):
    def test_a_repo_without_ship_py_gets_the_mod_settings(self):
        (self.work / "tools" / "ship.py").unlink()
        cfg = release.settings(self.work)
        self.assertEqual(cfg["INFRA_PATHS"], [])
        self.assertEqual(cfg["ENTRY_CHECK"][:2], ["dotnet", "build"])
        self.assertIn("install_local", cfg["NEXT"])
        self.assertEqual(release.settings(self.work.parent), release.MOD)


class Ship(Env):
    def built(self):
        self.branch("a", {"a.txt": "a"})
        self.ready("a")
        rc, wt = self.merge()
        self.assertEqual(rc, 0, self.out())
        return wt, self.rel()

    def test_gamma_ok_only_for_the_active_tip(self):
        wt, c = self.built()
        self.assertTrue(release.check_ship(self.work, "gamma", c["tip"])[0])
        ok, why = release.check_ship(self.work, "gamma", sh(self.work, "git", "rev-parse", "origin/main"))
        self.assertFalse(ok)
        self.assertIn("release.py", why)
        self.assertFalse(release.check_ship(self.work, "gamma", "0" * 40)[0])

    def test_gamma_refuses_with_no_release(self):
        ok, why = release.check_ship(self.work, "gamma", "a" * 40)
        self.assertFalse(ok)
        self.assertIn("release.py ready", why)

    def on_gamma(self, wt):
        sh(wt, "git", "push", "-q", "-f", "origin", "HEAD:refs/heads/gamma")

    def test_prod_needs_the_matching_confirm_and_records_approval(self):
        wt, c = self.built()
        self.on_gamma(wt)
        tip = c["tip"]
        self.assertFalse(release.check_ship(self.work, "prod", tip)[0])
        ok, why = release.check_ship(self.work, "prod", tip, "deadbee")
        self.assertFalse(ok)
        self.assertIn("deadbee", why)
        self.assertIsNone(self.rel()["approved"])
        self.assertTrue(release.check_ship(self.work, "prod", tip, tip[:7])[0])
        self.assertEqual(self.rel()["approved"], tip)

    def test_prod_refuses_an_invalidated_release(self):
        wt, c = self.built()
        self.on_gamma(wt)
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        ok, why = release.check_ship(self.work, "prod", c["tip"], c["tip"][:7])
        self.assertFalse(ok)
        self.assertIn("invalid", why)

    def test_prod_ignores_main_moving(self):
        """Prod fast-forwards main to gamma; ship.py's own plan refuses a main that gamma lacks, not this gate."""
        wt, c = self.built()
        self.on_gamma(wt)
        sh(self.work, "git", "checkout", "-q", "main")
        self.write("moved.txt", "m")
        self.commit("main moves")
        sh(self.work, "git", "push", "-q", "origin", "main")
        ok, why = release.check_ship(self.work, "prod", c["tip"], c["tip"][:7])
        self.assertTrue(ok, why)

    def test_gamma_refuses_when_gamma_moved_since_the_merge(self):
        wt, c = self.built()
        self.write("g.txt", "g")
        sh(self.work, "git", "checkout", "-q", "gamma")
        self.write("g.txt", "g")
        self.commit("someone else lands on gamma")
        sh(self.work, "git", "push", "-q", "origin", "gamma")
        ok, why = release.check_ship(self.work, "gamma", c["tip"])
        self.assertFalse(ok)
        self.assertIn("gamma moved since the release was merged", why)
        self.assertIn("release.py merge", why)
        self.assertNotIn("train", why)

    def test_mark_shipped_prod_clears_the_members(self):
        wt, c = self.built()
        self.branch("keep", {"keep.txt": "k"})
        self.ready("keep")
        self.assertEqual(release.mark_shipped(self.work, "gamma", c["tip"], say=self.sayfn), 0)
        self.assertIn("gamma_deployed_at", self.rel())
        self.assertEqual(release.mark_shipped(self.work, "prod", c["tip"], say=self.sayfn), 0)
        s = self.state()
        self.assertEqual(s["release"]["state"], "deployed")
        self.assertNotIn("a", s["entries"])
        self.assertIn("keep", s["entries"])
        self.assertFalse(release.check_ship(self.work, "gamma", c["tip"])[0])

    def test_prod_refuses_when_gamma_moved_off_the_release(self):
        wt, c = self.built()
        sh(self.work, "git", "push", "-q", "-f", "origin", "origin/main:refs/heads/gamma")   # gamma is not at the tip
        ok, why = release.check_ship(self.work, "prod", c["tip"], c["tip"][:7])
        self.assertFalse(ok)
        self.assertIn("gamma moved", why)
        self.assertIsNone(self.rel()["approved"])

    def test_a_read_only_check_never_records_the_approval(self):
        wt, c = self.built()
        self.on_gamma(wt)
        ok, why = release.check_ship(self.work, "prod", c["tip"], c["tip"][:7], record=False)
        self.assertTrue(ok, why)
        self.assertIsNone(self.rel()["approved"])

    def test_mark_shipped_of_an_invalidated_release_records_nothing_and_says_so(self):
        wt, c = self.built()
        release.cmd_set_state(self.work, "a", "held", "maintainer", say=self.sayfn)
        for stage in ("gamma", "prod"):
            self.say.truncate(0), self.say.seek(0)
            self.assertEqual(release.mark_shipped(self.work, stage, c["tip"], say=self.sayfn), 1)
            self.assertIn(f"{c['tip'][:7]} was deployed to {stage} but the release was invalidated", self.out())
            self.assertIn("tell the maintainer", self.out())
        s = self.state()
        self.assertEqual(s["release"]["state"], "invalid")
        self.assertNotIn("gamma_deployed_at", s["release"])
        self.assertIn("a", s["entries"])

    def test_status_says_deployed_is_not_proof_it_is_live(self):
        self.built()
        release.cmd_status(self.work, say=self.sayfn)
        self.assertIn("whats_at.py", self.out())

    def status_live(self, stage, served=None, exc=None, mod=False):
        wt, c = self.built()
        if stage == "gamma":
            release.mark_shipped(self.work, "gamma", c["tip"], say=self.sayfn)
        elif stage == "prod":
            release.mark_shipped(self.work, "prod", c["tip"], say=self.sayfn)
        stamp = mock.Mock(side_effect=exc) if exc else mock.Mock(return_value={"commit": served or c["tip"]})
        fake = mock.Mock(read_stamp=stamp)
        extra = [mock.patch.object(release, "settings", return_value=release.MOD)] if mod else []
        with mock.patch.dict(sys.modules, {"whats_at": fake}):
            for m in extra:
                m.start()
            try:
                release.cmd_status(self.work, say=self.sayfn)
            finally:
                for m in extra:
                    m.stop()
        return c, stamp

    def test_status_live_yes_for_a_deployed_release(self):
        c, stamp = self.status_live("prod")
        self.assertIn(f"live: yes (serves {c['tip'][:7]})", self.out())
        stamp.assert_called_once_with("prod")

    def test_status_live_checks_gamma_after_a_gamma_deploy(self):
        c, stamp = self.status_live("gamma")
        self.assertIn(f"live: yes (serves {c['tip'][:7]})", self.out())
        stamp.assert_called_once_with("gamma")

    def test_status_live_no_when_another_sha_is_served(self):
        self.status_live("prod", served="e" * 40)
        self.assertIn("live: NO, serves eeeeeee", self.out())

    def test_status_live_unknown_on_a_network_error_and_never_fails(self):
        wt, c = self.built()
        release.mark_shipped(self.work, "prod", c["tip"], say=self.sayfn)
        with mock.patch.dict(sys.modules, {"whats_at": mock.Mock(read_stamp=mock.Mock(side_effect=OSError("boom")))}):
            self.assertEqual(release.cmd_status(self.work, say=self.sayfn), 0)
        self.assertIn("live: unknown (boom)", self.out())

    def test_status_live_skipped_before_any_deploy(self):
        c, stamp = self.status_live(None)
        stamp.assert_not_called()
        self.assertNotIn("live:", self.out())

    def test_status_live_for_the_mod_is_not_available(self):
        c, stamp = self.status_live("prod", mod=True)
        self.assertIn("live check: not available for mod test builds (use install_local --verify-loaded)", self.out())
        stamp.assert_not_called()

    def test_mark_shipped_ignores_a_non_release_sha(self):
        wt, c = self.built()
        self.assertEqual(release.mark_shipped(self.work, "prod", "f" * 40, say=self.sayfn), 1)
        self.assertEqual(self.rel()["state"], "active")
        self.assertIn("a", self.state()["entries"])


class Concurrency(Env):
    def test_concurrent_ready_writes_keep_every_entry(self):
        names = [f"p{i}" for i in range(6)]
        for n in names:
            self.branch(n, {f"{n}.txt": n})
        procs = [subprocess.Popen([sys.executable, str(TOOLS / "release.py"), "ready", n, "--summary", n],
                                  cwd=self.work, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                                  env={**os.environ, **GIT_ENV}) for n in names]
        outs = [p.communicate()[0] for p in procs]
        self.assertEqual([p.returncode for p in procs], [0] * 6, outs)
        self.assertEqual(sorted(self.state()["entries"]), names)
        self.assertEqual(json.loads((release.common_dir(self.work) / release.QUEUE_FILE).read_text())["version"], 1)


RACER = """
import sys, time
from pathlib import Path
sys.path.insert(0, sys.argv[1])
import release
lock, counter, start = Path(sys.argv[2]), Path(sys.argv[3]), float(sys.argv[4])
while time.time() < start:
    pass
for _ in range(5):
    with release.FileLock(lock):
        n = int(counter.read_text() or 0)
        time.sleep(0.01)
        counter.write_text(str(n + 1))
"""


class LockRace(unittest.TestCase):
    def test_processes_racing_on_a_fresh_lock_path_all_get_in_turn(self):
        with tempfile.TemporaryDirectory() as t:
            counter = Path(t) / "counter"
            counter.write_text("0")
            start = time.time() + 1.5
            procs = [subprocess.Popen([sys.executable, "-c", RACER, str(TOOLS), str(Path(t) / "fresh" / "q.lock"),
                                       str(counter), str(start)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
                     for _ in range(3)]
            outs = [p.communicate(timeout=120)[0] for p in procs]
            self.assertEqual([p.returncode for p in procs], [0, 0, 0], outs)
            self.assertEqual(counter.read_text(), "15")
            self.assertEqual((Path(t) / "fresh" / "q.lock").stat().st_size, 0)   # nothing written into the lock file


if __name__ == "__main__":
    unittest.main()
