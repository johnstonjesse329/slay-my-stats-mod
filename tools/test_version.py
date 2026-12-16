"""python -m unittest discover tools -p test_version.py"""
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

    def queue(self, tip, state="active"):
        import json
        cd = Path(git("rev-parse", "--absolute-git-dir"))
        (cd / "release-queue.json").write_text(json.dumps({"version": 1, "release": {"id": "c1", "tip": tip, "state": state}}))

    def old_gamma(self):
        """origin/gamma holds a previous release that is not an ancestor of the new work."""
        git("checkout", "--quiet", "-b", "oldc", "HEAD")
        self.commit("old.cs", "old")
        git("push", "--quiet", "--no-verify", "origin", "HEAD:refs/heads/gamma")
        old = git("rev-parse", "HEAD")
        git("checkout", "--quiet", "-b", "newc", "v0.0.6")
        self.commit("new.cs", "new")
        return old

    def test_release_rewrites_gamma_and_lists_dropped(self):
        old = self.old_gamma()
        self.queue(git("rev-parse", "HEAD"))
        done = self.run_push("gamma")
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertIn("dropping 1 commit(s)", done.stdout)
        self.assertIn(old[:7], done.stdout)
        self.assertEqual(git("ls-remote", "origin", "refs/heads/gamma").split()[0], git("rev-parse", "HEAD"))
        # the pushed tag and the branch name the same commit
        self.assertEqual(version.remote_tags("origin")[version.version_at("HEAD")], git("rev-parse", "HEAD"))

    def test_an_old_candidate_key_is_read_as_the_release(self):
        self.queue("1" * 40)
        import json
        f = Path(git("rev-parse", "--absolute-git-dir")) / "release-queue.json"
        data = json.loads(f.read_text())
        data["candidate"] = data.pop("release")
        f.write_text(json.dumps(data))
        self.assertEqual(version.release_tip(), "1" * 40)

    def test_non_release_non_ff_refused(self):
        old = self.old_gamma()
        for setup in (lambda: None, lambda: self.queue("1" * 40), lambda: self.queue(git("rev-parse", "HEAD"), "held")):
            setup()
            done = self.run_push("gamma")
            self.assertNotEqual(done.returncode, 0)
            self.assertEqual(git("ls-remote", "origin", "refs/heads/gamma").split()[0], old)
        # the release's tip is not enough for another branch name
        self.queue(git("rev-parse", "HEAD"))
        self.assertEqual(self.run_push("other").returncode, 0)

    def test_lease_protects_against_gamma_moving(self):
        self.old_gamma()
        head = git("rev-parse", "HEAD")
        self.queue(head)
        lease = version.release_lease("origin", "gamma", head)
        self.assertEqual(len(lease), 1)
        # someone moves gamma after the fetch
        git("push", "--quiet", "--no-verify", "origin", f"{head}:refs/heads/gamma", "--force")
        other = subprocess.run(["git", "commit-tree", f"{head}^{{tree}}", "-p", head, "-m", "x"], capture_output=True, text=True).stdout.strip()
        git("push", "--quiet", "--no-verify", "origin", f"{other}:refs/heads/gamma")
        got = subprocess.run(["git", "push", "--no-verify", *lease, "origin", "HEAD:refs/heads/gamma"], capture_output=True, text=True)
        self.assertNotEqual(got.returncode, 0)
        self.assertEqual(git("ls-remote", "origin", "refs/heads/gamma").split()[0], other)

    def test_dirty_tree_refused(self):
        Path(version.MANIFEST).write_text("{}")
        self.assertIn("Commit your changes first", self.run_push("test").stderr)


if __name__ == "__main__":
    unittest.main()
