"""Tests for the per-frame and per-hover guard (tools/check_per_frame.py): python -m unittest tools.test_check_per_frame

Each test copies SlayMyStatsCode/ and the baseline to a temp folder, adds one thing and expects the guard to fail."""
import json
import shutil
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_per_frame as guard  # noqa: E402


class PerFrameGuard(unittest.TestCase):
    def setUp(self):
        tmp = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, tmp, True)
        self.code, self.baseline = tmp / "code", tmp / "baseline.json"
        shutil.copytree(guard.CODE, self.code)
        shutil.copyfile(guard.BASELINE, self.baseline)

    def add(self, name, text):
        with open(self.code / name, "a", encoding="utf-8") as f:
            f.write("\n" + text + "\n")

    def failures(self):
        return guard.check(self.code, self.baseline)[0]

    def assert_fails(self, *words):
        found = self.failures()
        self.assertEqual(len(found), 1, found)
        for word in words:
            self.assertIn(word, found[0])

    def test_this_tree_passes(self):
        self.assertEqual(self.failures(), [])

    def test_new_process_frame_in_a_new_file(self):
        self.add("Fresh.cs", "class Fresh { void Hook(SceneTree t) { t.ProcessFrame += Tick; } }")
        self.assert_fails("ENTRY POINT", "Fresh.cs", "ProcessFrame +=")

    def test_one_more_in_a_baselined_file(self):
        self.add("MapAdvicePatch.cs", "class More { void Hook(SceneTree t) { t.ProcessFrame\n += Tick; } }")
        self.assert_fails("ENTRY POINT", "MapAdvicePatch.cs", "ProcessFrame +=")

    def test_each_kind_of_entry_point(self):
        for kind, source in {
            "_Process(": "public override void _Process(double d) { }",
            "_PhysicsProcess(": "public override void _PhysicsProcess(double d) { }",
            "_Draw(": "public override void _Draw() { }",
            "_Input(": "public override void _Input(InputEvent e) { }",
            "_GuiInput(": "public override void _GuiInput(InputEvent e) { }",
            "_UnhandledInput(": "public override void _UnhandledInput(InputEvent e) { }",
            "Connect( ProcessFrame": "tree.Connect(SceneTree.SignalName.ProcessFrame, Callable.From(F));",
            "FocusEntered +=": "x.FocusEntered += F;",
            "ToSignal( ProcessFrame": "await ToSignal(tree, SceneTree.SignalName.ProcessFrame);",
            "MouseEntered +=": "x.MouseEntered += F;",
            ".Draw +=": "x.Draw += F;",
            "GuiInput +=": "x.GuiInput += F;",
            "Timeout +=": "x.Timeout += F;",
            "hover-tip patch": "[HarmonyPatch(typeof(NHoverTipSet), \"Init\")] class P { }",
        }.items():
            with self.subTest(kind):
                (self.code / "Fresh.cs").write_text(source, "utf-8")
                self.assert_fails("ENTRY POINT", "Fresh.cs", kind)

    def test_signal_named_by_string(self):
        (self.code / "Fresh.cs").write_text('class F { void H() { tree.Connect("process_frame", c); } }', "utf-8")
        self.assert_fails("ENTRY POINT", "Fresh.cs", "Connect( ProcessFrame")

    def test_each_read_token(self):
        for token, source in {
            "Directory.": "Directory.Exists(p);",
            "FileAccess.": "FileAccess.Open(p, m);",
            "DirAccess.": "DirAccess.Open(p);",
            "JsonNode.Parse": "JsonNode.Parse(t);",
        }.items():
            with self.subTest(token):
                (self.code / "Fresh.cs").write_text("x.Timeout += F; " + source, "utf-8")
                found = self.failures()
                self.assertTrue(any("NEW READ" in f and f"`{token}`" in f for f in found), found)

    def edit_live_run(self, old, new):
        path = self.code / "LiveRun.cs"
        text = path.read_text("utf-8")
        self.assertIn(old, text)
        path.write_text(text.replace(old, new), "utf-8")

    def test_settings_read_on_every_ask_again(self):
        self.edit_live_run("Settings => _cache?.Get();", "Settings => _settings?.Invoke();")
        found = self.failures()
        self.assertTrue(any("`Settings` must be" in f for f in found), found)
        self.assertTrue(any("outside the SettingsCache loader" in f for f in found), found)

    def test_raw_reader_called_elsewhere_in_live_run(self):
        self.add("LiveRun.cs", "class More { object O => _settings!(); }")
        found = self.failures()
        self.assertTrue(any("outside the SettingsCache loader" in f for f in found), found)

    def test_new_read_token_in_a_file_with_an_entry_point(self):
        self.add("MapAdvicePatch.cs", "class More { bool B => ModFiles.Exists(\"x\"); }")
        self.assert_fails("NEW READ", "MapAdvicePatch.cs", "ModFiles.")

    def test_one_more_of_a_baselined_token(self):
        self.add("BotNet/BotNetLive.cs", "class More { bool B => ModFiles.Exists(\"x\"); }")
        self.assert_fails("NEW READ", "BotNet/BotNetLive.cs", "ModFiles.")

    def test_settings_reader_in_a_file_with_an_entry_point(self):
        self.add("StrengthMark.cs", "class More { object O => _settings(); }")
        self.assert_fails("NEW READ", "StrengthMark.cs", "_settings")

    def test_config_read_outside_the_allowed_files(self):
        for call in ("DisplaySettings.Read(", "UploadSettings.Read(", "ConfigEditor.Read("):
            with self.subTest(call):
                (self.code / "Fresh.cs").write_text(f"class Fresh {{ object O => {call}p, l); }}", "utf-8")
                self.assert_fails("CONFIG READ", "Fresh.cs", call)

    def test_comments_and_strings_are_not_hits(self):
        self.add("Fresh.cs", "// t.ProcessFrame += Tick; DisplaySettings.Read(\nclass F { string S = \"x.Draw += y\"; }")
        self.assertEqual(self.failures(), [])

    def test_entry_without_a_note(self):
        data = json.loads(self.baseline.read_text("utf-8"))
        data["entry_points"]["MapAdvicePatch.cs"]["ProcessFrame +="]["note"] = " "
        self.baseline.write_text(json.dumps(data), "utf-8")
        self.assert_fails("NO NOTE", "MapAdvicePatch.cs")


if __name__ == "__main__":
    unittest.main()
