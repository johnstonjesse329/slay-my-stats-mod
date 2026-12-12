using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the carry-over's reading of the standard profile's counts (<see cref="CarryCounts"/>), on
/// made-up progress files in the old (flat) and the 0.115 (per mode) shapes. Needs no game or Steam.</summary>
public static class CarryTest
{
    private static (CarryCounts.Entry E, List<string> Warns) Read(string json, int? schema)
    {
        List<string> warns = [];
        CarryCounts.Entry e = CarryCounts.Read(JsonNode.Parse(json)!, "CHARACTER.IRONCLAD", schema, warns.Add);
        return (e, warns);
    }

    private static int[] A(params int[] v) => v;
    private static readonly int[] Zero = new int[6];

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        // Old shape: the flat totals are what the game's migration moves into standard_stats.
        var (old, w) = Read("""{"id":"CHARACTER.IRONCLAD","max_ascension":3,"total_wins":5,"total_losses":7,"fastest_win_time":9}""", 26);
        Check("old shape: flat totals land in standard (solo)", old.Wins!.SequenceEqual(A(5, 0, 0, 0, 0, 0)) && old.Losses!.SequenceEqual(A(7, 0, 0, 0, 0, 0)) && old.Max == 3 && w.Count == 0);
        (old, w) = Read("""{"id":"x","total_wins":2,"total_losses":1}""", null);
        Check("old shape, no schema_version: still read as old", old.Wins![0] == 2 && old.Losses![0] == 1 && w.Count == 0);

        // New shape.
        const string New = """{"id":"x","max_ascension":4,"standard_stats":{"total_wins":3,"total_losses":2},"standard_stats_multiplayer":{"total_wins":1,"total_losses":0},"blitz_stats":{"total_wins":0,"total_losses":4},"blitz_stats_multiplayer":{"total_wins":6,"total_losses":0},"dread_stats":{"total_wins":7,"total_losses":8},"dread_stats_multiplayer":{"total_wins":9,"total_losses":10}}""";
        var (nw, w2) = Read(New, 27);
        Check("new shape: every mode read 1:1", nw.Wins!.SequenceEqual(A(3, 1, 0, 6, 7, 9)) && nw.Losses!.SequenceEqual(A(2, 0, 4, 0, 8, 10)) && w2.Count == 0);

        // Old and new entries side by side in one pre-27 file.
        var (a, _) = Read("""{"id":"a","total_wins":5,"total_losses":1}""", 26);
        var (b, _) = Read("""{"id":"b","standard_stats":{"total_wins":8,"total_losses":3}}""", 26);
        Check("old and new entry in one file: each read by its own shape", a.Wins![0] == 5 && a.Losses![0] == 1 && b.Wins![0] == 8 && b.Losses![0] == 3);
        (a, w) = Read("""{"id":"a","total_wins":5,"total_losses":1}""", 27);
        Check("flat entry in a schema 27 file: the game ignores it, so counts are skipped with a warning", a.Wins == null && w.Count == 1);

        // Both shapes on one entry: the game's rule is by schema version.
        const string Both = """{"id":"x","total_wins":5,"total_losses":1,"standard_stats":{"total_wins":9,"total_losses":9},"blitz_stats":{"total_wins":2,"total_losses":0}}""";
        var (bo, _) = Read(Both, 26);
        Check("both shapes, schema 26: migration replaces standard with the flat totals", bo.Wins!.SequenceEqual(A(5, 0, 2, 0, 0, 0)) && bo.Losses![0] == 1);
        (bo, _) = Read(Both, 27);
        Check("both shapes, schema 27: flat totals are ignored", bo.Wins!.SequenceEqual(A(9, 0, 2, 0, 0, 0)) && bo.Losses![0] == 9);
        (bo, w) = Read(Both, null);
        Check("both shapes, no readable schema_version: counts skipped with a warning", bo.Wins == null && w.Count == 1);

        // Sparse nested entry: absent modes and absent fields are 0.
        var (sp, w3) = Read("""{"id":"x","standard_stats_multiplayer":{"total_wins":4}}""", 27);
        Check("sparse nested entry: absent is 0, no warning", sp.Wins!.SequenceEqual(A(0, 4, 0, 0, 0, 0)) && sp.Losses!.SequenceEqual(Zero) && w3.Count == 0);

