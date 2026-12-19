using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// "loghealth": what a throwing hook costs (<see cref="LogHealth.Run"/>) and what the always-on health block says,
/// run against the recorder with made-up fights. The game-side hooks (which cards count as previews) need the game and are
/// not run here.
/// </summary>
public static class LogHealthTest
{
    private static bool _ok = true;

    private static void Check(string what, bool pass, string detail = "")
    {
        Console.WriteLine(pass ? $"ok   {what}" : $"FAIL {what} {detail}");
        _ok &= pass;
    }

    private static void Fight(Action body)
    {
        LogHealth.Run(() =>
        {
            EventLog.BeginFight(retry: false);
            LogHealth.FightStarted(7);
            EventLog.Add("fight0");
        }, "FightStart", structural: true, resumes: true);
        body();
        LogHealth.FightEnded();
        LogHealth.Run(() => EventLog.Add("fight1"), "FightEnd", structural: true);
    }

    private static void Boom() => throw new InvalidOperationException("repro test");

    private static string[] Kinds() =>
        (EventLog.Take()?["log"] as JsonArray ?? []).Select(e => (string)e!["k"]!).ToArray();

    public static int SelfTest()
    {
        // 1. A non-structural failure skips that one event; recording goes on; the fight is flagged.
        EventLog.Reset();
        string? reported = null;
        LogHealth.Log = m => reported ??= m;
        Fight(() =>
        {
            LogHealth.Run(() => EventLog.Add("play1"), "CardPlayed", structural: false);
            LogHealth.Run(() => { Boom(); EventLog.Add("never"); }, "CardDrawn", structural: false);
            LogHealth.Run(() => EventLog.Add("blk"), "BlockGained", structural: false);
        });
        string[] kinds = Kinds();
        Check("skip: later events are still recorded", kinds.SequenceEqual(["fight0", "play1", "err", "blk", "fight1"]), string.Join(",", kinds));
        Check("skip: the log is not off", !EventLog.Broken);
        Check("skip: the fight is incomplete", LogHealth.CurrentFightIncomplete);
        Check("skip: the first failure goes to the game log", reported != null && reported.Contains("CardDrawn") && reported.Contains("repro test"));
        JsonObject err = (JsonObject)((JsonArray)EventLog.Take()!["log"]!)[2]!["a"]!;
        Check("skip: the err event names the hook and type", (string?)err["hook"] == "CardDrawn" && (string?)err["type"] == "InvalidOperationException");
        string msg = (string)err["msg"]!;
        Check("skip: the message is short and has frames", msg.Length <= 300 && msg.Contains("repro test") && msg.Contains(" @ "), msg);
        
        // 2. A structural failure stops recording until the next fight starts.
        EventLog.Reset();
        Fight(() =>
        {
            LogHealth.Run(() => { Boom(); EventLog.Add("turn0"); }, "PlayerTurnStart", structural: true);
            LogHealth.Run(() => EventLog.Add("play1"), "CardPlayed", structural: false);
            LogHealth.Run(() => EventLog.Add("blk"), "BlockGained", structural: false);
        });
        kinds = Kinds();
        Check("pause: events after a failed boundary are not recorded", kinds.SequenceEqual(["fight0", "err"]), string.Join(",", kinds));
        Check("pause: the next fight start lifts it", Next(out kinds) && kinds.SequenceEqual(["fight0", "err", "fight0", "play1", "fight1"]), string.Join(",", kinds));
        JsonObject health = LogHealth.Take();
        Check("pause: skipped events are counted", (int?)health["skippedWhilePaused"] == 3, health.ToJsonString());
        Check("pause: the log is still not off", !EventLog.Broken && (string?)health["recorderFatal"] == null);
        Check("pause: only the broken fight is incomplete",
            ((JsonArray)health["incompleteFights"]!).Select(n => (int)n!).SequenceEqual([0]), health.ToJsonString());

        // 3. The health block: fields, counts, per-hook rows.
        Check("block: schema and counts",
            (int?)health["v"] == 1 && (int?)health["fightsStarted"] == 2 && (int?)health["fightsEnded"] == 2
            && (int?)health["lastFloor"] == 7 && (int?)health["events"] == EventLog.Count && (bool?)health["truncated"] == false,
            health.ToJsonString());
        JsonObject row = (JsonObject)health["hookFailures"]!["PlayerTurnStart"]!;
        Check("block: hook row", (int?)row["n"] == 1 && (long?)row["firstSeq"] == 1 && (int?)row["firstFloor"] == 7
            && ((string?)row["first"])!.Contains("repro test"), health.ToJsonString());

        // 4. Preview counts ride along.
        LogHealth.Preview("UpgradeChanged");
        LogHealth.Preview("UpgradeChanged");
        LogHealth.Preview("Afflicted");
        Check("preview: counted per hook", (int?)LogHealth.Take()["ignoredPreview"]!["UpgradeChanged"] == 2 && LogHealth.IgnoredCount == 3);

        // 5. Caps: many hooks, many fights, long text.
        EventLog.Reset();
        for (int i = 0; i < 80; i++)
        {
            int n = i;
            Fight(() => LogHealth.Run(() => throw new InvalidOperationException(new string('x', 1000) + n), $"Hook{n:D2}", structural: false));
            LogHealth.Preview($"P{n:D2}");
        }
        string text = LogHealth.Take().ToJsonString();
        health = LogHealth.Take();
        Check("caps: at most 31 hook rows (30 plus other), 31 preview rows, 50 fights",
            ((JsonObject)health["hookFailures"]!).Count <= 31 && ((JsonObject)health["ignoredPreview"]!).Count <= 31
            && ((JsonArray)health["incompleteFights"]!).Count == 50 && health["hookFailures"]!["(other)"] != null, text.Length.ToString());
        Check("caps: every string is short", ((JsonObject)health["hookFailures"]!).All(h => ((string)h.Value!["first"]!).Length <= 160));
        Check("caps: the block stays small", text.Length < 8000, text.Length.ToString());
        EventLog.Reset();
        Fight(() =>
        {
            for (int i = 0; i < 10; i++) LogHealth.Run(Boom, "CardDrawn", structural: false);
        });
        Check("caps: 10 failures in one fight write 3 err events and count 10",
            Kinds().Count(k => k == "err") == 3 && (int?)LogHealth.Take()["hookFailures"]!["CardDrawn"]!["n"] == 10);

        // 6. A failure inside the recorder is the only thing that turns the log off, and it is reported.
        EventLog.Reset();
        Fight(() => LogHealth.Run(() => EventLog.Add("play1"), "CardPlayed", structural: false));
        EventLog.Fail(new IOException("disk"));
        EventLog.Add("blk");
        health = LogHealth.Take();
        Check("fatal: the log is off", EventLog.Broken && EventLog.Count == 3 && (string?)health["recorderFatal"] != null
            && ((string)health["recorderFatal"]!).Contains("disk"), health.ToJsonString());
        LogHealth.Run(() => throw new InvalidOperationException("after"), "CardDrawn", structural: false);
        Check("fatal: hooks do nothing more", LogHealth.FailureCount == 0);
        Check("fatal: the block still builds with no usable log", LogHealth.Take()["v"] != null);

        // 7. Reset (a new run) clears every counter and flag.
        EventLog.Reset();
        health = LogHealth.Take();
        Check("reset: clean", (int?)health["events"] == 0 && (int?)health["fightsStarted"] == 0 && health["recorderFatal"] == null
            && ((JsonObject)health["hookFailures"]!).Count == 0 && ((JsonArray)health["incompleteFights"]!).Count == 0
            && !LogHealth.Paused && !EventLog.Broken, health.ToJsonString());

        // 8. A resumed run: the checkpoint's block comes back, and a fight that was paused starts clean.
        EventLog.Reset();
        Fight(() => LogHealth.Run(() => { Boom(); EventLog.Add("turn0"); }, "PlayerTurnStart", structural: true));
        LogHealth.Preview("UpgradeChanged");
        JsonObject saved = LogHealth.Take();
        JsonObject? telemetry = EventLog.Take();
        EventLog.Reset();
        EventLog.Restore(telemetry, true, saved);
        JsonObject back = LogHealth.Take();
        Check("resume: counts, failures and incomplete fights return", back.ToJsonString() == saved.ToJsonString(), back.ToJsonString());
        Check("resume: not paused, recording works", !LogHealth.Paused && Next(out kinds) && kinds[^2..].SequenceEqual(["play1", "fight1"]), string.Join(",", kinds));
        Check("resume: the checkpoint file carries the block",
            CheckpointFile.Read(WriteCheckpoint(saved)).LogHealth?.ToJsonString() == saved.ToJsonString());

        // 9. The totals the in-game panel reads come back null when a fight kept lost events.
        EventLog.Reset();
        Fight(() => LogHealth.Run(() => EventLog.Add("play1", new() { ["sourceSlot"] = 0 }), "CardPlayed", structural: false));
        Check("records: a complete log still reads", EventLog.RecordsFor(0, 1) != null);
        EventLog.Reset();
        Fight(() => LogHealth.Run(Boom, "CardPlayed", structural: false));
        Check("records: an incomplete fight gives none rather than a short total", EventLog.RecordsFor(0, 1) == null);

        // 10. A run with no events still has a block.
        EventLog.Reset();
        Check("no log: block builds", EventLog.Take() == null && LogHealth.Take()["v"] != null);

        EventLog.Reset();
        Console.WriteLine(_ok ? "loghealth: all ok" : "loghealth: FAILED");
        return _ok ? 0 : 1;
    }

    private static bool Next(out string[] kinds)
    {
        Fight(() => LogHealth.Run(() => EventLog.Add("play1"), "CardPlayed", structural: false));
        kinds = Kinds();
        return true;
    }

    private static string WriteCheckpoint(JsonObject block)
    {
        string dir = Path.Combine(Path.GetTempPath(), "smst-loghealth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "1.json");
        File.WriteAllText(path, new JsonObject { ["logHealth"] = block.DeepClone(), ["mods"] = new JsonArray() }.ToJsonString());
        return path;
    }
}
