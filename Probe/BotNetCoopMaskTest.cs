using System.Text.Json;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-coopmask [botnetDir [botnet_log.jsonl]]: the co-op mask on the bot's pick. (a) BotNetLog.Pick with and without a mask, (b) the pure
/// CoopOnlyRule on plain facts, (c) optional, given a shipped botnet folder: the shipped IRONCLAD engine reports CoopTrained == false; given a
/// local botnet_log.jsonl too: every logged multi-seat screen with a co-op-only action is re-run on its frame and the masked pick is shown.
/// </summary>
public static class BotNetCoopMaskTest
{
    // The card ids the local-log replay treats as multiplayer-only (the live path asks the game's CardModel.MultiplayerConstraint instead).
    private static readonly HashSet<string> LogCoopCards = new(StringComparer.Ordinal) { "BELIEVE_IN_YOU", "GANG_UP", "LIFT", "OUTRAGE" };

    public static int SelfTest(string? botnetDir = null, string? logPath = null)
    {
        int fail = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) fail++;
        }

        // (a) Pick
        float[] logits = [-11.839775f, -10.604621f, -8.707441f];
        BotAction[] acts =
        [
            new("RestOption", "rest_option", "HEAL", 0, 0),
            new("RestOption", "rest_option", "SMITH", 0, 1),
            new("RestOption", "rest_option", "MEND", 0, 2, CoopOnly: true),
        ];
        BotSnapshot Snap(int seats, BotAction[] a) =>
            new(1, "rest", 0, "S", 5, 1, 0, seats, "IRONCLAD", null, [], a, 0, DateTime.UtcNow);
        (int p0, double? g0) = BotNetLog.Pick(logits, 3);
        Check(p0 == 2, $"unmasked pick is MEND (row {p0})");
        bool[]? mask = BotNetLog.CoopMask(Snap(2, acts), coopTrained: false);
        (int p1, double? g1) = BotNetLog.Pick(logits, 3, mask);
        Check(p1 == 1 && g1 is { } gg && Math.Abs(gg - 1.235154) < 1e-5, $"masked pick is SMITH (row {p1}) with gap {g1:F6} to HEAL");
        Check(BotNetLog.Pick(logits, 3, [true, true, true]).Pick == -1, "all rows masked: no pick");
        Check(BotNetLog.CoopMask(Snap(1, acts), false) == null, "single seat never masks");
        Check(BotNetLog.CoopMask(Snap(2, acts), true) == null, "a co-op trained model never masks");
        Check(BotNetLog.Pick(logits, 3, BotNetLog.CoopMask(Snap(1, acts), false)).Pick == 2, "single seat: the pick is still MEND-row 2 unmasked");
        string line = BotNetLog.Screen(Snap(2, acts), new BotInference(logits, 0f, 0, 0), 0, 0, "t", "h", coopTrained: false);
        using (JsonDocument d = JsonDocument.Parse(line))
        {
            Check(d.RootElement.GetProperty("pick").GetInt32() == 1 && d.RootElement.GetProperty("masked").GetArrayLength() == 1
                  && d.RootElement.GetProperty("masked")[0].GetInt32() == 2 && d.RootElement.GetProperty("logits")[2].GetSingle() == logits[2],
                "the screen line carries masked [2], the masked pick and the raw logits");
        }
        using (JsonDocument d = JsonDocument.Parse(BotNetLog.Screen(Snap(1, acts), new BotInference(logits, 0f, 0, 0), 0, 0, "t", "h", coopTrained: false)))
            Check(!d.RootElement.TryGetProperty("masked", out _), "no masked field when nothing is masked");

        // (b) the rule
        Check(CoopOnlyRule.IsCoopOnly(true, false, false, null), "a Mend option is co-op only");
        Check(CoopOnlyRule.IsCoopOnly(false, true, false, null), "a multiplayer-only card on a reward is co-op only");
        Check(!CoopOnlyRule.IsCoopOnly(false, true, true, null), "the same card in a remove / upgrade select (already in the deck) is not");
        Check(!CoopOnlyRule.IsCoopOnly(false, false, false, null), "a normal card is not");
        Check(CoopOnlyRule.IsCoopOnly(false, false, false, "MASSIVE_SCROLL"), "a MASSIVE_SCROLL relic offer is co-op only");
        Check(!CoopOnlyRule.IsCoopOnly(false, false, false, "BURNING_BLOOD"), "another relic is not");

        // (c) the shipped model and the local log
        if (botnetDir == null) Console.WriteLine("  skip (c): no botnet folder given");
        else
        {
            try
            {
                using var engine = new GraphBotEngine(botnetDir, "IRONCLAD", 1);
                Console.WriteLine($"  IRONCLAD: CoopTrained={engine.CoopTrained} ({engine.CoopStatus})");
                Check(!engine.CoopTrained, "the shipped IRONCLAD engine is not co-op trained");
            }
            catch (Exception e) { Check(false, $"the shipped IRONCLAD engine loads ({e.GetType().Name}: {e.Message})"); }

            if (logPath == null) Console.WriteLine("  skip (c) log replay: no botnet_log.jsonl given");
            else fail += Replay(botnetDir, logPath);
        }

        Console.WriteLine(fail == 0 ? "botnet-coopmask: all passed" : $"botnet-coopmask: {fail} FAILED");
        return fail == 0 ? 0 : 1;
    }

    private static int Replay(string botnetDir, string logPath)
    {
        int fail = 0, seen = 0;
        Console.WriteLine("  floor | character | screen | raw pick | masked pick | gap | raw logits equal");
        foreach (string raw in File.ReadLines(logPath))
        {
            if (!raw.Contains("\"type\":\"screen\"")) continue;
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement r = doc.RootElement;
            if (r.GetProperty("seats").GetInt32() < 2) continue;
            var actions = new List<BotAction>();
            foreach (JsonElement a in r.GetProperty("actions").EnumerateArray())
            {
                string? kind = a.GetProperty("kind").GetString(), id = a.GetProperty("id").GetString();
                string? card = id != null && id.StartsWith("CARD.", StringComparison.Ordinal) ? id[5..] : id;
                bool coop = CoopOnlyRule.IsCoopOnly(kind == "rest_option" && id == "MEND",
                    kind is "card" or "shop_entry" && card != null && LogCoopCards.Contains(card), false,
                    kind is "treasure" or "reward" or "event_option" ? id : null);
                actions.Add(new BotAction(a.GetProperty("verb").GetString()!, kind!, id, a.GetProperty("upgrade").GetInt32(), a.GetProperty("ordinal").GetInt32(), coop));
            }
            if (!actions.Any(a => a.CoopOnly)) continue;
            seen++;
            string character = r.GetProperty("character").GetString()!;
            var logged = r.GetProperty("logits").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            using var engine = new GraphBotEngine(botnetDir, character, 1);
            BotInference inf = engine.Infer(Convert.FromBase64String(r.GetProperty("frame_b64").GetString()!));
            bool equal = inf.Logits.Length >= logged.Length && Enumerable.Range(0, logged.Length).All(i => inf.Logits[i] == logged[i]);
            double maxDiff = Enumerable.Range(0, Math.Min(logged.Length, inf.Logits.Length)).Max(i => Math.Abs((double)inf.Logits[i] - logged[i]));
            var snap = new BotSnapshot(0, r.GetProperty("screen").GetString()!, 0, "", r.GetProperty("floor").GetInt32(), 1, 0, r.GetProperty("seats").GetInt32(),
                character, null, [], actions, 0, DateTime.UtcNow);
            (int rawPick, _) = BotNetLog.Pick(inf.Logits, actions.Count);
            bool[]? mask = BotNetLog.CoopMask(snap, engine.CoopTrained);
            (int pick, double? gap) = BotNetLog.Pick(inf.Logits, actions.Count, mask);
            string Name(int i) => i < 0 ? "none" : $"{actions[i].Kind}:{actions[i].Id}{(actions[i].CoopOnly ? "*" : "")}";
            Console.WriteLine($"  {snap.Floor} | {character} | {snap.Screen} | {Name(rawPick)} | {Name(pick)} | {gap?.ToString("F4") ?? "-"} | {(equal ? "yes" : $"NO (max diff {maxDiff:G3})")}");
            if (!equal) { Console.WriteLine("  FAIL raw logits differ from the logged ones"); fail++; }
            if (pick >= 0 && actions[pick].CoopOnly) { Console.WriteLine("  FAIL masked pick is a co-op-only action"); fail++; }
        }
        Console.WriteLine($"  replayed {seen} multi-seat screen(s) with a co-op-only action");
        if (seen == 0) Console.WriteLine("  note: the log has none");
        return fail;
    }
}
