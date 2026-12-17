using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SlayMyStats.SlayMyStatsCode;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botgrid: the "add cards" grid (Brain Leech's Share Knowledge: choose 1 of 5 generated cards) asks the bot and shows its pick, with the bot's answer bound to the prompt it was asked
/// about, and the coverage guard: every screen kind that shows a suggestion is counted in the run's bot_health, with "never asked" told apart from "asked, no usable pick".
/// Off the game: a fake clock, the real BotPicks / BotHealth / HelpLog / GridBotPick. The coverage test reads the suggestion call sites out of the mod's source, so it does not depend on
/// the kind list it checks.
/// </summary>
public static class BotGridTest
{
    private static bool _ok = true;

    private static void Check(string what, bool passed)
    {
        Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
        _ok &= passed;
    }

    private static double _now;
    private static readonly string[] Five = ["CARD.A", "CARD.B", "CARD.C", "CARD.D", "CARD.E"];

    private static BotAnswer Ok(long id, BotPickAction pick) => new(id, 0, pick, null, "abcdef012345");

    public static int SelfTest()
    {
        BotPicks.Clock = () => _now;
        BotPicks.Enabled = true;
        BotPicks.Reset();
        _now = 0;
        List<string> suggest = [];
        BotHealth.AppendSuggest = suggest.Add;
        BotHealth.Warn = _ => { };
        BotHealth.Info = _ => { };
        BotHealth.RunContext = () => ("SEED", 7);
        BotHealth.BeginRun();

        // ---- what upstream asks: a choose-1 grid is a card-select frame; a bigger pick is asked pick by pick and is not shown here
        Check("choose-1 is asked", GridBotPick.NotAsked(1) == null);
        Check("choose-2 is not asked, reason skipped_multi_pick", GridBotPick.NotAsked(2) == GridBotPick.MultiPick && GridBotPick.MultiPick == "skipped_multi_pick");

        // ---- the answer is read against this prompt's candidates
        Check("a candidate by identity: CARD.D at slot 3 is index 3", GridBotPick.Resolve(new BotPickAction("card_select", "CARD.D", 3), Five, false) is (3, null));
        Check("the right slot with another card's id is refused (skipped_not_candidate)", GridBotPick.Resolve(new BotPickAction("card_select", "CARD.D", 2), Five, false) is (null, "skipped_not_candidate"));
        Check("a card that is not a candidate is refused", GridBotPick.Resolve(new BotPickAction("card_select", "CARD.Z", 3), Five, false) is (null, "skipped_not_candidate"));
        Check("a slot past the candidates is refused", GridBotPick.Resolve(new BotPickAction("card_select", "CARD.D", 9), Five, false) is (null, "skipped_not_candidate"));
        Check("Skip where the prompt takes no zero cards is refused", GridBotPick.Resolve(new BotPickAction("skip", "SKIP", 0), Five, false) is (null, "skipped_not_candidate"));
        Check("Skip where zero cards are legal is index -1", GridBotPick.Resolve(new BotPickAction("skip", "SKIP", 0), Five, true) is (-1, null));
        Check("a potion pick is refused (skipped_potion)", GridBotPick.Resolve(new BotPickAction("potion", "POTION.X", 0), Five, false) is (null, "skipped_potion"));

        // ---- a Brain Leech-like grid: the bot is asked, answers in time, and its pick is the shown call (help entry src bot, the exact card)
        object brain = new();
        BotPickSlot slot = BotPicks.Open(brain, "grid", 100, 0);
        Check("the grid's slot is pending, asked", slot.State == BotPickState.Pending && slot.Asked && slot.Kind == "grid");
        _now = 200;
        BotPicks.Deliver(Ok(100, new BotPickAction("card_select", "CARD.D", 3)));
        (int? shown, string? demote) = GridBotPick.Resolve(slot.Pick!, Five, false);
        Check("answer in time: the bot's pick is the shown call, card index 3 (CARD.D)", slot.State == BotPickState.Bot && shown == 3 && demote == null && BotPicks.IsLive(slot));
        BotPicks.Settle(slot, true, "CARD.A");
        HelpLog.Reset();
        HelpLog.Card("grid", 7, Five.Select(i => new HelpOption(i, 0, null)).ToList(), false, _ => 0, asked: false, call: null, party: 1, pickOne: true, shownCall: new ShownCall("bot", shown!.Value, new BotShown(slot.Pick!.Kind, slot.Pick.Id, slot.Pick.Slot, slot.Net, slot.Ms), 0));
        JsonObject entry = (JsonObject)HelpLog.Take()![0]!;
        Check("help entry: kind grid, call.src bot, call.pick 3, bot.id CARD.D, ours pick kept",
            (string?)entry["kind"] == "grid" && (string?)entry["call"]!["src"] == "bot" && (int?)entry["call"]!["pick"] == 3 &&
            (string?)entry["bot"]!["id"] == "CARD.D" && (int?)entry["bot"]!["slot"] == 3 && (int?)entry["ours"]!["pick"] == 0);
        Check("suggest log: screen grid, source bot, pick CARD.D, no reason",
            suggest.Count == 1 && suggest[0].Contains("\"screen\":\"grid\"") && suggest[0].Contains("\"source\":\"bot\"") && suggest[0].Contains("\"pick\":\"CARD.D\"") && suggest[0].Contains("\"reason\":null"));

        // ---- fallback: a reply naming a card that is not a candidate: rules show, with the exact reason
        object brain2 = new();
        BotPickSlot slot2 = BotPicks.Open(brain2, "grid", 101, 0);
        BotPicks.Deliver(Ok(101, new BotPickAction("card_select", "CARD.Z", 3)));
        (int? shown2, string? why2) = GridBotPick.Resolve(slot2.Pick!, Five, false);
        if (shown2 == null) BotPicks.Demote(slot2, why2 ?? "failed");
        Check("a pick naming no candidate: ours stands, reason skipped_not_candidate", slot2.State == BotPickState.Ours && slot2.Reason == "skipped_not_candidate" && slot2.Pick == null);
        suggest.Clear();
        BotPicks.Settle(slot2, true, "CARD.A");
        Check("suggest log: source rules, reason skipped_not_candidate, pick CARD.A", suggest.Count == 1 && suggest[0].Contains("\"source\":\"rules\"") && suggest[0].Contains("\"reason\":\"skipped_not_candidate\"") && suggest[0].Contains("\"pick\":\"CARD.A\""));

        // ---- asked, no usable pick (the bot failed) vs never asked (choose-2): told apart
        object brain3 = new();
        BotPickSlot slot3 = BotPicks.Open(brain3, "grid", 102, 0);
        BotPicks.Deliver(new BotAnswer(102, 0, null, "failed", "abcdef012345"));
        BotPicks.Settle(slot3, true, "CARD.A");
        BotPickSlot never = BotPicks.Skip(new object(), "grid", GridBotPick.MultiPick, 0, "takes 2 cards");
        suggest.Clear();
        BotPicks.Settle(never, true, "CARD.B");
        Check("choose-2: never asked, source rules, reason skipped_multi_pick", !never.Asked && suggest.Count == 1 && suggest[0].Contains("\"reason\":\"skipped_multi_pick\""));

        // ---- a stale reply for a different prompt is dropped
        object first = new(), second = new();
        BotPickSlot p1 = BotPicks.Open(first, "grid", 200, 0);
        BotPicks.Chosen(first); // the player took a card; the screen closed
        BotPickSlot p2 = BotPicks.Open(second, "grid", 201, 0);
        BotPicks.Deliver(Ok(200, new BotPickAction("card_select", "CARD.B", 1)));
        Check("a late reply for the closed prompt is dropped: it neither paints it nor reaches the next one", p1.State == BotPickState.Closed && p1.Pick == null && p2.State == BotPickState.Pending && p2.Pick == null);
        BotPicks.Deliver(new BotAnswer(201, 5, new BotPickAction("card_select", "CARD.C", 2), null, "abcdef012345"));
        Check("a reply of another revision is dropped", p2.State == BotPickState.Pending);
        BotPicks.Deliver(Ok(201, new BotPickAction("card_select", "CARD.C", 2)));
        Check("the right reply for the open prompt is taken", p2.State == BotPickState.Bot && p2.Pick!.Id == "CARD.C");
        BotPicks.Settle(p2, false);

        JsonObject h = BotPicks.HealthJson()!;
        Console.WriteLine("  " + h.ToJsonString());
        JsonObject g = (JsonObject)h["by_kind"]!["grid"]!;
        // grid slots: brain (bot), brain2 (not a candidate), brain3 (failed), never (choose-2), p1 (closed), p2 (bot)
        Check("bot_health by_kind.grid counts every grid prompt once: covered 6, asked 5, never asked 1, bot shown 2",
            (long)g["covered"]! == 6 && (long)g["asked"]! == 5 && (long)g["never_asked"]! == 1 && (long)g["bot_shown"]! == 2);
        Check("bot_health: ours shown 4 (not a candidate, failed, never asked, the closed one counted stale), reasons exact",
            (long)g["ours_shown"]! == 4 && (long)g["reasons"]!["skipped_not_candidate"]! == 1 && (long)g["reasons"]!["failed"]! == 1 && (long)g["reasons"]!["skipped_multi_pick"]! == 1 && (long)g["reasons"]!["stale"]! == 1);
        Check("bot_health: never_asked tallies the reason apart from the asked-but-no-pick ones", (long)h["never_asked"]!["skipped_multi_pick"]! == 1 && h["never_asked"]!["failed"] == null);
        Check("bot_health: every covered screen has one outcome", BotPicks.Unreconciled == 0);

        // ---- the coverage guard: the suggestion screens named where suggestions are offered are all counted
        Coverage();
        Console.WriteLine(_ok ? "botgrid: all passed" : "botgrid: FAILED");
        return _ok ? 0 : 1;
    }

    private static string? RepoRoot()
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "SlayMyStats.csproj")) && Directory.Exists(Path.Combine(dir, "SlayMyStatsCode"))) return dir;
        return null;
    }

    /// <summary>The kinds of every place the mod offers or notes a suggestion, read from the source: NoteOpen / Offer / OnRoomScreen / Uncovered / Cover / Skip with a literal kind.</summary>
    private static SortedSet<string> SuggestionKinds(string root)
    {
        Regex[] sites =
        [
            new(@"NoteOpen\(\s*""(\w+)"""), new(@"\bOffer\(\w+,\s*""(\w+)"""), new(@"OnRoomScreen\(\s*""(\w+)"""),
            new(@"BotPicks\.Uncovered\([^,;]+,\s*""(\w+)"""), new(@"Cover\(\w+,\s*\w+,\s*""(\w+)"""), new(@"BotPicks\.Skip\(\w+,\s*""(\w+)"""),
            new(@"\bkind = [^;]*\?\s*""(\w+)""\s*:\s*""(\w+)"""),
        ];
        SortedSet<string> kinds = [];
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "SlayMyStatsCode"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains("\\obj\\") || file.Contains("/obj/")) continue;
            string text = File.ReadAllText(file);
            foreach (Regex r in sites)
                foreach (Match m in r.Matches(text))
                    foreach (Group g in m.Groups.Cast<Group>().Skip(1))
                        kinds.Add(g.Value == "card" ? "card_reward" : g.Value);
        }
        return kinds;
    }

    private static void Coverage()
    {
        string? root = RepoRoot();
        Check("coverage: the mod's source is found", root != null);
        if (root == null) return;
        SortedSet<string> kinds = SuggestionKinds(root);
        Console.WriteLine("  suggestion kinds read from the call sites: " + string.Join(", ", kinds));
        Check("coverage: the call-site scan finds the known screens (grid among them)", kinds.IsSupersetOf(["card_reward", "shop", "grid", "card_select", "map", "rest", "reward", "treasure", "ancient"]));
        List<string> loose = kinds.Where(k => !BotKinds.Enabled.Contains(k) && !BotKinds.NeverCovered.ContainsKey(k)).ToList();
        Check("coverage: every suggestion screen is a covered kind or a listed never-covered one (missing: " + string.Join(",", loose) + ")", loose.Count == 0);

        // Each screen kind that shows a suggestion leaves one record in bot_health, covered or not.
        BotPicks.Reset();
        foreach (string kind in kinds)
        {
            BotPickSlot covered = BotPicks.Skip(new object(), kind, "skipped_probe");
            BotPicks.Settle(covered, false);
            BotPicks.Uncovered(true, kind, "CARD.A");
        }
        JsonObject by = (JsonObject)BotPicks.HealthJson()!["by_kind"]!;
        List<string> uncounted = kinds.Where(k => by[k] is not JsonObject o || (long)o["covered"]! != 1 || (long)o["uncovered_ours"]! != 1).ToList();
        Check("coverage: bot_health by_kind holds a record for every suggestion screen (uncounted: " + string.Join(",", uncounted) + ")", uncounted.Count == 0);
    }
}
