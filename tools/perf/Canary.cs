using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;

namespace SmsPerf;

/// <summary>
/// Methods that do a known number of counted operations every frame, in the three shapes the compiler and JIT treat
/// differently (a tiny wrapper, a lambda, a local function). The counters are only believed when they read exactly
/// this, so a counter that stopped working fails the run.
/// </summary>
internal static class Canary
{
    public sealed record Row(int X);
    public const string ResourcePath = "user://smsperf-canary.tres";
    public static Node? Node;
    public static Func<string, bool>? ModExists;
    public static Action? ModParse;
    private static readonly NMerchantInventory? Bare = MakeBare();
    private static string _field = "";

    private static NMerchantInventory? MakeBare()
    {
        try { return new NMerchantInventory(); }
        catch (Exception) { return null; }
    }

    /// <summary>Operations of each category one call of <see cref="Body"/> makes.</summary>
    public static readonly Dictionary<string, int> PerBody = new()
        { ["file"] = 3, ["store"] = 1, ["godotfile"] = 3, ["search"] = 3, ["slots"] = 1, ["reflection"] = 3, ["json"] = 3, ["copy"] = 1, ["parse"] = 1 };

    public const int Shapes = 3;

    public static void Tick()
    {
        Wrapper();
        Action lambda = () => Body();
        lambda();
        Local();
        void Local() => Body();
    }

    private static void Wrapper() => Body();

    private static void Body()
    {
        _ = System.IO.File.Exists("smsperf-none");
        _ = System.IO.Directory.Exists("smsperf-none");
        using (var stream = new System.IO.FileStream("release_info.json", FileMode.Open, System.IO.FileAccess.Read))
            _ = stream.ReadByte();
        _ = ModExists!("/ModStorage/smsperf-none");
        _ = Godot.FileAccess.FileExists("user://smsperf-none");
        _ = DirAccess.DirExistsAbsolute("user://smsperf-none");
        _ = ResourceLoader.Load<Resource>(ResourcePath);
        _ = Node!.GetNodeOrNull("smsperf-none");
        _ = Node.FindChild("smsperf-none", false, false);
        _ = Node.GetChildren();
        try { _ = Bare?.GetAllSlots().Count(); }
        catch (Exception) { /* an inventory with no slots throws; the call was still made */ }
        _ = Traverse.Create(typeof(Canary)).Field("_field");
        _ = AccessTools.Field(typeof(Canary), "_field");
        _ = typeof(Canary).GetField("_field", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        _ = JsonNode.Parse("{}");
        using var doc = JsonDocument.Parse("{}");
        _ = JsonSerializer.Deserialize<Row>("{\"X\":1}");
        _ = new JsonObject { ["synergy"] = null }.DeepClone();
        ModParse?.Invoke();
    }

    /// <summary>Does nothing: what it costs under the hooks is the hooks' own overhead.</summary>
    public static void Empty() { }

    /// <summary>Work moved off the main thread must still be seen.</summary>
    public static Task Deferred() => Task.Run(() => System.IO.File.Exists("smsperf-none"));
}