        // Unknown key beside a valid mode: the whole character's counts are skipped, naming the field.
        var (uk, w4) = Read("""{"id":"x","max_ascension":6,"standard_stats":{"total_wins":3,"total_losses":1},"coop_stats":{"total_wins":1}}""", 27);
        Check("unknown *_stats key: counts skipped, warning names the field", uk.Wins == null && w4.Count == 1 && w4[0].Contains("CHARACTER.IRONCLAD.coop_stats"));
        Check("unknown *_stats key: the entry's own max ascension still stands", uk.Max == 6);

        // Wrong types and negatives are never read as 0.
        var (bad, w5) = Read("""{"id":"x","standard_stats":{"total_wins":"3","total_losses":1}}""", 27);
        Check("string count: skipped, warning has the path", bad.Wins == null && w5.Any(m => m.Contains("standard_stats.total_wins")));
        (bad, w5) = Read("""{"id":"x","blitz_stats":{"total_wins":-1}}""", 27);
        Check("negative count: skipped", bad.Wins == null && w5.Count == 1);
        (bad, w5) = Read("""{"id":"x","dread_stats":5}""", 27);
        Check("mode that is not an object: skipped", bad.Wins == null && w5.Count == 1);
        (bad, w5) = Read("""{"id":"x","max_ascension":"high","standard_stats":{"total_wins":2}}""", 27);
        Check("bad max_ascension: not raised, counts still read, warned", bad.Max == 0 && bad.Wins![0] == 2 && w5.Count == 1);
        (bad, w5) = Read("""{"id":"x","total_wins":1.5}""", 26);
        Check("fractional count: skipped", bad.Wins == null && w5.Count == 1);

        // The gate: any one mode of the destination with a win or loss closes it; no summing.
        var src = Read(New, 27).E;
        Check("destination empty: counts copied per mode", CarryCounts.Plan(src, Zero, Zero) is { } p && p.Wins.SequenceEqual(src.Wins!) && p.Losses.SequenceEqual(src.Losses!));
        Check("destination has a run in one mode only (dread MP loss): gate closed", CarryCounts.Plan(src, Zero, A(0, 0, 0, 0, 0, 1)) == null);
        Check("destination has a win in one mode only (blitz win): gate closed", CarryCounts.Plan(src, A(0, 0, 1, 0, 0, 0), Zero) == null);
        // Second launch after a successful carry: the destination now holds the counts, so nothing is planned.
        Check("second launch after a carry: no change", CarryCounts.Plan(src, src.Wins!, src.Losses!) == null);
        Check("source with no counts: nothing planned", CarryCounts.Plan(Read("""{"id":"x","max_ascension":2}""", 27).E, Zero, Zero) == null);

        // The log line: shape, schema, what was read, what is here and the decision.
        var flat = Read("""{"id":"CHARACTER.IRONCLAD","max_ascension":10,"total_wins":118,"total_losses":313}""", 24).E;
        string line = CarryCounts.Describe("CHARACTER.IRONCLAD", flat, 24, 10, A(28, 0, 0, 0, 0, 0), A(33, 0, 0, 0, 0, 0), false, false);
        Check("log line: shape, schema, read counts, here and decision", line == "Carry-over: CHARACTER.IRONCLAD read flat (schema 24): max 10, standard 118W/313L, others 0 | here max 10, modes 28/33,0/0,0/0,0/0,0/0,0/0 -> keep counts (this profile has runs), max unchanged");
        string take = CarryCounts.Describe("x", src, 27, 2, null, null, true, true);
        Check("log line: nested read, no record here, take counts and raise max", take.Contains("read nested (schema 27)") && take.Contains("here max 2, no record") && take.EndsWith("-> take counts, raise max to 4"));
        string skip = CarryCounts.Describe("x", Read("""{"id":"x","standard_stats":{"total_wins":"3"}}""", 27).E, 27, 0, null, null, false, false);
        Check("log line: unreadable counts are named, entry skipped", skip.Contains("counts unreadable") && skip.EndsWith("-> skipped (no ascension and no counts to carry)"));

        Console.WriteLine(ok ? "carry self-test passed" : "carry self-test FAILED");
        return ok ? 0 : 1;
    }
}
