using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Card suggestions (PickAdvice), without the game.</summary>
public static class Advice
{
    /// <summary>Runs a fixture {"cases":[{char, targetAct, deck, offered, canSkip, expect:{raw, s, pop, f2, f1, f4}}]}
    /// and fails on any figure off by more than 1e-6 or any flag that differs. The data comes from the fixture's
    /// "data" or, failing that, an advice.json (or .gz) in the fixture's folder.</summary>
    public static int Parity(string file)
    {
        using JsonDocument fixture = JsonDocument.Parse(File.ReadAllText(file));
        byte[]? bytes = fixture.RootElement.TryGetProperty("data", out JsonElement inline)
            ? Encoding.UTF8.GetBytes(inline.GetRawText())
            : new[] { "advice.json", "advice.json.gz" }
                .Select(n => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, n))
                .Where(File.Exists).Select(File.ReadAllBytes).FirstOrDefault();
        AdviceData? data = bytes == null ? null : AdviceData.Parse(bytes);
        if (data == null)
        {
            Console.WriteLine("FAIL no usable advice data in the fixture or beside it");
            return 1;
        }

        int cases = 0, wrong = 0;
        foreach (JsonElement one in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            cases++;
            JsonElement expect = one.GetProperty("expect");
            List<string> found = [];
            AdviceResult? got = PickAdvice.Score(data, one.GetProperty("char").GetString()!,
                one.GetProperty("targetAct").GetInt32(),
                one.GetProperty("deck").EnumerateArray().Select(e => e.GetString()!),
                one.GetProperty("offered").EnumerateArray().Select(e => e.GetString()!).ToList(),
                one.GetProperty("canSkip").GetBoolean());
            if (got == null)
                found.Add("no result");
            else
            {
                void Numbers(string what, double[] have, JsonElement want)
                {
                    double[] list = want.EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    // The site's fixture lists raw/s for the offered cards only; the mod adds skip's 0 at the end.
                    if (have.Length == list.Length + 1 && Math.Abs(have[^1]) < 1e-12) have = have[..^1];
                    if (list.Length != have.Length) found.Add($"{what}: {have.Length} values not {list.Length}");
                    else
                        for (int i = 0; i < list.Length; i++)
                            if (Math.Abs(have[i] - list[i]) > 1e-6) found.Add($"{what}[{i}] {have[i]} not {list[i]}");
                }
                void Id(string what, string? have, JsonElement want)
                {
                    string? w = want.ValueKind == JsonValueKind.Null ? null : want.GetString();
                    if (have != w) found.Add($"{what} {have ?? "none"} not {w ?? "none"}");
                }
                Numbers("raw", got.Raw, expect.GetProperty("raw"));
                Numbers("s", got.S, expect.GetProperty("s"));
                Numbers("pop", got.Pop, expect.GetProperty("pop"));
                Id("f2", got.F2, expect.GetProperty("f2"));
                Id("f1", got.F1, expect.GetProperty("f1"));
                Id("f4", got.F4, expect.GetProperty("f4"));
            }
            if (found.Count == 0) continue;
            wrong++;
            Console.WriteLine($"FAIL case {cases}: {string.Join("; ", found)}");
        }
        Console.WriteLine($"advice: {cases - wrong} of {cases} cases pass.");
        return wrong == 0 ? 0 : 1;
    }

    private const string Tiny = """
        {"v":1,"tier":"A0-7","built":"2026-11-29","kSd":2.0,"threshold":1.0,"popGap":0.1,"cardPrior":10,"skipPrior":4,
         "chars":{"CHARACTER.C":{"lo":-1,"hi":1,"sd":0.5,"mc":0.3,"skipRate":0.2,
                                 "skip":{"1":[2,8]},"cards":{"A":[10,20]}}},
         "pairs":{"A":{"d1":0.5,"d2":0.5},
                  "B":{"d1":-0.8,"d2":-0.9},
                  "B2":{"d1":-0.8,"d2":-0.9}}}
        """;

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string name, bool pass)
        {
            ok &= pass;
            Console.WriteLine($"{(pass ? "ok  " : "FAIL")} advice: {name}");
        }
        bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;

        AdviceData data = AdviceData.Parse(Encoding.UTF8.GetBytes(Tiny))!;
        AdviceResult? Score(string[] deck, string[] offered, bool skip, int act = 1, string who = "CHARACTER.C") =>
            PickAdvice.Score(data, who, act, deck, offered, skip);
        string[] both = ["d1", "d2", "d1"];

        // A: raw 1.0, B: -1.7 clamped to -1, Z: unknown card = 0.
        AdviceResult r = Score(both, ["A", "B", "Z"], false)!;
        Check("raw sums the distinct deck ids, clamps and divides by sd",
            Near(r.Raw[0], 1.0) && Near(r.Raw[1], -1.7) && Near(r.Raw[2], 0) &&
            Near(r.S[0], 2) && Near(r.S[1], -2) && Near(r.S[2], 0));
        Check("a missing card takes the character mean pick rate; a known one is shrunk",
            Near(r.Pop[0], (10 + 10 * 0.3) / 30) && Near(r.Pop[1], 0.3) && Near(r.Pop[2], 0.3));
        Check("lowest by deck fit is flagged by F2", r.F2 == "B");
        Check("two options tied for lowest popularity flag no F1 (so F4 stands)", r.F1 == null && r.F4 == "B");

        r = Score(both, ["A", "B"], true)!;
        Check("with skip: skip is last, s 0, pop from the act's skip rate",
            r.S.Length == 3 && Near(r.S[2], 0) && Near(r.Pop[2], (2 + 4 * 0.2) / (8 + 4)));
        Check("with skip: F1 can be the skip itself, and F4 is still the card",
            r.F1 == PickAdvice.Skip && r.F2 == "B" && r.F4 == "B");
        Check("an act with no skip counts: the character skip rate stands in",
            Near(Score(both, ["A", "B"], true, act: 2)!.Pop[2], 0.2));

        r = Score(both, ["A", "B"], false)!;
        Check("the same option flagged by both F2 and F1 gives no F4", r.F2 == "B" && r.F1 == "B" && r.F4 == null);

        Check("two cards tied for the lowest give no F2", Score(both, ["B", "B2", "A"], false)!.F2 == null);
        Check("a skip tied with the lowest card gives no flag", Score(["d1"], ["Z", "A"], true)!.F2 == null);
        Check("a skip that is the lowest gives no flag", Score(both, ["A"], true)!.F2 == null);
        Check("a single card and no skip gives no flag", Score(both, ["B"], false) is { F2: null, F1: null, F4: null });

        r = Score([], ["A", "B"], false)!;
        Check("an empty deck: all zero, tied, no F2; F1 can still stand",
            Near(r.Raw[0], 0) && Near(r.Raw[1], 0) && r.F2 == null && r.F1 == "B" && r.F4 == null);
        Check("a character not in the data gives nothing", Score(both, ["A"], false, who: "CHARACTER.X") == null);
        Check("a bare character id works too", Score(both, ["A", "B"], false, who: "C") != null);
        Check("a gap under the threshold gives no F2",
            PickAdvice.Score(AdviceData.Parse(Encoding.UTF8.GetBytes(Tiny.Replace("\"threshold\":1.0", "\"threshold\":4.5")))!,
                "CHARACTER.C", 1, both, ["A", "B"], false)!.F2 == null);

        byte[] plain = Encoding.UTF8.GetBytes(Tiny);
        MemoryStream zipped = new();
        using (GZipStream zip = new(zipped, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(plain);
        Check("data parses plain and gzipped, and rubbish gives null",
            AdviceData.Parse(plain) != null && AdviceData.Parse(zipped.ToArray()) != null &&
            AdviceData.Parse(Encoding.UTF8.GetBytes("nope")) == null &&
            AdviceData.Parse(Encoding.UTF8.GetBytes("{\"v\":2}")) == null);

        Console.WriteLine(ok ? "Advice self-test passed." : "Advice self-test FAILED.");
        return ok ? 0 : 1;
    }
}
