"""The hot path gate on small fixture dlls: planted work fails it, a clean one passes.

    python tools/test_check_hot_paths.py

The fixtures declare their own stand-ins for the Godot and Harmony types, so no game is needed.
"""
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import check_hot_paths as gate  # noqa: E402

STUBS = """
using System;
namespace Godot
{
    public class Node
    {
        public Node GetNode(string path) => this;
        public virtual void _Process(double delta) { }
    }
    public class SceneTree { public event Action? ProcessFrame; public void Fire() => ProcessFrame?.Invoke(); }
}
namespace HarmonyLib
{
    public class HarmonyPatch : Attribute { public HarmonyPatch(Type type, string name) { } }
}
"""

# {tick}, {live}, {tip} and {process} are where a case plants its work.
MOD = """
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
namespace Fixture
{
    public static class AdviceButton
    {
        private sealed class Provider(Func<bool> live) { public Func<bool> Live { get; } = live; }
        private static readonly List<Provider> Providers = new();
        public static void Offer(Node screen, Func<bool> live) => Providers.Add(new Provider(live));
        public static void Hook(SceneTree tree) => tree.ProcessFrame += Tick;
        private static void Tick() { foreach (var p in Providers) p.Live(); }
    }
    public static class Screen
    {
        // Passes its own live argument on, as a shared helper does.
        private static void Offer(Node screen, Func<bool> live) => AdviceButton.Offer(screen, live);

        public static void Open(Node screen, SceneTree tree)
        {
            File.ReadAllText("once, when the screen opens");
            void Hold() { Helper.Tick(screen); }
            tree.ProcessFrame += Hold;
            Offer(screen, () => { {live} return true; });
        }
    }
    public static class Helper
    {
        public static void Tick(Node screen) { Deeper(screen); }
        private static void Deeper(Node screen) { {tick} }
    }
    public class Mark : Node { public override void _Process(double delta) { {process} } }
    public class HoverTipSet { }
    [HarmonyLib.HarmonyPatch(typeof(HoverTipSet), "Init")]
    public static class TipPatch { public static void Prefix(Node screen) { {tip} } }
    {extra}
}
"""

PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net9.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup>
</Project>
"""


class HotPathGate(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory()
        cls.gate = gate.tool()
        cls.count = 0

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def run_gate(self, allow=None, require="processframe,live,hovertip", **plant):
        type(self).count += 1
        folder = Path(self.tmp.name) / str(self.count)
        folder.mkdir()
        source = MOD
        for slot in ("tick", "live", "tip", "process", "extra"):
            source = source.replace("{" + slot + "}", plant.get(slot, ""))
        (folder / "Stubs.cs").write_text(STUBS, "utf-8")
        (folder / "Mod.cs").write_text(source, "utf-8")
        (folder / "Fixture.csproj").write_text(PROJECT, "utf-8")
        gate.build(folder / "Fixture.csproj")
        path = None
        if allow is not None:
            path = folder / "allow.json"
            path.write_text(json.dumps(allow), "utf-8")
        return gate.check(folder / "bin" / "Release" / "net9.0" / "Fixture.dll", path, require, self.gate)

    def test_clean_passes(self):
        code, report = self.run_gate()
        self.assertEqual(code, 0, report)

    def test_file_read_two_calls_deep(self):
        code, report = self.run_gate(tick='File.ReadAllText("x");')
        self.assertEqual(code, 1, report)
        self.assertIn("FORBIDDEN file: File.ReadAllText in Helper.Deeper (Mod.cs:", report)
        self.assertIn("chain: Screen.Open.Hold -> Helper.Tick -> Helper.Deeper", report)

    def test_node_search_inside_a_lambda(self):
        code, report = self.run_gate(live='Func<Node> lookup = () => screen.GetNode("a"); lookup();')
        self.assertEqual(code, 1, report)
        self.assertIn("FORBIDDEN search: Node.GetNode in Screen.Open.lambda", report)
        self.assertIn("live Screen.Open.lambda", report)
        # The ProcessFrame handler reaches it too, through the provider's stored delegate.
        self.assertIn("processframe AdviceButton.Tick", report)

    def test_hover_tip_patch_and_process_override(self):
        code, report = self.run_gate(tip='Directory.Exists("x");',
                                     process='typeof(Mark).GetMethod("x");')
        self.assertEqual(code, 1, report)
        self.assertIn("file: Directory.Exists in TipPatch.Prefix", report)
        self.assertIn("reflection: Type.GetMethod in Mark._Process", report)

    def test_iterator_body_is_followed(self):
        code, report = self.run_gate(
            tick="foreach (var x in Lines.All()) { }",
            extra='public static class Lines { public static IEnumerable<string> All() '
                  '{ yield return File.ReadAllText("x"); } }')
        self.assertEqual(code, 1, report)
        self.assertIn("FORBIDDEN file: File.ReadAllText in Lines.All", report)

    def test_handler_that_cannot_be_traced_fails(self):
        code, report = self.run_gate(extra="public static class Lost { public static Action? Kept; "
                                           "public static void Hook(SceneTree t) => t.ProcessFrame += Kept; }")
        self.assertEqual(code, 1, report)
        self.assertIn("UNRESOLVED ROOT", report)

    def test_allowlist_needs_a_reason_and_a_match(self):
        entry = {"from": "Helper.Deeper", "to": "file: File.ReadAllText", "reason": "a reason"}
        code, report = self.run_gate([entry], tick='File.ReadAllText("x");')
        self.assertEqual(code, 0, report)
        code, report = self.run_gate([{**entry, "reason": " "}], tick='File.ReadAllText("x");')
        self.assertEqual(code, 1, report)
        self.assertIn("NO REASON", report)
        code, report = self.run_gate([entry])
        self.assertEqual(code, 1, report)
        self.assertIn("STALE ALLOWLIST", report)

    def test_a_kind_of_root_going_missing_fails(self):
        code, report = self.run_gate(require="processframe,draw")
        self.assertEqual(code, 1, report)
        self.assertIn("NO ROOTS: no draw root", report)


if __name__ == "__main__":
    unittest.main()
