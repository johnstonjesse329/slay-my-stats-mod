"""python -m unittest discover tools -p test_command_contract.py

`--help` of the install and check commands must print usage and nothing else: no network, no subprocess, no file
written. Runs the working-tree copies of the tracked files in a temp folder with sockets and process launches blocked."""
import hashlib
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
COMMANDS = ("install_local.py", "version.py", "check_game_log.py")
BLOCK = '''
import socket, subprocess
def _no(*a, **k):
    raise RuntimeError("blocked by the command contract test")
socket.socket.connect = socket.socket.connect_ex = _no
socket.create_connection = _no
subprocess.Popen.__init__ = _no
'''


def tree(base: Path) -> dict:
    return {p.relative_to(base).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest()
            for p in sorted(base.rglob("*")) if p.is_file()}


class HelpHasNoSideEffects(unittest.TestCase):
    def test_help(self):
        files = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT, capture_output=True, check=True).stdout
        work, hook = Path(tempfile.mkdtemp()), Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, work, True)
        self.addCleanup(shutil.rmtree, hook, True)
        for rel in filter(None, files.decode("utf-8").split("\0")):
            if (ROOT / rel).is_file():  # a tracked file deleted on disk is simply not part of the working tree
                (work / rel).parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(ROOT / rel, work / rel)
        (hook / "sitecustomize.py").write_text(BLOCK)
        env = {**os.environ, "PYTHONDONTWRITEBYTECODE": "1", "PYTHONPATH": str(hook)}
        before = tree(work)
        for cmd in COMMANDS:
            with self.subTest(cmd):
                r = subprocess.run([sys.executable, "-B", f"tools/{cmd}", "--help"], cwd=work, env=env,
                                   capture_output=True, text=True)
                self.assertEqual(r.returncode, 0, r.stderr)
                self.assertIn("usage:", r.stdout)
                self.assertEqual(tree(work), before)


if __name__ == "__main__":
    unittest.main()
