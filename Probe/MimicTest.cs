using System.IO.Compression;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the mimic (<see cref="Mimic"/>, data/mimic.json), a local test option: the scorer against the reference
/// scorer's answers on real screens (fixtures/mimic_parity.jsonl.gz, written by tools/mimic_fixture.py), the row built from
/// game-style ids, and when the mimic speaks. Run as <c>SlayMyStatsProbe mimic</c>; also part of "advice". The screen hook itself
/// needs the game and is not run here.</summary>
public static class MimicTest
{
    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }
        ok &= SelfTest(Check);
        Console.WriteLine(ok ? "mimic: all passed" : "mimic: FAILED");
        return ok ? 0 : 1;
    }

    public static bool SelfTest(Action<string, bool> check)
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            check(what, passed);
            ok &= passed;
        }

        Mimic? table = Mimic.Builtin;
        Check("the table is built in and loads", table != null);
        if (table == null) return false;
        string[] six = ["IRONCLAD", "DEFECT", "SILENT", "NECROBINDER", "FOOL", "REGENT"];
        Check("it has a table and a cut for each of the six characters", six.All(table.Has) && table.Characters.Count() == 6);
        Check($"it has a data hash ({table.Hash})", table.Hash.Length == 12);
        Check("a file that isn't the table does not load", Mimic.Parse("not json") == null && Mimic.Parse("{}") == null);

        Parity(table, six, Check);
        RowBuilder(Check);
        Decisions(table, Check);
        return ok;
    }

    private static void Parity(Mimic table, string[] six, Action<string, bool> Check)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "fixtures", "mimic_parity.jsonl.gz");
        Check("the parity fixture is next to the probe", File.Exists(path));
        if (!File.Exists(path)) return;
        Dictionary<string, (int Screens, double Worst, int Same, double WorstP)> seen = [];
        using (StreamReader reader = new(new GZipStream(File.OpenRead(path), CompressionMode.Decompress)))
        {
            for (string? line; (line = reader.ReadLine()) != null;)
            {
                if (line.Length == 0) continue;
                using JsonDocument doc = JsonDocument.Parse(line);
                JsonElement e = doc.RootElement;
                string ch = e.GetProperty("character").GetString()!;
                MimicRow row = MimicRow.FromJson(e.GetProperty("row"));
                MimicCall call = table.Pick(ch, row);
                double[] want = e.GetProperty("probs").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                double worst = call.Probs.Count == want.Length ? call.Probs.Zip(want, (a, b) => Math.Abs(a - b)).Max() : double.PositiveInfinity;
                bool same = call.Choice == e.GetProperty("choice").GetInt32();
                double dp = Math.Abs(call.P - e.GetProperty("p").GetDouble());
                bool cut = Math.Abs(call.Cut - e.GetProperty("cut").GetDouble()) == 0;
                (int n, double w, int s, double wp) = seen.GetValueOrDefault(ch);
                seen[ch] = (n + 1, Math.Max(w, cut ? worst : double.PositiveInfinity), s + (same ? 1 : 0), Math.Max(wp, dp));
            }
        }
        foreach (string ch in six)
        {
            (int n, double worst, int same, double wp) = seen.GetValueOrDefault(ch);
            Check($"parity {ch}: {n} screens, largest probability difference {worst:0.0e+0}, same choice {same}/{n}",
                n >= 150 && worst < 1e-9 && wp < 1e-9 && same == n);
        }
    }

    private static void RowBuilder(Action<string, bool> Check)
    {
        // Game-style ids with levels; the deck unsorted, with an upgraded card, a +2 card and a name that sorts by code point.
        MimicRow row = MimicRow.From(2, 23, 41, 80, 175,
            [("CARD.DAGGER_THROW", 0), ("CARD.NEUTRALIZE", 1)],
            [("CARD.STRIKE_SILENT", 0), ("CARD.NEUTRALIZE", 1), ("CARD.ABRASIVE", 2), ("CARD.AB_C", 0), ("CARD.ABZ", 0),
             ("CARD.DEFEND_SILENT", 0), ("CARD.NEUTRALIZE", 0), ("CARD.ABRASIVE", 0), ("CARD.WRAITH_FORM", 12)],
            ["RELIC.RING_OF_THE_SNAKE", "RELIC.BOOMING_CONCH"], true, 7, [0.1, 0.2], 0.5, ["Plain", "Need"], new(-1, 1));
        string[] deck = ["ABRASIVE", "ABRASIVE+2", "ABZ", "AB_C", "DEFEND_SILENT", "NEUTRALIZE", "NEUTRALIZE+", "STRIKE_SILENT", "WRAITH_FORM+12"];
        Check("row: ids lose their prefix, levels become + and +n, the deck is sorted by code point",
            row.Deck.SequenceEqual(deck) && row.Cards.SequenceEqual(["DAGGER_THROW", "NEUTRALIZE"]) && row.Upg.SequenceEqual([0, 1]) &&
            row.Relics.SequenceEqual(["RING_OF_THE_SNAKE", "BOOMING_CONCH"]) && row.Screen == "fight_reward" && row.NFights == 7);
        MimicRow after = MimicRow.From(1, 2, 3, 4, 5, [("CARD.X", 0)], [], [], false, 0, null, null, null, null);
        Check("row: not after a fight is an event reward; an empty deck stays empty", after.Screen == "event_reward" && after.Deck.Count == 0);
        Check("row: the JSON has the training run's field names",
            row.ToJson().ToJsonString(MimicRow.Plain).StartsWith("{\"act\":2,\"floor\":23,\"hp\":41,\"max_hp\":80,\"gold\":175,\"cards\":[\"DAGGER_THROW\",\"NEUTRALIZE\"],\"upg\":[0,1],\"deck\":[\"ABRASIVE\",\"ABRASIVE+2\"", StringComparison.Ordinal) &&
            row.ToJson().ToJsonString(MimicRow.Plain).EndsWith("\"states\":[\"Plain\",\"Need\"],\"sugg\":{\"card\":-1,\"bars\":1}}", StringComparison.Ordinal));
    }

    private static void Decisions(Mimic builtin, Action<string, bool> Check)
    {
        // A table of its own: A, B and Skip all score 0 (a third each; the first wins the tie), the cut is that third.
        // The Skip table scores Skip high instead.
        string Json(double cut, string weights) => "{\"cuts\":{\"X\":" + cut.ToString("R", System.Globalization.CultureInfo.InvariantCulture) +
            "},\"solves\":{\"damage\":[\"CARD.A\"]},\"chars\":{\"X\":{\"features\":[\"c:id=A\",\"s:bias\"],\"weights\":" + weights + "}}}";
        double third = 1.0 / 3.0;
        MimicRow row = MimicRow.From(1, 5, 50, 70, 100, [("CARD.A", 0), ("CARD.B", 0)], [("CARD.STRIKE_X", 0)], [], true, 2, null, null, null, null);
        Suggestion native = new(1, 3, 0.9, [0.1, 0.9], 0.2, 123);

        Mimic? even = Mimic.Parse(Json(third, "[0,0]"));
        MimicCall? at = Mimic.Decide(even, true, "X", row);
        Check($"a tie goes to the first option: choice {at?.Choice}, p {at?.P:0.0000}", at is { Choice: 0 } && at.P == third);
        Check("p exactly at the cut speaks; the suggestion is the mimic's card at 2 bars (p under 0.90), with the native take and skip kept",
            at is { Speaks: true } && Mimic.Replace(native, at) is { Card: 0, Bars: 2, Path: "mimic", Skip: 0.2, ModelBuilt: 123 } r1 &&
            r1.Confidence == third && r1.Take.SequenceEqual([0.1, 0.9]));
        MimicCall sure = new(0, Mimic.SureP, [Mimic.SureP, 0.1], 0.5), almost = new(0, Math.BitDecrement(Mimic.SureP), [0.8, 0.2], 0.5);
        Check("p exactly 0.90 shows 3 bars; just below 0.90 shows 2", Mimic.Replace(native, sure) is { Bars: 3 } && Mimic.Replace(native, almost) is { Bars: 2 });
        CardReasons[] two = [new("Alpha", [], []), new("Beta", [], [])];
        string[] mTip(Suggestion s) => SuggestionWords.Lines(s, b => $"[b{b}]", two, []).Split('\n');
        Check("tip, mimic card pick: 'The bot would take Beta here.' at 2 and at 3 bars",
            mTip(Mimic.Replace(native, new(1, 0.95, [0.05, 0.95, 0], 0.5))!)[0] == "The bot would take Beta here." &&
            mTip(Mimic.Replace(native, new(1, 0.6, [0.2, 0.6, 0.2], 0.5))!)[0] == "The bot would take Beta here.");
        Check("tip, mimic skip: 'The bot would skip here.' at 2 and at 3 bars",
            mTip(Mimic.Replace(native, new(-1, 0.95, [0.025, 0.025, 0.95], 0.5))!)[0] == "The bot would skip here." &&
            mTip(Mimic.Replace(native, new(-1, 0.6, [0.2, 0.2, 0.6], 0.5))!)[0] == "The bot would skip here.");
        Check("tip: a native suggestion keeps its sentence",
            mTip(native)[0] == "Winning runs took Beta about 9 in 10 with a deck like yours." &&
            mTip(new(-1, 2, 0.6, [0.1, 0.1], 0.6, 1))[0] == "Winning runs skipped about 6 in 10 with a deck like yours." &&
            mTip(new(0, 1, 0.5, [0.5, 0.2], 0.1, 1))[0] == "No clear pick here.");
        MimicCall? under = Mimic.Decide(Mimic.Parse(Json(Math.BitIncrement(third), "[0,0]")), true, "X", row);
        Check("just below the cut does not speak: no suggestion at all", under is { Speaks: false } && Mimic.Replace(native, under) == null);
        Check("with no native suggestion the mimic still answers (an event reward)",
            Mimic.Replace(null, at!) is { Card: 0, Bars: 2, Path: "mimic" } r2 && r2.Take.Count == 0);

        MimicCall? skip = Mimic.Decide(Mimic.Parse(Json(0.5, "[0,9]")), true, "X", row);
        Check($"a Skip choice is -1 ({skip?.Choice}, p {skip?.P:0.000})", skip is { Choice: -1, Speaks: true } && Mimic.Replace(native, skip) is { Card: -1, Bars: 3 });

        Check("config off: no call, the native suggestion stands", Mimic.Decide(even, false, "X", row) == null);
        Check("a character with no table: no call, the native suggestion stands", Mimic.Decide(even, true, "Y", row) == null);
        Check("no table loaded: no call", Mimic.Decide(null, true, "X", row) == null);
        Check("the character is read in any case", Mimic.Decide(even, true, "x", row) != null && Mimic.Decide(builtin, true, "silent", row) != null);

        // Reading the same screen twice gives the same answer: the mimic never reads its own earlier output.
        Check("the same native screen scores the same twice", Mimic.Decide(even, true, "X", row)!.P == Mimic.Decide(even, true, "X", row)!.P);

        string line = Mimic.LogLine(new DateTime(2026, 12, 13, 1, 2, 3, DateTimeKind.Utc), "abc", "def", "X", row, at!);
        using JsonDocument doc = JsonDocument.Parse(line);
        JsonElement e = doc.RootElement;
        Check("the log line has the time, fingerprints, character, row, probs, choice, p, cut and speaks",
            new[] { "time", "advice", "mimic", "character", "row", "probs", "choice", "p", "cut", "speaks" }.All(k => e.TryGetProperty(k, out _)) &&
            e.GetProperty("row").GetProperty("max_hp").GetInt32() == 70 && e.GetProperty("probs").GetArrayLength() == 3);
    }
}
