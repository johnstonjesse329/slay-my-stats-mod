"""The shop log's hooks stay one-off events: python -m unittest tools.test_shop_log

The shop shelf is read once when a shop is created and once per purchase. This keeps ShopLogPatch.cs free of per-frame,
per-hover and input entry points, and the shelf reader called from those two hooks only."""
import re
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_per_frame as guard  # noqa: E402

PATCH = "ShopLogPatch.cs"
READER = r"\bShopShelf\s*\.\s*Read\b"


def classes(text):
    """{class name: its source}, cut at each class declaration."""
    parts = re.split(r"\bclass\s+(\w+)", text)
    return dict(zip(parts[1::2], parts[2::2]))


class ShopHooks(unittest.TestCase):
    def test_no_per_frame_entry_point(self):
        for name in (PATCH, "ShopLog.cs", "ShopShelf.cs"):
            self.assertEqual(guard.find(guard.ENTRY_POINTS, guard.source(guard.CODE / name)), {}, name)

    def test_shelf_is_read_from_the_open_and_purchase_hooks_only(self):
        calls = {p.name: len(re.findall(READER, guard.source(p))) for p in guard.CODE.rglob("*.cs")}
        self.assertEqual({name: n for name, n in calls.items() if n}, {PATCH: 2})
        by_class = {name: len(re.findall(READER, body)) for name, body in classes(guard.source(guard.CODE / PATCH)).items()}
        self.assertEqual({name: n for name, n in by_class.items() if n}, {"ShopOpenPatch": 1, "ShopBoughtPatch": 1})

    def test_the_log_asks_for_a_shelf_only_when_opening_and_buying(self):
        text = guard.source(guard.CODE / "ShopLog.cs")
        self.assertEqual(len(re.findall(r"\bshelf\s*\(\s*\)", text)), 2)


if __name__ == "__main__":
    unittest.main()
