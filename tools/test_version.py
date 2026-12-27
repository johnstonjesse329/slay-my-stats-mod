"""python -m unittest discover tools -p test_version.py"""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock
from pathlib import Path

import version
from version import git

ROOT = Path(__file__).parent.parent


class Names(unittest.TestCase):
    def test_next(self):
        tags = ["v0.0.6", "v0.0.7-test.2", "v0.0.7-test.10", "v0.0.6-test.30"]
        self.assertEqual(version.next_version(tags, False), "v0.0.7-test.11")
        self.assertEqual(version.next_version(tags, True), "v0.0.7")
        self.assertEqual(version.next_version(["v0.0.9", "v0.0.10"], False), "v0.0.11-test.1")

    def test_shipped(self):
        self.assertTrue(version.shipped("SlayMyStatsCode/Ruler.cs"))
        self.assertTrue(version.shipped("manual/Install.ps1"))
        for path in ("README.md", "tools/version.py", "githooks/pre-push", "Probe/Stats.cs", ".gitignore"):
            self.assertFalse(version.shipped(path), path)


class ReleaseKeys(unittest.TestCase):
    def test_the_later_built_release_wins_and_the_other_goes_to_history(self):
        old, new = {"id": "1", "built_at": "2026-01-01"}, {"id": "2", "built_at": "2026-01-02"}
        for data in ({"candidate": new, "release": old}, {"candidate": old, "release": new}):
            got = version.merge_release_keys(dict(data))
            self.assertEqual((got["candidate"], got["history"]), (new, [old]))
            self.assertNotIn("release", got)

    def test_a_null_key_hides_nothing(self):
        c = {"id": "1", "built_at": "t"}
        for data in ({"candidate": c, "release": None}, {"candidate": None, "release": c}, {"release": c}):
            got = version.merge_release_keys(dict(data))
            self.assertEqual((got["candidate"], got["history"]), (c, []))
        self.assertIsNone(version.merge_release_keys({})["candidate"])


