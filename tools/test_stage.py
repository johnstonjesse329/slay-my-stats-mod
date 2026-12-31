"""workshop/stage.ps1's limit-check gate, on a throwaway copy with stand-in commands; no game, network or AWS.
usage: python tools/test_stage.py (Windows with PowerShell 7)"""
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

STAGE = Path(__file__).resolve().parent.parent / "workshop" / "stage.ps1"
ALIAS = "@echo Python was not found; run without arguments to install from the Microsoft Store\n@exit /b 9009\n"
REAL = f'@"{sys.executable}" %*\n'


@unittest.skipUnless(os.name == "nt" and shutil.which("pwsh"), "needs Windows and pwsh")
class Gate(unittest.TestCase):
    def stage(self, gate_exit, python3=ALIAS, python=REAL):
        """(output, whether what was staged earlier is still there)."""
        repo = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, repo, True)
        for path, text in (("SlayMyStats.json", '{"version": "v0.0.1"}'),
                           ("tools/perf_stamp.py", f"print('gate ran')\nraise SystemExit({gate_exit})\n"),
                           ("workshop/content/old.dll", ""), ("workshop/.uploader/ModUploader.exe", ""),
                           ("bin/python3.cmd", python3), ("bin/python.cmd", python),
                           ("bin/aws.cmd", "@exit /b 1\n")):  # the first step past the gate: stops the script there
            (repo / path).parent.mkdir(parents=True, exist_ok=True)
            (repo / path).write_text(text)
        shutil.copy(STAGE, repo / "workshop/stage.ps1")
        path = os.pathsep.join([str(repo / "bin"), os.path.join(os.environ["SystemRoot"], "System32")])
        done = subprocess.run([shutil.which("pwsh"), "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                               str(repo / "workshop/stage.ps1"), "-Uploads", "On"],
                              env={**os.environ, "PATH": path}, capture_output=True, text=True, timeout=120)
        return done.stdout + done.stderr, (repo / "workshop/content/old.dll").exists()

    def test_store_alias_is_passed_over(self):
        out, kept = self.stage(0)
        self.assertIn("ModIngestFunctionUrl", out)
        self.assertTrue(kept)

    def test_refusal_clears_what_was_staged(self):
        out, kept = self.stage(3)
        self.assertIn("has not passed", out)
        self.assertFalse(kept)

    def test_a_gate_that_cannot_run_keeps_what_was_staged(self):
        for out, kept in (self.stage(1), self.stage(0, python=ALIAS)):
            self.assertIn("nothing was staged", out)
            self.assertTrue(kept, out)


if __name__ == "__main__":
    unittest.main()
