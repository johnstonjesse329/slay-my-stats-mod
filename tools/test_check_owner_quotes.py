"""Tests for tools/check_owner_quotes.py: python -m unittest tools.test_check_owner_quotes"""

import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_owner_quotes as c  # noqa: E402

W = "ow" + "ner"  # kept apart so this file is not itself a hit


def hits(line: str) -> list[str]:
    return c.scan_text("x.cs", line)


class OwnerQuotes(unittest.TestCase):
    def test_quote_with_date_fails(self):
        self.assertTrue(hits(f'// Red is kept for the cards never worth suggesting ({W}, 2026-12-06: "Red reserved for ...")'))

    def test_cleaned_line_passes(self):
        self.assertEqual(hits("// Red is kept for the cards never worth suggesting."), [])

    def test_attribution_forms_fail(self):
        for line in (f"// the {W} said red", f"// Approved by the {W}.", f"// Draft, for the {W} to approve.",
                     f"// awaiting the {W}", f"// {W}'s draft rule", f'// {W} on Bury: "x"'):
            self.assertTrue(hits(line), line)

    def test_code_uses_pass(self):
        for line in (f"public Node Owner {{ get; }} = {W};", f"{W}.TreeExiting += () =>", "Rule = PickMarks.OwnerRule,",
                     f'"path":"{W}-rule",', f"card?.Owner.Creature", f"Withdraw({W});"):
            self.assertEqual(hits(line), [], line)

    def test_tuning_log_tracked_fails(self):
        self.assertTrue(c.check_files(["TUNING.md"], False))
        self.assertEqual(c.check_files(["README.md"], False) if Path("README.md").exists() else [], [])


if __name__ == "__main__":
    unittest.main()
