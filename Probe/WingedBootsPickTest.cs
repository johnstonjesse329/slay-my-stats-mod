using System.Text.Json;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// wingedboots [botnet folder]: the bot's map pick with Winged Boots, off the game. Each fixture (Probe/fixtures/winged_boots/*.botscreen.json, format
/// smst.botscreen.v1) is a map screen captured live: the encoded frame, the legal actions in the net's order, the candidates (with whether each is a child
/// of the current node), the free-travel state and the pick the bot made. The candidate rule is checked on the recorded set (free travel on: the whole next
/// row; off: the current node's children only); then the same code the game runs (GraphBotEngine + BotNetLog.Pick) is run on the recorded frame and its
/// pick must be the recorded one, twice in a row from fresh engines. The botnet folder (botnet\{regent, vocab}) is the first argument, else the
/// SMST_BOTNET_DIR environment variable; it is not in the repo (weights are large). A missing folder, or a net other than the recorded one, is a failure.
/// </summary>
public static class WingedBootsPickTest
{
    private static int _fail;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok) _fail++;
    }

    public static int SelfTest(string? botnetDir)
    {
        botnetDir ??= Environment.GetEnvironmentVariable("SMST_BOTNET_DIR");
        string dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fixtures", "winged_boots");
        if (!Directory.Exists(dir)) dir = Path.Combine(AppContext.BaseDirectory, "fixtures", "winged_boots");
        string[] files = Directory.GetFiles(dir, "*.botscreen.json").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        Check(files.Length == 3, $"three fixtures found in {dir}");
        if (string.IsNullOrEmpty(botnetDir) || !Directory.Exists(botnetDir))
        {
            Check(false, "botnet folder given (argument or SMST_BOTNET_DIR) and present");
            return 1;
        }
        string net = BotPicks.NetOf(BotNetManifest.Current.Hash);
        foreach (string file in files)
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement r = doc.RootElement;
            string name = r.GetProperty("name").GetString()!;
            Console.WriteLine(name);
            Check(r.GetProperty("format").GetString() == "smst.botscreen.v1" && r.GetProperty("frame_error").ValueKind == JsonValueKind.Null, "format v1, frame captured");
            string recordedNet = r.GetProperty("bot_pick").GetProperty("net").GetString()!;
            Check(recordedNet == net, $"this build's net {net} is the recorded net {recordedNet}");

            bool free = r.GetProperty("free_travel").GetBoolean();
            string cur = r.GetProperty("current_coord").GetString()!;
            int curRow = int.Parse(cur.Split('_')[1]);
            var cands = r.GetProperty("candidates").EnumerateArray()
                .Select(c => (Id: c.GetProperty("id").GetString()!, Child: c.GetProperty("child_of_current").GetBoolean())).ToList();
            var acts = r.GetProperty("actions").EnumerateArray().Select(a => (Id: a.GetProperty("Id").GetString()!, Kind: a.GetProperty("Kind").GetString()!)).ToList();
            Check(cands.Count > 0 && cands.Select(c => c.Id).SequenceEqual(acts.Select(a => a.Id)) && acts.All(a => a.Kind == "map_node"), "candidates are the legal actions, in the net's order");
            Check(cands.All(c => int.Parse(c.Id.Split('_')[1]) == curRow + 1), "every candidate is in the next row");
            if (free) Check(cands.Any(c => c.Child), "free travel on: the next row, children included" + (cands.Any(c => !c.Child) ? " and non-children" : ""));
            else Check(cands.All(c => c.Child), "free travel off: children only");
            if (name == "bot-own-3-charges") Check(free && cands.Any(c => !c.Child) && cands.Any(c => c.Child), "three charges: the row holds non-children and children");
            if (name == "bot-after-used-3") Check(!free && r.GetProperty("winged_boots_times_used").GetInt32() == 3, "boots used up: free travel off");

            byte[] frame = Convert.FromBase64String(r.GetProperty("frame_b64").GetString()!);
            string character = r.GetProperty("run").GetProperty("character").GetString()!;
            string recorded = r.GetProperty("bot_pick").GetProperty("id").GetString()!;
            var picks = new List<string>();
            var logits = new List<float[]>();
            for (int pass = 0; pass < 2; pass++)
            {
                using var engine = new GraphBotEngine(botnetDir, character, 1);
                BotInference inf = engine.Infer(frame);
                (int best, _) = BotNetLog.Pick(inf.Logits, acts.Count);
                picks.Add(best >= 0 ? acts[best].Id : "none");
                logits.Add(inf.Logits.Take(acts.Count).ToArray());
            }
            Console.WriteLine($"  bot picks {picks[0]}, recorded {recorded}");
            Check(logits[0].SequenceEqual(logits[1]), "the net is deterministic: the same logits twice");
            Check(picks[0] == recorded, $"offline pick {picks[0]} equals the recorded pick {recorded}");
            if (free && cands.Any(c => !c.Child))
            {
                Check(cands.First(c => c.Id == picks[0]).Child, "with three charges the bot still picks a child here, not a flight");
            }
        }
        Console.WriteLine(_fail == 0 ? "all ok" : $"{_fail} FAILED");
        return _fail == 0 ? 0 : 1;
    }
}
