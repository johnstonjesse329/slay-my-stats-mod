"""python -m unittest discover tools -p test_whats_at.py"""
import contextlib
import io
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

import whats_at

TOOL = str(Path(__file__).parent / "whats_at.py")
ENV = {"GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.com",
       "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@example.com"}


def git(cwd, *args, date=None):
    env = {**os.environ, **ENV}
    if date:
        env["GIT_COMMITTER_DATE"] = env["GIT_AUTHOR_DATE"] = f"{date} +0000"
    return subprocess.run(["git", *args], cwd=cwd, env=env, check=True, capture_output=True,
                          text=True).stdout.strip()


def run(cwd, *args):
    r = subprocess.run([sys.executable, TOOL, *args], cwd=cwd, capture_output=True, text=True)
    return r.returncode, r.stdout


class Base(unittest.TestCase):
    def setUp(self):
        self.dir = Path(tempfile.mkdtemp())
        self.origin = self.dir / "origin.git"
        self.clone = self.dir / "clone"
        git(self.dir, "init", "--quiet", "--bare", "-b", "main", str(self.origin))
        git(self.dir, "clone", "--quiet", str(self.origin), str(self.clone))
        self.commit("a.txt", "2026-01-01T00:00:00")
        git(self.clone, "push", "--quiet", "origin", "HEAD:main")

    def commit(self, name, date):
        (self.clone / name).write_text(name)
        git(self.clone, "add", name)
        git(self.clone, "commit", "--quiet", "-m", name, date=date)
        return git(self.clone, "rev-parse", "HEAD")


class Branch(Base):
    def test_stale_local_main(self):
        other = self.dir / "other"
        git(self.dir, "clone", "--quiet", str(self.origin), str(other))
        (other / "newfile").write_text("x")
        git(other, "add", "newfile")
        git(other, "commit", "--quiet", "-m", "new")
        git(other, "push", "--quiet", "origin", "HEAD:main")
        new = git(other, "rev-parse", "HEAD")
        code, out = run(self.clone, "main", "--has", "newfile", "--has", "nope")
        self.assertEqual(code, 0)
        self.assertIn(f"origin/main at {new} (fetched ", out)
        self.assertIn("present: newfile", out)
        self.assertIn("absent: nope", out)
        code, out = run(self.clone, "main", "--grep", "^x$")
        self.assertIn(f"{new}:newfile:1:x", out)

    def test_offline_does_not_use_cache(self):
        git(self.clone, "fetch", "--quiet", "origin")
        git(self.clone, "remote", "set-url", "origin", str(self.dir / "nonexistent.git"))
        code, out = run(self.clone, "main")
        self.assertEqual(code, 3)
        self.assertTrue(out.startswith("UNVERIFIED:"), out)
        self.assertIn("fatal:", out)

    def test_unknown_branch(self):
        code, out = run(self.clone, "nope")
        self.assertEqual(code, 3)
        self.assertTrue(out.startswith("UNVERIFIED:"), out)

    def test_usage(self):
        self.assertEqual(run(self.clone, "--bogus")[0], 2)
        self.assertEqual(run(self.clone, "live", "--has", "x")[0], 2)


class Live(Base):
    def live(self, steam):
        old = os.getcwd()
        os.chdir(self.clone)
        out = io.StringIO()
        try:
            with contextlib.redirect_stdout(out):
                code = whats_at.main(["live"], steam=steam)
        finally:
            os.chdir(old)
        return code, out.getvalue()

    def test_match_by_date(self):
        shas = {}
        for tag, date in (("v0.0.1", "2026-02-01T00:00:00"), ("v0.0.2", "2026-03-01T00:00:00"),
                          ("v0.0.3-test.1", "2026-03-10T00:00:00"), ("v0.0.3", "2026-04-01T00:00:00")):
            shas[tag] = self.commit(tag + ".txt", date)
            git(self.clone, "tag", tag)
        git(self.clone, "push", "--quiet", "origin", "--tags")
        # between v0.0.2 and v0.0.3-test.1 -> older release
        code, out = self.live(lambda item: 1773000000)  # 2026-03-08
        self.assertEqual(code, 0, out)
        self.assertIn(f"newest release tag at or before then: v0.0.2 ({shas['v0.0.2']})", out)
        # after the test tag: the test tag is still ignored
        code, out = self.live(lambda item: 1773300000)  # 2026-03-12
        self.assertIn("v0.0.2 (", out)
        self.assertNotIn("test", out)

    def test_api_failure(self):
        def fail(item):
            raise whats_at.Unverified("Steam API: down")
        code, out = self.live(fail)
        self.assertEqual(code, 3)
        self.assertTrue(out.startswith("UNVERIFIED:"), out)


if __name__ == "__main__":
    unittest.main()
