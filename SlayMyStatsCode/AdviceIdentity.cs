using System.Security.Cryptography;
using System.Text;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which advice a build gives: the built-in rules revision (<see cref="Rev"/>, from data/advice.json) and a fingerprint
/// of the code and rules that can change a suggestion (<see cref="Build"/>). Both go in the help log and in the replay
/// output, so two calls or two replays can be told apart. <see cref="Build"/> is a checked-in constant; the Probe
/// "adviceid" test recomputes it from <see cref="Files"/> and fails when the code changed without a new constant, or
/// the constant changed without a new rev (the rev bump rule: a new rev in data/advice.json and a new History line). No Godot or game code.
/// </summary>
public static class AdviceIdentity
{
    /// <summary>Advice rev -> fingerprint, oldest first. A new rev needs a new fingerprint and the other way round.
    /// Add the new pair at the end; never edit an old one.</summary>
    public static readonly IReadOnlyList<(int Rev, string Build)> History =
    [
        (18, "3d17a75479de"),
        (19, "39292fce5b19"),
        (20, "76f9f5d04339"),
        (21, "672264a1352e"),
        (22, "d166ef634b6c"),
        (23, "57918c606143"),
        (24, "1bd081d1f2e8"),
        (25, "3467bfa0b60a"),
        (26, "7e53cd623665"),
        (27, "242b0896a4b4"),
        (28, "7a3a821c6b87"),
        (29, "c76174fe9002"),
        (30, "173d587aafb5"),
        (31, "9565b127a418"),
        (32, "fb9c92bfe767"),
        (33, "94e2fe8833b8"),
        (34, "6934a036a64a"),
        (35, "80cc9aee5127"),
        (36, "b94fb7228277"),
        (37, "059792240e1f"),
        (38, "aa15093e4589"),
        (39, "93b37ff3f86f"),
        (40, "e852662c7ad1"),
        (41, "b5e5985784ba"),
        (42, "3e2ce4eeecbc"),
        (45, "4d8f46b16fb3"),
        (46, "7167483964bd"),
        (47, "7c7400485def"),
        (48, "3ef3b5cc3af1"),
        (49, "84b4dead52e5"),
        (50, "77efde5e2046"),
        (51, "ef690ceb7b11"),
        (52, "c6662519fd3d"),
        (53, "9a9e20def83e"),
        (54, "63c6571f4cfa"),
        (55, "34fe0ac8c70a"),
        (56, "e23d9a6d8b1e"),
        (57, "8bee4af00841"),
        (58, "6b5d3b194e45"),
        (59, "20455452affe"),
    ];

    /// <summary>The fingerprint of the advice code and rules in this build (the newest history entry).</summary>
    public static string Build => History[^1].Build;

    /// <summary>The revision of the built-in advice file.</summary>
    public static int Rev => Advice.Builtin.Rev;

    /// <summary>Every file whose contents can change a suggestion, relative to the repository root: the judging, marking,
    /// model, rules, shop, skip, map and tip code, the shared helpers they read, the screen patches that call them
    /// and the built-in advice file. Logging and upload code is not here.</summary>
    public static readonly IReadOnlyList<string> Files =
    [
        "data/advice.json",
        "data/ancients.json",
        "data/mimic.json",
        "SlayMyStatsCode/AncientAdvicePatch.cs",
        "SlayMyStatsCode/AncientPick.cs",
        "SlayMyStatsCode/ActReadingTip.cs",
        "SlayMyStatsCode/Advice.cs",
        "SlayMyStatsCode/CardAdvicePatch.cs",
        "SlayMyStatsCode/CardGridAdvicePatch.cs",
        "SlayMyStatsCode/CardSelectAdvicePatch.cs",
        "SlayMyStatsCode/CardJudge.cs",
        "SlayMyStatsCode/EventRates.cs",
        "SlayMyStatsCode/JobConditions.cs",
        "SlayMyStatsCode/JobGate.cs",
        "SlayMyStatsCode/Mimic.cs",
        "SlayMyStatsCode/LateBar.cs",
        "SlayMyStatsCode/MapAdvicePatch.cs",
        "SlayMyStatsCode/PackData.cs",
        "SlayMyStatsCode/PathHints.cs",
        "SlayMyStatsCode/PickMarks.cs",
        "SlayMyStatsCode/PickModel.cs",
        "SlayMyStatsCode/PickReasons.cs",
        "SlayMyStatsCode/PickStore.cs",
        "SlayMyStatsCode/Rates.cs",
        "SlayMyStatsCode/Ruler.cs",
        "SlayMyStatsCode/ShopAdvicePatch.cs",
        "SlayMyStatsCode/ShopBudget.cs",
        "SlayMyStatsCode/ShopRules.cs",
        "SlayMyStatsCode/SourceGate.cs",
        "SlayMyStatsCode/Strength.cs",
        "SlayMyStatsCode/StrengthMark.cs",
        "SlayMyStatsCode/SuggestionWords.cs",
        "SlayMyStatsCode/Synergy.cs",
    ];

    /// <summary>The fingerprint of <see cref="Files"/> under <paramref name="root"/>: 12 hex characters of SHA-256 over each
    /// file's name and text (line endings made the same). A missing file is reported in <paramref name="missing"/>.</summary>
    public static string Compute(string root, out List<string> missing)
    {
        missing = [];
        using IncrementalHash h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string f in Files)
        {
            string path = Path.Combine(root, f);
            if (!File.Exists(path)) { missing.Add(f); continue; }
            string text = File.ReadAllText(path).Replace("\r\n", "\n");
            h.AppendData(Encoding.UTF8.GetBytes(f + "\n" + text + "\n"));
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()[..12];
    }
}
