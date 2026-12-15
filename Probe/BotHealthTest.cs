using System.Text;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// bothealth: a bot that is not running is an ERROR unless a config file turned it off. Pins the config classification (explicit false vs a missing key vs
/// a value or file that won't parse), the log tags (BOT DOWN / OFF / SKIP / READY / FALLBACK), that a real refusal from the service comes out as DOWN and not
/// the old INFO text, and the shape of each suggest_log.jsonl line. In-memory store; no game.
/// </summary>
public static class BotHealthTest
{
    private sealed class Memory : IModStore
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Shipped = new(StringComparer.Ordinal);
        public byte[]? ReadBytes(string name) => Files.GetValueOrDefault(name);
        public bool WriteBytes(string name, byte[] bytes) { Files[name] = bytes; return true; }
        public bool AppendBytes(string name, byte[] bytes) { Files[name] = [.. Files.GetValueOrDefault(name) ?? [], .. bytes]; return true; }
        public bool Exists(string name) => Files.ContainsKey(name);
        public bool FolderExists(string name) => true;
        public bool CreateFolder(string name) => true;
        public bool Delete(string name) => Files.Remove(name);
        public bool Move(string from, string to) { Files[to] = Files[from]; return Files.Remove(from); }
        public IReadOnlyList<string> List(string folder) => [];
        public string? ReadShippedText(string name) => Shipped.GetValueOrDefault(name);
        public bool ShippedExists(string name) => Shipped.ContainsKey(name);
    }

    private sealed class FakeEngine : IBotEngine
    {
        public BotInference Infer(byte[] frame) => new([1f, 0f], 0f, 0, 0);
        public void Dispose() { }
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine(passed ? $"ok   {what}" : $"FAIL {what}");
            ok &= passed;
        }

        var store = new Memory();
        ModFiles.Use(store);
        BotSwitch Read(string? shipped, string? user)
        {
            store.Shipped.Clear();
            store.Files.Clear();
            if (shipped != null) store.Shipped[ModConfig.FileName] = shipped;
            if (user != null) store.Files[ModConfig.UserFileName] = Encoding.UTF8.GetBytes(user);
            return ModConfig.BotPicksSwitch(ModFiles.UserRoot, ModFiles.ShippedRoot);
        }

        // ---- the config: only an explicit false is an opt-out
        BotSwitch none = Read(null, null);
        Check("no config files: default on, not an opt-out", none is { Enabled: true, Kind: BotSwitchKind.Default });
        BotSwitch missing = Read("{\"enabled\": true}", "{}");
        Check("key missing: default on", missing is { Enabled: true, Kind: BotSwitchKind.Default, Problem: null });
        BotSwitch off = Read("{}", "{\"bot_picks\": false}");
        Check("explicit false in the player's file: off, by that file", off is { Enabled: false, Kind: BotSwitchKind.Off } && off.File!.Contains("config.json") && off.Key == "bot_picks");
        BotSwitch offShipped = Read("{\"bot_picks\": false}", null);
        Check("explicit false in the shipped file: off, by that file", offShipped is { Enabled: false, Kind: BotSwitchKind.Off } && offShipped.File!.Contains("SlayMyStats.config.json"));
        BotSwitch relaid = Read("{\"bot_picks\": false}", "{\"bot_picks\": true}");
        Check("the player's true wins over the shipped false", relaid is { Enabled: true, Kind: BotSwitchKind.On });
        BotSwitch text = Read(null, "{\"bot_picks\": \"false\"}");
        Check("\"false\" as text is not an opt-out (invalid, stays on, says why)", text is { Enabled: true, Kind: BotSwitchKind.Invalid } && text.Problem != null);
        BotSwitch broken = Read(null, "{\"bot_picks\": false,,,");
        Check("a file that won't parse is not an opt-out (invalid, stays on, says why)", broken is { Enabled: true, Kind: BotSwitchKind.Invalid } && broken.Problem != null);
        BotSwitch both = Read("{\"bot_picks\": false}", "{ nope");
        Check("explicit false kept when the other file won't parse, with the problem noted", both is { Enabled: false, Kind: BotSwitchKind.Off } && both.Problem != null);

        // ---- the tags
        List<string> info = [], warn = [], error = [], suggest = [];
        void Wire(BotSwitch sw)
        {
            info.Clear(); warn.Clear(); error.Clear(); suggest.Clear();
            BotHealth.Info = info.Add;
            BotHealth.Warn = warn.Add;
            BotHealth.Error = error.Add;
            BotHealth.AppendSuggest = suggest.Add;
            BotHealth.Switch = sw;
            BotHealth.ModVersion = "v9.9.9-test";
            BotHealth.RunContext = () => ("SEED123", 7);
            BotHealth.BeginRun();
        }

        Wire(none);
        BotHealth.Down("IRONCLAD", "ironclad.weights: not found at the mod's folder/botnet/x");
        BotHealth.Down("IRONCLAD", "again");
        Check("a refusal with no opt-out is one ERROR \"BOT DOWN\", once per run, no INFO",
            error.Count == 1 && error[0] == "SlayMyStats BOT DOWN IRONCLAD: ironclad.weights: not found at the mod's folder/botnet/x" && info.Count == 0);
        BotHealth.BeginRun();
        BotHealth.Down("IRONCLAD", "again");
        Check("the next run says it again", error.Count == 2);

        Wire(broken);
        BotHealth.Down("SILENT", "no network");
        Check("a broken config is DOWN, with the config problem in the line", error.Count == 1 && error[0].StartsWith("SlayMyStats BOT DOWN SILENT: no network (config: ") && info.Count == 0);

        Wire(off);
        BotHealth.Down("DEFECT", "no network");
        BotHealth.Off();
        Check("an explicit opt-out is one INFO \"BOT OFF by <file> bot_picks\", never an ERROR",
            error.Count == 0 && info.Count == 1 && info[0].StartsWith("SlayMyStats BOT OFF by ") && info[0].EndsWith(" bot_picks") && info[0].Contains("config.json"));

        Wire(none);
        BotHealth.Skip("IRONCLAD skipped_modifiers");
        BotHealth.Skip("IRONCLAD skipped_modifiers");
        Check("a legitimate skip is one INFO \"BOT SKIP\", not an error", error.Count == 0 && info.SequenceEqual(["SlayMyStats BOT SKIP IRONCLAD skipped_modifiers"]));
        Check("modifiers, co-op beyond 4 seats and a non-standard mode are skips; a missing network is not",
            BotHealth.IsLegitSkip("skipped_modifiers") && BotHealth.IsLegitSkip("skipped_coop") && BotHealth.IsLegitSkip("skipped_gamemode") && !BotHealth.IsLegitSkip("skipped_no_network") && !BotHealth.IsLegitSkip("failed"));

        // ---- a real refusal through the service: DOWN, and the old INFO text is gone
        Wire(none);
        List<string> svcLog = [];
        BotNetService svc = BotNetService.Start(true, c => throw new BotNetRefusedException($"{c.ToLowerInvariant()}.weights: not found at the mod's folder/botnet/{c}"),
            _ => { }, svcLog.Add, "v9.9.9-test", loadShared: () => { })!;
        svc.Preload("IRONCLAD", 1);
        svc.Drain(TimeSpan.FromSeconds(10));
        Check("the service's refusal of a character is the ERROR BOT DOWN line",
            error.Count == 1 && error[0].StartsWith("SlayMyStats BOT DOWN IRONCLAD: ") && error[0].Contains("not found at") && svc.IsRefused("IRONCLAD") && svc.RefusalOf("IRONCLAD") is { } why && error[0].Contains(why));
        Check("nothing says \"Botnet log is off\" any more", !svcLog.Concat(info).Concat(error).Any(l => l.Contains("Botnet log is off")));
        svc.Dispose();

        Wire(none);
        BotNetService ready = BotNetService.Start(true, _ => new FakeEngine(), _ => { }, _ => { }, "v9.9.9-test", loadShared: () => { })!;
        ready.Preload("SILENT", 2);
        ready.Drain(TimeSpan.FromSeconds(10));
        string hash = BotPicks.NetOf(ready.ManifestHash);
        Check("a loaded engine says BOT READY from the service that answers: character, version, manifest (12), seats",
            ready.LoadedCharacter == "SILENT" && info.SequenceEqual([$"SlayMyStats BOT READY SILENT v=v9.9.9-test manifest={hash} seats=2"]) && hash.Length == 12 && error.Count == 0);
        ready.Dispose();

        // ---- the suggest lines
        string line = BotHealth.SuggestLine(new DateTime(2026, 12, 14, 1, 2, 3, DateTimeKind.Utc), "SEED123", 7, "card_reward", "rules", "skipped_no_network", "CARD.STRIKE", "v9.9.9-test");
        using (JsonDocument d = JsonDocument.Parse(line))
        {
            JsonElement r = d.RootElement;
            string[] keys = r.EnumerateObject().Select(p => p.Name).ToArray();
            Check("a suggest line has exactly type, time, run_seed, floor, screen, source, reason, pick, mod_version",
                keys.SequenceEqual(["type", "time", "run_seed", "floor", "screen", "source", "reason", "pick", "mod_version"]));
            Check("its fields: type suggest, floor a number, the rest as given",
                r.GetProperty("type").GetString() == "suggest" && r.GetProperty("floor").GetInt32() == 7 && r.GetProperty("run_seed").GetString() == "SEED123"
                && r.GetProperty("screen").GetString() == "card_reward" && r.GetProperty("source").GetString() == "rules" && r.GetProperty("reason").GetString() == "skipped_no_network"
                && r.GetProperty("pick").GetString() == "CARD.STRIKE" && r.GetProperty("mod_version").GetString() == "v9.9.9-test"
                && DateTime.TryParse(r.GetProperty("time").GetString(), out _));
        }
        using (JsonDocument d = JsonDocument.Parse(BotHealth.SuggestLine(DateTime.UtcNow, "S", 1, "map", "bot", null, null, "v")))
            Check("no reason and no pick are JSON null", d.RootElement.GetProperty("reason").ValueKind == JsonValueKind.Null && d.RootElement.GetProperty("pick").ValueKind == JsonValueKind.Null);
        using (JsonDocument d = JsonDocument.Parse(BotHealth.SuggestLine(DateTime.UtcNow, "S", 1, "reward", "bot", null, "CARD", "v", shown: false)))
            Check("a pick with no box shown is logged with shown:false (the key is absent otherwise)",
                d.RootElement.GetProperty("shown").ValueKind == JsonValueKind.False && d.RootElement.GetProperty("pick").GetString() == "CARD");

        // ---- each covered screen's outcome through BotPicks
        BotPicks.Enabled = true;
        BotPicks.Reset();
        Wire(none);
        double now = 0;
        BotPicks.Clock = () => now;
        object s1 = new();
        BotPickSlot a = BotPicks.Open(s1, "card_reward", 1, 0);
        BotPicks.Deliver(new BotAnswer(1, 0, new BotPickAction("card", "CARD.BASH", 0), null, "abcdef012345"));
        BotPicks.Settle(a, true, "CARD.STRIKE");
        object s2 = new();
        BotPickSlot b = BotPicks.Skip(s2, "rest", "skipped_no_network");
        BotPicks.Settle(b, true, "REST.HEAL");
        object s3 = new();
        BotPickSlot c = BotPicks.Skip(s3, "map", "failed");
        BotPicks.Settle(c, true, "1_2");
        BotPicks.Uncovered(true, "ancient", "RELIC.X");
        BotPicks.Enabled = false;
        BotPicks.Uncovered(true, "card_reward", "CARD.STRIKE");
        BotPicks.Enabled = true;
        object s4 = new();
        BotPickSlot dd = BotPicks.Skip(s4, "event", "skipped_modifiers");
        BotPicks.Settle(dd, false);
        // a screen with no real choice is counted but writes no suggest line
        int lines = suggest.Count;
        BotPickSlot nc = BotPicks.Open(new object(), "rest", 7, 0);
        BotPicks.Deliver(new BotAnswer(7, 0, new BotPickAction("confirm", "PROCEED", 0), null, "abcdef012345"));
        BotPicks.Settle(nc, false, record: false);
        Check("no-choice screen: Settle(record:false) writes no suggest line and is still reconciled", suggest.Count == lines && nc.Settled);
        List<JsonElement> rows = suggest.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
        string F(int i, string k) => rows[i].GetProperty(k).ValueKind == JsonValueKind.Null ? "-" : rows[i].GetProperty(k).ToString();
        Check("six outcomes, six lines", rows.Count == 6);
        Check("the bot's pick shown: source bot, no reason, the bot's pick id", F(0, "source") == "bot" && F(0, "reason") == "-" && F(0, "pick") == "CARD.BASH" && F(0, "screen") == "card_reward");
        Check("a skip with ours showing: rules, with the reason and our pick", F(1, "source") == "rules" && F(1, "reason") == "skipped_no_network" && F(1, "pick") == "REST.HEAL");
        Check("a failure with ours showing: rules, reason failed", F(2, "source") == "rules" && F(2, "reason") == "failed" && F(2, "pick") == "1_2");
        Check("a kind not switched on: rules, kind_not_enabled", F(3, "source") == "rules" && F(3, "reason") == "kind_not_enabled" && F(3, "screen") == "ancient");
        Check("the player's opt-out: rules, opt_out", F(4, "source") == "rules" && F(4, "reason") == "opt_out");
        Check("nothing shown at all: source none, reason kept", F(5, "source") == "none" && F(5, "reason") == "skipped_modifiers" && F(5, "pick") == "-");
        Check("the run's seed and floor and the version are on every line", rows.All(x => x.GetProperty("run_seed").GetString() == "SEED123" && x.GetProperty("floor").GetInt32() == 7 && x.GetProperty("mod_version").GetString() == "v9.9.9-test"));
        Check("the first fallback of the run is one WARN \"BOT FALLBACK <screen>: <reason>\"; an opt-out or a legit skip is none",
            warn.SequenceEqual(["SlayMyStats BOT FALLBACK rest: skipped_no_network"]));

        // ---- co-op: our table is solo-only, the bot's pick still shows
        string?[] relics = ["A", "B", "C"];
        Check("2 players with a bot pick on the Neow screen: show bot (never dropped)", AncientPick.Display(2, false, relics, botPick: true) == ("show bot", "multiplayer"));
        Check("2 players, no bot pick: ours is withheld (none, multiplayer)", AncientPick.Display(2, false, relics, botPick: false) == ("none", "multiplayer"));
        Check("1 player: shown as before; modifiers and a non-relic option still skip the screen",
            AncientPick.Display(1, false, relics, true) == ("show", null) && AncientPick.Display(1, true, relics, true) == ("skip", "modifiers")
            && AncientPick.Display(1, false, ["A", null], true) == ("skip", "no-relic"));
        Wire(none);
        BotPicks.Uncovered(false, "ancient", null, "multiplayer");
        object sm = new();
        BotPickSlot mp = BotPicks.Skip(sm, "ancient", "late");
        BotPicks.Settle(mp, false, null, "multiplayer");
        List<JsonElement> mrows = suggest.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
        Check("a withheld co-op screen is a suggest line (source none, reason multiplayer) and a BOT FALLBACK warning, once",
            mrows.Count == 2 && mrows[0].GetProperty("source").GetString() == "none" && mrows[0].GetProperty("reason").GetString() == "multiplayer"
            && mrows[1].GetProperty("reason").GetString() == "late+multiplayer" && warn.SequenceEqual(["SlayMyStats BOT FALLBACK ancient: multiplayer"]));

        // ---- a fallback names what caused it: the ids, the screen and the character, in the warning and in the suggest line
        Wire(none);
        BotHealth.CharacterOf = () => "FOOL";
        BotPickSlot ui = BotPicks.Skip(new object(), "shop", "skipped_unknown_id", 0, "unknown ids CARD/NEW_CARD,RELIC/NEW_RELIC; character FOOL");
        BotPicks.Settle(ui, true, "CARD.X");
        BotHealth.CharacterOf = () => null;
        Check("a skipped_unknown_id fallback carries its ids and character in the BOT FALLBACK line and a detail in suggest_log",
            warn.Count == 1 && warn[0].Contains("shop: skipped_unknown_id") && warn[0].Contains("CARD/NEW_CARD,RELIC/NEW_RELIC") && warn[0].Contains("character=FOOL")
            && suggest.Count == 1 && JsonDocument.Parse(suggest[0]).RootElement.GetProperty("detail").GetString()!.Contains("CARD/NEW_CARD"));
        Check("the botnet_log skip line names the reason, ids and screen",
            BotNetLog.Skip(5, "shop", "skipped_unknown_id", "unknown ids CARD/NEW_CARD; character FOOL", "v").Contains("\"detail\":\"unknown ids CARD/NEW_CARD") && BotNetLog.Skip(5, "shop", "r", "d", "v").Contains("\"kind\":\"shop\""));

        // ---- the same unknown id is unknown on every screen, not only the first
        {
            SlayMyStats.BotNet.Obs.VocabSet vs = new();
            vs.GetOrAdd("card").Add("CARD.KNOWN");
            MegaCrit.Sts2.Core.Models.ModelId odd = new("card", "CARD.NEVER_SEEN");
            long n0 = vs.UnknownLookups;
            List<string> first = [], second = [];
            vs.Capture = first; vs.ModelIdOf("card", odd);
            vs.Capture = second; vs.ModelIdOf("card", odd);
            vs.Capture = null;
            Check("an id the vocabulary lacks is flagged on two screens in a row (the cached miss is still reported), with its name both times",
                vs.UnknownLookups == n0 + 2 && first.SequenceEqual(["card/CARD.NEVER_SEEN"]) && second.SequenceEqual(first));
        }

        // ---- a label the vocabulary lacks (StaticHoverTip/Melody) runs the bot; a model it lacks (a CARD) falls back
        {
            Wire(none);
            BotPicks.ClassifyUnknown(["enum:StaticHoverTip/Melody"], out string? mIds, out string? mUnk);
            object sMel = new();
            BotPicks.OpenOrSkipUnknown(sMel, "card_select", 51, 0, mIds, mUnk, () => true);
            BotPickSlot? melody = BotPicks.For(sMel);
            Check("a frame whose only unknown is StaticHoverTip/Melody is asked of the bot (pending, no fallback), with unk noted and said once",
                mIds == null && mUnk == "enum:StaticHoverTip/Melody" && melody is { State: BotPickState.Pending, Reason: null, Unk: "enum:StaticHoverTip/Melody" } && warn.Count == 1 && warn[0].EndsWith("BOT VOCAB UNK enum:StaticHoverTip/Melody"));
            BotPicks.ClassifyUnknown(["enum:StaticHoverTip/Melody"], out _, out _);
            Check("the same label is said only once per launch", warn.Count == 1);
            BotPicks.ClassifyUnknown(["enum:StaticHoverTip/Melody", "card/CARD.NEW_ONE"], out string? cIds, out string? cUnk);
            object sCard = new();
            BotPicks.OpenOrSkipUnknown(sCard, "card_select", 52, 0, cIds, cUnk, () => true);
            Check("a frame with an unknown CARD still falls back with skipped_unknown_id, naming only the card",
                cIds == "card/CARD.NEW_ONE" && BotPicks.For(sCard) is { State: BotPickState.Ours, Reason: "skipped_unknown_id" } cs && cs.Detail!.Contains("card/CARD.NEW_ONE") && !cs.Detail.Contains("Melody"));
            Check("model categories: card, relic, potion, power, monster, event and enchantment; labels: enum:*, var_name, prompt_key, event_page, confirm_key, slot_name",
                new[] { "card", "relic", "potion", "power", "monster", "event", "enchantment" }.All(SlayMyStats.BotNet.Obs.VocabAudit.IsModelCategory)
                && !new[] { "enum:StaticHoverTip", "var_name", "prompt_key", "event_page", "event_option_key", "confirm_key", "slot_name", "rest_option" }.Any(SlayMyStats.BotNet.Obs.VocabAudit.IsModelCategory));
            string unkLine = BotHealth.SuggestLine(DateTime.UtcNow, "S", 1, "shop", "bot", null, "CARD.X", "v", unk: "enum:StaticHoverTip/Melody");
            Check("the suggest line carries unk, and none when there is none", unkLine.Contains("\"unk\":\"enum:StaticHoverTip/Melody\"") && !BotHealth.SuggestLine(DateTime.UtcNow, "S", 1, "shop", "bot", null, "CARD.X", "v").Contains("unk"));
        }

        // ---- a renamed variable resolves to the old name's id, said once, and is not unknown
        {
            Wire(none);
            SlayMyStats.BotNet.Obs.VocabSet av = new();
            SlayMyStats.BotNet.Obs.VocabSet.Category vn = av.GetOrAdd("var_name");
            vn.Add("Cards");
            vn.Add("CalculatedBlock");
            av.Notice = BotHealth.Warn;
            long u0 = av.UnknownLookups;
            int a1 = av.Id("var_name", "TunePower"), a2 = av.Id("var_name", "TunePower");
            int gains = av.Id("var_name", "CalculatedBlockGains");
            Check("TunePower resolves to Cards' id, is not counted unknown, and says BOT VOCAB ALIAS once",
                a1 == vn.Index["Cards"] && a2 == a1 && av.UnknownLookups == u0 + 1 && warn.SequenceEqual(["SlayMyStats BOT VOCAB ALIAS var_name/TunePower -> Cards"]));
            Check("CalculatedBlockGains (a gain count, not the block amount) is not aliased to CalculatedBlock: it stays unknown",
                gains == SlayMyStats.BotNet.Obs.VocabSet.UnkId && gains != vn.Index["CalculatedBlock"]);
        }

        // ---- a write that fails never throws and is said once
        Wire(none);
        BotHealth.AppendSuggest = _ => throw new IOException("disk full");
        BotHealth.Suggest("map", "rules", "failed", null);
        BotHealth.Suggest("map", "rules", "failed", null);
        Check("a failing suggest write doesn't throw; one error line (the second says nothing more)", error.Count <= 1);

        // ---- the default writer goes to the mod's storage, regardless of any other flag
        Wire(none);
        BotHealth.AppendSuggest = line2 => ModFiles.AppendAllText(ModFiles.UserRoot + "/" + BotHealth.SuggestFile, line2 + "\n");
        store.Files.Clear();
        BotHealth.Suggest("shop", "bot", null, "CARD.X");
        BotHealth.Suggest("shop", "rules", "late", "CARD.Y");
        string[] fileLines = Encoding.UTF8.GetString(store.Files["suggest_log.jsonl"]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check("suggest_log.jsonl in the mod's storage gets one line per outcome", fileLines.Length == 2 && fileLines.All(l => JsonDocument.Parse(l).RootElement.GetProperty("type").GetString() == "suggest"));

        ModFiles.Use(null);
        Console.WriteLine(ok ? "bothealth: all ok" : "bothealth: FAILED");
        return ok ? 0 : 1;
    }
}
