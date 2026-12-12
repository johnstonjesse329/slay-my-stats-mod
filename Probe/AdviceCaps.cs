using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test fixture: the built-in advice file with the two bar caps (SkipMinChance, PaysOffMaxBars) explicitly off, for asserts about
/// the rules before the caps. A missing key would fall back to the built-in file's value, so the off form is -1 (the code reads a negative as off).
/// Put the built-in file back with <c>Advice.Use(null)</c>.</summary>
public static class AdviceCaps
{
    public static AdviceFile Off()
    {
        JsonObject root = (JsonObject)JsonNode.Parse(SlayMyStats.SlayMyStatsCode.Advice.Builtin.Root.ToJsonString())!;
        root["SkipMinChance"] = -1;
        root["PaysOffMaxBars"] = -1;
        root["rev"] = 1000;
        return AdviceFile.Parse(Encoding.UTF8.GetBytes(root.ToJsonString()))!;
    }
}
