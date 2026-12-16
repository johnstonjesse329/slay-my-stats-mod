"""tools/install_shared_hooks.py against temp repos (bare origin, a clone, linked worktrees).

    python tools/test_install_shared_hooks.py
"""
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
INSTALLER = REPO / "tools" / "install_shared_hooks.py"
ENV = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t",
       "GIT_COMMITTER_EMAIL": "t@t", "GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_SYSTEM": os.devnull}

OWN_PRE_PUSH = """#!/bin/sh
cat >/dev/null
echo OWN-PREPUSH-RAN >&2
[ -e "$(git rev-parse --show-toplevel)/.fail-push" ] && exit 1
exit 0
"""
OWN_PRE_COMMIT = """#!/bin/sh
echo OWN-PRECOMMIT-RAN >&2
"""


def run(cwd, *args, check=True):
    return subprocess.run(args, cwd=cwd, check=check, env=ENV, capture_output=True, text=True)


class SharedCases:
    # None: MSYS_NO_PATHCONV unset in the hook environment; "1": set, as the deploy runbook requires.
    MSYS_NO_PATHCONV = None

    def setUp(self):
        # The hooks run with ENV; the wrappers must work with and without Git Bash's path conversion.
        if self.MSYS_NO_PATHCONV is None:
            ENV.pop("MSYS_NO_PATHCONV", None)
        else:
            ENV["MSYS_NO_PATHCONV"] = self.MSYS_NO_PATHCONV
        self.addCleanup(ENV.pop, "MSYS_NO_PATHCONV", None)
        # The temp repos live under a folder whose name contains a space, like "E:/GitHub repos".
        self._tmp = tempfile.TemporaryDirectory(prefix="smst hooks ")
        self.root = root = Path(self._tmp.name)
        self.bare = root / "origin.git"
        self.clone = root / "clone"
        self.other = root / "other"
        self.old = root / "wt-old"
        run(root, "git", "init", "-q", "--bare", "-b", "main", str(self.bare))
        run(root, "git", "clone", "-q", str(self.bare), str(self.clone))
        run(root, "git", "clone", "-q", str(self.bare), str(self.other))
        # C0: the "old" branch state, with its own hooks and no guard.
        self.write(self.clone / "githooks" / "pre-push", OWN_PRE_PUSH)
        self.write(self.clone / "githooks" / "pre-commit", OWN_PRE_COMMIT)
        self.write(self.clone / "a.txt", "one\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "c0")
        self.git("branch", "old")
        # C1 on main: the guard, the detector and the pull hook.
        for rel in ("tools/check_pushed_history.py", "tools/check_owner_quotes.py", "githooks/post-checkout"):
            self.write(self.clone / rel, (REPO / rel).read_bytes().decode("utf-8"))
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "c1 guard")
        self.git("push", "-q", "origin", "HEAD:main")
        self.git("checkout", "-q", "-b", "base")  # frees main for the worktrees
        self.git("worktree", "add", "-q", str(self.old), "old")
        self.git("config", "core.hooksPath", "githooks")
        self.sha_list = self.clone / ".git" / "old-history-shas.txt"
        self.sha_list.write_text("", encoding="utf-8")
        self.install()

    def tearDown(self):
        self._tmp.cleanup()

    def git(self, *args, cwd=None, check=True):
        return run(cwd or self.clone, "git", *args, check=check)

    def write(self, path, text):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))

    def install(self, *extra, check=True):
        return run(self.clone, sys.executable, str(INSTALLER), *extra, check=check)

    def commit(self, wt, name, msg):
        self.write(Path(wt) / name, msg + "\n")
        self.git("add", name, cwd=wt)
        self.git("commit", "-q", "-m", msg, cwd=wt)
        return self.git("rev-parse", "HEAD", cwd=wt).stdout.strip()

    def push(self, wt, *refs):
        return self.git("push", "origin", *refs, cwd=wt, check=False)

    def test_install_reports(self):
        r = self.install()
        self.assertIn("installed SHA:", r.stdout)
        self.assertIn("pre-commit", r.stdout)
        self.assertIn("previous core.hooksPath: ", r.stdout)
        path = self.git("config", "--get", "core.hooksPath").stdout.strip()
        self.assertTrue(path.endswith("shared-hooks"), path)
        self.assertTrue((Path(path) / "pre-push").is_file())

    def test_a_grandparent_in_sha_list_refused(self):
        self.git("checkout", "-q", "-b", "feat1", cwd=self.old)
        a = self.commit(self.old, "x1.txt", "A")
        self.commit(self.old, "x2.txt", "B")
        self.commit(self.old, "x3.txt", "C")
        self.sha_list.write_text(a + "\n", encoding="utf-8")
        r = self.push(self.old, "feat1")
        self.assertNotEqual(r.returncode, 0, r.stderr)
        self.assertIn("superseded-history list", r.stderr)
        self.assertEqual(self.git("ls-remote", "origin", "feat1").stdout.strip(), "")

    def test_b_clean_branch_passes_and_runs_own_hook(self):
        self.git("checkout", "-q", "-b", "feat2", cwd=self.old)
        self.commit(self.old, "y.txt", "clean")
        r = self.push(self.old, "feat2")
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("check_pushed_history: ok", r.stderr)
        self.assertIn("OWN-PREPUSH-RAN", r.stderr)
        self.assertNotEqual(self.git("ls-remote", "origin", "feat2").stdout.strip(), "")

    def test_c_multi_ref_one_bad(self):
        self.git("checkout", "-q", "-b", "good", cwd=self.old)
        self.commit(self.old, "g.txt", "good")
        self.git("checkout", "-q", "old", cwd=self.old)
        self.git("checkout", "-q", "-b", "bad", cwd=self.old)
        bad = self.commit(self.old, "b.txt", "bad")
        self.sha_list.write_text(bad + "\n", encoding="utf-8")
        r = self.push(self.old, "good", "bad")
        self.assertNotEqual(r.returncode, 0, r.stderr)
        self.assertIn("superseded-history list", r.stderr)
        self.assertEqual(self.git("ls-remote", "origin", "good").stdout.strip(), "")

    def test_d_delegate_failure_refuses(self):
        self.git("checkout", "-q", "-b", "feat3", cwd=self.old)
        self.commit(self.old, "z.txt", "z")
        (self.old / ".fail-push").write_text("x")
        r = self.push(self.old, "feat3")
        self.assertNotEqual(r.returncode, 0, r.stderr)
        self.assertIn("OWN-PREPUSH-RAN", r.stderr)
        self.assertEqual(self.git("ls-remote", "origin", "feat3").stdout.strip(), "")

    def test_e_own_pre_commit_still_runs(self):
        self.write(self.old / "q.txt", "q\n")
        self.git("add", "q.txt", cwd=self.old)
        r = self.git("commit", "-q", "-m", "q", cwd=self.old)
        self.assertIn("OWN-PRECOMMIT-RAN", r.stderr)

    def test_e2_wrapper_exports_shared_hooks_var(self):
        self.write(self.old / "githooks" / "pre-commit", "#!/bin/sh\necho \"SHARED_HOOKS=$SHARED_HOOKS\" >&2\n")
        self.write(self.old / "q.txt", "q\n")
        self.git("add", "q.txt", cwd=self.old)
        r = self.git("commit", "-q", "-m", "q", cwd=self.old)
        self.assertIn("SHARED_HOOKS=1", r.stderr)

    def advance_origin(self):
        run(self.other, "git", "pull", "-q", "origin", "main")
        self.commit(self.other, "adv.txt", "next")
        run(self.other, "git", "push", "-q", "origin", "HEAD:main")
        return run(self.other, "git", "rev-parse", "HEAD").stdout.strip()

    def test_f_checkout_main_pulls_and_offline_warns(self):
        tip = self.advance_origin()
        r = self.git("checkout", "main", cwd=self.old)
        self.assertIn("main: fast-forwarded", r.stdout + r.stderr)
        self.assertEqual(self.git("rev-parse", "main", cwd=self.old).stdout.strip(), tip)
        self.git("checkout", "-q", "old", cwd=self.old)
        self.git("remote", "set-url", "origin", str(self.bare) + "-missing")
        r = self.git("checkout", "main", cwd=self.old, check=False)
        self.assertEqual(r.returncode, 0, r.stderr)
        self.assertIn("MAIN NOT UPDATED", r.stderr)
        self.assertEqual(self.git("symbolic-ref", "HEAD", cwd=self.old).stdout.strip(), "refs/heads/main")

    def test_f2_other_branch_and_dirty_tree_do_not_pull(self):
        self.advance_origin()
        before = self.git("rev-parse", "main").stdout.strip()
        r = self.git("checkout", "-q", "-b", "elsewhere", cwd=self.old)
        self.assertEqual(r.stdout + r.stderr, "")
        self.assertEqual(self.git("rev-parse", "main").stdout.strip(), before)

    def test_g_uninstall_restores(self):
        self.install()  # a second run must keep the original previous value
        r = run(self.clone, sys.executable, str(INSTALLER), "--uninstall")
        self.assertIn("restored to githooks", r.stdout)
        self.assertEqual(self.git("config", "--get", "core.hooksPath").stdout.strip(), "githooks")

    def test_h_missing_sha_list_refuses(self):
        self.sha_list.unlink()
        self.git("checkout", "-q", "-b", "feat4", cwd=self.old)
        self.commit(self.old, "m.txt", "m")
        r = self.push(self.old, "feat4")
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("old-history-shas.txt is missing", r.stderr)
        r = self.install(check=False)
        self.assertNotEqual(r.returncode, 0)

    def test_install_refuses_when_fetch_fails_unless_offline(self):
        self.git("remote", "set-url", "origin", str(self.bare) + "-missing")
        r = self.install(check=False)
        self.assertNotEqual(r.returncode, 0)
        r = self.install("--offline")
        self.assertIn("--offline", r.stdout)


class PathConvUnset(SharedCases, unittest.TestCase):
    MSYS_NO_PATHCONV = None


class NoPathConv(SharedCases, unittest.TestCase):
    MSYS_NO_PATHCONV = "1"


if __name__ == "__main__":
    unittest.main()