class Pushing(unittest.TestCase):
    """A scratch clone and bare remote, with the real hook (minus the secrets check)."""

    def setUp(self):
        # The hook runs as a delegate of the shared-hooks wrappers, which export SHARED_HOOKS=1.
        patcher = mock.patch.dict(os.environ, {"SHARED_HOOKS": "1"})
        patcher.start()
        self.addCleanup(patcher.stop)
        self.dir = Path(tempfile.mkdtemp())
        self.addCleanup(os.chdir, os.getcwd())
        git("init", "--quiet", "--bare", str(self.dir / "remote.git"))
        git("clone", "--quiet", str(self.dir / "remote.git"), str(self.dir / "clone"))
        os.chdir(self.dir / "clone")
        for key, value in (("user.name", "t"), ("user.email", "t@example.com"), ("core.hooksPath", "githooks")):
            git("config", key, value)
        for path in ("githooks/pre-push", "tools/version.py"):
            Path(path).parent.mkdir(exist_ok=True)
            shutil.copy(ROOT / path, path)
        Path("tools/check_secrets.py").write_text("")
        Path("tools/check_owner_quotes.py").write_text("")
        Path("tools/check_pushed_history.py").write_text("")
        os.chmod("githooks/pre-push", 0o755)
        self.commit(version.MANIFEST, '{\n  "version": "v0.0.6"\n}\n')
        git("tag", "v0.0.6")
        git("push", "--quiet", "--no-verify", "origin", "HEAD:refs/heads/main", "v0.0.6")

    def commit(self, path, text):
        Path(path).write_text(text, newline="\n")
        git("add", "-A")
        git("commit", "--quiet", "-m", path)

    def run_push(self, *args):
        return subprocess.run([sys.executable, "tools/version.py", "push", *args],
                              capture_output=True, text=True)

    def plain_push(self, branch):
        return subprocess.run(["git", "push", "origin", f"HEAD:refs/heads/{branch}"],
                              capture_output=True, text=True)

    def test_raw_pre_push_refuses(self):
        # git ran githooks/pre-push directly (core.hooksPath = githooks): the shared hooks are bypassed.
        self.commit("a.cs", "1")
        env = {k: v for k, v in os.environ.items() if k != "SHARED_HOOKS"}
        got = subprocess.run(["git", "push", "origin", "HEAD:refs/heads/raw"], capture_output=True, text=True, env=env)
        self.assertNotEqual(got.returncode, 0)
        self.assertIn("SHARED HOOKS NOT ACTIVE: core.hooksPath is githooks", got.stderr)
        self.assertIn("Fix: python tools/install_shared_hooks.py", got.stderr)
        self.assertEqual(git("ls-remote", "origin", "refs/heads/raw").strip(), "")

    def test_flow(self):
        self.commit("a.cs", "1")
        for branch in ("main", "new"):
            refused = self.plain_push(branch)
            self.assertNotEqual(refused.returncode, 0)
            self.assertIn("v0.0.6 is already used", refused.stderr)

        done = self.run_push("test")
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(version.version_at("HEAD"), "v0.0.7-test.1")
        head = git("rev-parse", "HEAD")
        self.assertEqual(version.remote_tags("origin")["v0.0.7-test.1"], head)

        # The same build can go to a second branch without a new number.
        self.assertEqual(self.run_push("test2").returncode, 0)
        self.assertEqual(git("rev-parse", "HEAD"), head)

        # Docs need no version.
        self.commit("README.md", "docs")
        docs = self.plain_push("test")
        self.assertEqual(docs.returncode, 0, docs.stderr)

        # Another branch takes the next number.
        git("checkout", "--quiet", "-b", "other", "v0.0.6")
        self.commit("b.cs", "2")
        self.assertEqual(self.run_push("other").returncode, 0)
        self.assertEqual(version.version_at("HEAD"), "v0.0.7-test.2")

        self.assertEqual(self.run_push("main2", "--release").returncode, 0)
        self.assertEqual(version.version_at("HEAD"), "v0.0.7")

    def test_same_version_name_never_reused_for_another_commit(self):
        self.commit("a.cs", "1")
        self.assertEqual(self.run_push("g").returncode, 0)
        first = git("rev-parse", "HEAD")
        self.assertEqual(version.version_at("HEAD"), "v0.0.7-test.1")
        # rerun with HEAD == tagged commit: no second bump
        self.assertEqual(self.run_push("g").returncode, 0)
        self.assertEqual(git("rev-parse", "HEAD"), first)
        # a different commit with the same mod (docs/tools only) and the same manifest version: bumps
        git("checkout", "--quiet", "-b", "merge", "v0.0.7-test.1")
        self.commit("tools/x.py", "1")
        done = self.run_push("g")
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertEqual(version.version_at("HEAD"), "v0.0.7-test.2")
        self.assertEqual(version.remote_tags("origin")["v0.0.7-test.1"], first)
        self.assertEqual(version.remote_tags("origin")["v0.0.7-test.2"], git("rev-parse", "HEAD"))
        self.assertEqual(git("rev-parse", "v0.0.7-test.2^{commit}"), git("rev-parse", "HEAD"))
        # a local-only tag at another commit is taken too
        git("checkout", "--quiet", "-b", "loc", "v0.0.6")
        self.commit("c.cs", "3")
        git("tag", "v0.0.7-test.3")
        Path(version.MANIFEST).write_text('{\n  "version": "v0.0.7-test.3"\n}\n', newline="\n")
        git("commit", "--quiet", "-am", "m")
        self.assertEqual(self.run_push("g2").returncode, 0)
        self.assertEqual(version.version_at("HEAD"), "v0.0.7-test.4")

    def old_gamma(self):
        """origin/gamma holds a commit that is not an ancestor of the new work."""
        git("checkout", "--quiet", "-b", "oldc", "HEAD")
        self.commit("old.cs", "old")
        git("push", "--quiet", "--no-verify", "origin", "HEAD:refs/heads/gamma")
        old = git("rev-parse", "HEAD")
        git("checkout", "--quiet", "-b", "newc", "v0.0.6")
        self.commit("new.cs", "new")
        return old

    def test_a_moved_gamma_is_never_rewritten_even_by_the_active_release(self):
        old = self.old_gamma()
        cd = Path(git("rev-parse", "--absolute-git-dir"))
        release = {"id": "c1", "tip": git("rev-parse", "HEAD"), "state": "active"}
        (cd / "release-queue.json").write_text(json.dumps({"version": 1, "candidate": release}))
        done = self.run_push("gamma")
        self.assertNotEqual(done.returncode, 0)
        self.assertIn("release.py merge", done.stderr)
        self.assertEqual(git("ls-remote", "origin", "refs/heads/gamma").split()[0], old)
        self.assertNotIn("v0.0.7-test.1", git("tag", "--list").splitlines())   # the unused tag is removed
        # the same work still goes to another branch
        self.assertEqual(self.run_push("other").returncode, 0)

    def test_an_unreachable_remote_is_not_reported_as_behind(self):
        self.assertFalse(version.behind_remote(str(self.dir / "gone.git"), "gamma", "HEAD"))

    def test_dirty_tree_refused(self):
        Path(version.MANIFEST).write_text("{}")
        self.assertIn("Commit your changes first", self.run_push("test").stderr)


if __name__ == "__main__":
    unittest.main()
