using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test that a help entry's "clicks" and "asked" are evidence of the player's own clicks on the question mark, and of nothing else.
/// A screen is driven the way the game drives it: it opens (the entry call the screen's show callback makes, "asked" false), it may close
/// with no click, and the button's press runs <see cref="AdviceClick.Activate"/> (the very code the top bar button runs), which counts
/// the click through the screen's asked callback (the same HelpLog call the screen's Offer passes). The Godot nodes of the screens
/// themselves can't be built outside the game, so a source gate checks that no screen marks its entry asked outside such a callback.
/// Needs no game or Steam.
/// </summary>
public static class ClickEvidenceTest
{
    private sealed record Screen(string Name, string Kind, Action<int> Open, Action Ask);

    private static HelpOption O(string id) => new(id, 0, null);

    private static IReadOnlyList<Screen> Screens()
    {
        // Variant 1 offers other options on the same floor, so it is a second entry; the asks always click variant 0's.
        string[] Ids(int v) => v == 0 ? ["A", "B", "C"] : ["D", "E", "F"];
        List<HelpOption> Cards(int v) => Ids(v).Select(i => O("CARD." + i)).ToList();
        ShownCall Bot = new("bot", 1, new BotShown("map_node", "3_4", 1, "abcdef012345", 61.2));
        ShownCall Ours = new("ours", 2);
        return
        [
            new("card", "card", v => HelpLog.Card("card", 7, Cards(v), false, _ => 0, asked: false, call: null, shownCall: Ours),
                () => HelpLog.Card("card", 7, Cards(0), false, _ => 0, asked: true, call: null, shownCall: Ours)),
            new("shop", "shop", v => HelpLog.Card("shop", 7, Cards(v), false, _ => 0, asked: false, shownCall: Ours),
                () => HelpLog.Card("shop", 7, Cards(0), false, _ => 0, asked: true, shownCall: Ours)),
            new("grid", "grid", v => HelpLog.Card("grid", 7, Cards(v), false, _ => 0, asked: false, shownCall: Bot),
                () => HelpLog.Card("grid", 7, Cards(0), false, _ => 0, asked: true, shownCall: Bot)),
            new("map_pick, bot pick shown", "map_pick", v => HelpLog.Room("map_pick", 7, Ids(v), Bot, 2, asked: false),
                () => HelpLog.Room("map_pick", 7, Ids(0), Bot, 2, asked: true)),
            new("map_pick, bot pick not shown (ours)", "map_pick", v => HelpLog.Room("map_pick", 7, Ids(v), Ours, null, asked: false),
                () => HelpLog.Room("map_pick", 7, Ids(0), Ours, null, asked: true)),
            new("rest", "rest", v => HelpLog.Room("rest", 7, Ids(v), Bot, null, asked: false),
                () => HelpLog.Room("rest", 7, Ids(0), Bot, null, asked: true)),
            new("event", "event", v => HelpLog.Event(7, "EVENT.X", Ids(v), Bot, asked: false),
                () => HelpLog.Event(7, "EVENT.X", Ids(0), Bot, asked: true)),
            new("ancient", "ancient", v => HelpLog.Ancient(7, "NEOW", Ids(v), "A", null, 0.5, asked: false),
                () => HelpLog.Ancient(7, "NEOW", Ids(0), "A", null, 0.5, asked: true)),
            new("card_select", "card_select", v => HelpLog.CardSelect(7, "Upgrade", null, Ids(v), Bot, asked: false),
                () => HelpLog.CardSelect(7, "Upgrade", null, Ids(0), Bot, asked: true)),
        ];
    }

    private static readonly string[] Ids3 = ["A", "B", "C"];

    private static List<JsonObject> Entries(string kind) =>
        (HelpLog.Snapshot() ?? []).OfType<JsonObject>().Where(e => (string?)e["kind"] == kind).ToList();

    private static bool Is(JsonObject e, int clicks) =>
        e["clicks"] is JsonValue c && c.TryGetValue(out int n) && n == clicks && (bool?)e["asked"] == (clicks > 0);

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} clicks: {what}");
            ok &= passed;
        }
        const string Words = "take it";

        foreach (Screen s in Screens())
        {
            HelpLog.Reset();
            s.Open(0);
            List<JsonObject> opened = Entries(s.Kind);
            Check($"{s.Name}: open and close with no click is one entry, clicks 0, asked false", opened.Count == 1 && Is(opened[0], 0));

            // A press that finds nothing to show, or puts the words away, is not a click.
            AdviceClick.Activate(() => null, s.Ask);
            Check($"{s.Name}: a press that shows nothing counts nothing", Is(Entries(s.Kind)[0], 0));

            string? shown = AdviceClick.Activate(() => Words, s.Ask);
            List<JsonObject> clicked = Entries(s.Kind);
            Check($"{s.Name}: one click is clicks 1, asked true, still one entry", shown == Words && clicked.Count == 1 && Is(clicked[0], 1));

            s.Open(1);
            List<JsonObject> two = Entries(s.Kind);
            Check($"{s.Name}: a second entry on the same floor starts at clicks 0, the first keeps 1", two.Count == 2 && Is(two[0], 1) && Is(two[1], 0));

            HelpLog.Reset();
            s.Open(0);
            AdviceClick.Activate(() => Words, s.Ask);
            AdviceClick.Activate(() => Words, s.Ask);
            List<JsonObject> dbl = Entries(s.Kind);
            Check($"{s.Name}: a double click is clicks 2 in one entry", dbl.Count == 1 && Is(dbl[0], 2));

            HelpLog.Reset();
            s.Open(0);
            AdviceClick.Activate(() => Words, s.Ask);
            AdviceClick.Activate(() => null, s.Ask);
            Check($"{s.Name}: open then put away is still one click", Is(Entries(s.Kind)[0], 1));

            // The entry as written: clicks is an integer on the entry, asked a bool.
            JsonObject raw = Entries(s.Kind)[0];
            Check($"{s.Name}: shape is clicks (number) and asked (bool)", raw["clicks"]?.GetValueKind() == System.Text.Json.JsonValueKind.Number && raw["asked"]?.GetValueKind() == System.Text.Json.JsonValueKind.True);
        }

        // A map screen with several nodes, opened and never clicked, must leave an explicit entry
        // with clicks 0 (not "no entry"), so the site can tell "asked: no" from "not recorded".
        HelpLog.Reset();
        HelpLog.Room("map_pick", 7, Ids3, new ShownCall("ours", 2), null, asked: false);
        List<JsonObject> unclicked = Entries("map_pick");
        Check("map_pick: several nodes, no click leaves one explicit entry with clicks 0 and asked false",
            Ids3.Length > 1 && unclicked.Count == 1 && Is(unclicked[0], 0) && unclicked[0]["clicks"] is not null
            && (bool?)unclicked[0]["asked"] == false);

        // The map and its offer outlive the floor: a press there on a later floor writes nothing under the old options.
        HelpLog.Reset();
        int floor = 7;
        ShownCall ours = new("ours", 2);
        HelpLog.Room("map_pick", floor, Ids3, ours, null, asked: false);
        Action noter = AdviceClick.OnFloor(floor, () => floor, () => HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: true));
        floor = 8;
        AdviceClick.Activate(() => Words, noter);
        List<JsonObject> moved = Entries("map_pick");
        Check("map_pick: a press after the floor changed adds no entry and no click", moved.Count == 1 && Is(moved[0], 0));
        floor = 7;
        AdviceClick.Activate(() => Words, noter);
        Check("map_pick: a press on the entry's own floor counts", Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 1));

        // A press before the bot's answer is on the floor's "map" entry only: the "map_pick" entry written later starts from it.
        HelpLog.Reset();
        HelpLog.Map(7, 0, [(1, 1)], null, null, []);
        HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: false);
        HelpLog.Room("map_pick", 8, Ids3, ours, null, asked: false);
        List<JsonObject> early = Entries("map_pick");
        Check("map_pick: a press before the answer counts on that floor's entry and no other",
            early.Count == 2 && Is(early[0], 1) && Is(early[1], 0));
        HelpLog.Room("map_pick", 7, ["D", "E", "F"], ours, null, asked: false);
        Check("map_pick: a floor's later entry doesn't start from that press again", Is(Entries("map_pick")[2], 0));

        // Save and continue: the floor's unpressed "map_pick" entry comes back, and a press before the bot answers has no callback.
        HelpLog.Reset();
        HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: false);
        JsonArray? saved = HelpLog.Snapshot();
        HelpLog.Reset();
        HelpLog.Restore(saved);
        AdviceClick.Activate(() => Words, () => HelpLog.Map(7, 0, [(1, 1)], null, null, [], noCallback: true));
        Check("map_pick: a press with no callback counts once on the restored open entry",
            Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 1) && Entries("map").Count == 1 && Is(Entries("map")[0], 1));
        HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: false);
        Check("map_pick: the answer for the restored screen adds nothing to that count", Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 1));

        // A press with the callback counts there; the "map" entry written by the same press adds nothing to "map_pick".
        HelpLog.Reset();
        HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: false);
        AdviceClick.Activate(() => Words, () =>
        {
            HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: true);
            HelpLog.Map(7, 0, [(1, 1)], null, null, []);
        });
        Check("map_pick: a press with the callback counts once", Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 1));

        // The map stays pressable while the travel plays, after "taken" is set and before the floor number rises.
        HelpLog.RoomTaken("map_pick", 7, "A");
        AdviceClick.Activate(() => Words, () => HelpLog.Room("map_pick", 7, Ids3, ours, null, asked: true));
        Check("map_pick: a press after the move adds no entry and counts on the closed one",
            Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 2) && (string?)Entries("map_pick")[0]["taken"] == "A");
        AdviceClick.Activate(() => Words, () => HelpLog.Map(7, 0, [(1, 1)], null, null, [], noCallback: true));
        Check("map_pick: a press with no callback after the move counts on the \"map\" entry and leaves the closed one alone",
            Entries("map").Count == 1 && Is(Entries("map")[0], 2) && Entries("map_pick").Count == 1 && Is(Entries("map_pick")[0], 2));

        // A failing note never stops the words showing.
        List<Exception> errors = [];
        string? still = AdviceClick.Activate(() => Words, () => throw new InvalidOperationException("x"), errors.Add);
        Check("a failing note is reported and the words still show", still == Words && errors.Count == 1);

        // The old "map" entry exists only through a click.
        HelpLog.Reset();
        HelpLog.Map(7, 0, [(1, 1)], null, null, []);
        HelpLog.Map(7, 0, [(1, 1)], null, null, []);
        List<JsonObject> map = Entries("map");
        Check("map (old entry): made by a click, a second click on the floor makes clicks 2 and no second entry", map.Count == 1 && Is(map[0], 2));

        // An entry from an older mod (asked, no count) counts as one click already; one never asked stays at nothing until clicked.
        HelpLog.Reset();
        HelpLog.Restore(new JsonArray(
            new JsonObject { ["kind"] = "rest", ["floor"] = 7, ["options"] = new JsonArray("A", "B", "C"), ["asked"] = true },
            new JsonObject { ["kind"] = "rest", ["floor"] = 8, ["options"] = new JsonArray("A", "B", "C"), ["asked"] = false }));
        HelpLog.Room("rest", 7, ["A", "B", "C"], null, null, asked: true);
        HelpLog.Room("rest", 8, ["A", "B", "C"], null, null, asked: true);
        List<JsonObject> old = Entries("rest");
        Check("older entries: asked with no count becomes 2 on a click, unasked becomes 1", old.Count == 2 && Is(old[0], 2) && Is(old[1], 1));

        // The older version marked "map_pick" asked when the screen opened, and wrote "map" only on a press, without "asked".
        HelpLog.Reset();
        HelpLog.Restore(new JsonArray(
            new JsonObject { ["kind"] = "map_pick", ["floor"] = 7, ["options"] = new JsonArray("A", "B", "C"), ["asked"] = true },
            new JsonObject { ["kind"] = "map", ["floor"] = 8, ["act"] = 0, ["options"] = new JsonArray() },
            new JsonObject { ["kind"] = "map", ["floor"] = 9, ["act"] = 0, ["options"] = new JsonArray() }));
        HelpLog.Room("map_pick", 7, ["A", "B", "C"], null, null, asked: true);
        HelpLog.Map(8, 0, [(1, 1)], null, null, []);
        Check("older map_pick entry: its first press makes clicks 1", Is(Entries("map_pick")[0], 1));
        HelpLog.Room("map_pick", 9, ["A", "B", "C"], null, null, asked: false);
        Check("older map entry: its press carries over to the floor's first map_pick entry", Is(Entries("map_pick")[1], 1));
        Check("older map entry: the press that made it and one more make clicks 2", Is(Entries("map")[0], 2));

        ok &= SourceGate(Check);
        Console.WriteLine(ok ? "clicks: all passed" : "clicks: FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>The wiring the probe can't run (Godot nodes): every offer to the question mark names its asked callback, and no show or open
    /// code marks an entry asked by itself.</summary>
    private static bool SourceGate(Action<string, bool> check)
    {
        string? root = null;
        for (string? dir = AppContext.BaseDirectory; dir != null && root == null; dir = Path.GetDirectoryName(dir))
            if (File.Exists(Path.Combine(dir, "SlayMyStats.csproj")) && Directory.Exists(Path.Combine(dir, "SlayMyStatsCode"))) root = dir;
        if (root == null)
        {
            check("source gate: the mod's source was found", false);
            return false;
        }
        int offers = 0, wired = 0;
        List<string> loose = [];
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "SlayMyStatsCode"), "*.cs", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file).Replace("\r\n", "\n");
            string name = Path.GetFileName(file);
            if (name == "AdviceButton.cs") continue;
            foreach (Match m in Regex.Matches(text, @"AdviceButton\.Offer\(")) // each call runs to the next blank-line-free end of its statement
            {
                offers++;
                int end = text.IndexOf("\n    }\n", m.Index, StringComparison.Ordinal);
                if (end < 0) end = text.Length;
                if (Regex.IsMatch(text[m.Index..end], @"\bToggle, Off,\s*asked:|\n\s*asked: ")) wired++;
                else loose.Add($"{name}:{text[..m.Index].Count(c => c == '\n') + 1}");
            }
            foreach (Match m in Regex.Matches(text, @"^\s*(RoomAdvice\.)?Ask\(slot\);", RegexOptions.Multiline))
                loose.Add($"{name}:{text[..m.Index].Count(c => c == '\n') + 1} Ask(slot) outside a callback");
            foreach (Match m in Regex.Matches(text, @"^\s*(if \()?HelpLog\.(Event|CardSelect|Ancient|Room|Card)\([^\n]*asked: true", RegexOptions.Multiline))
            {
                // Only inside an asked callback: the nearest preceding "asked:" lambda or noter method, never the toggle or the show callback.
                int line = text[..m.Index].Count(c => c == '\n') + 1;
                string before = text[Math.Max(0, m.Index - 600)..m.Index];
                if (!Regex.IsMatch(before, @"asked: \(\) =>|void NoteAsk|NoteAsk\(|SetAsk\(slot, (\(\) =>|AdviceClick\.OnFloor\()|private static void Note\(")) loose.Add($"{name}:{line} asked: true outside a click callback");
            }
        }
        check($"source gate: all {offers} question mark offers name an asked callback and nothing marks asked on its own{(loose.Count == 0 ? "" : " (" + string.Join("; ", loose) + ")")}",
            loose.Count == 0 && offers == wired && offers >= 6);

        // The map's "no callback" flag: told to NoteAsk from the offer's own callback, and passed on to the log.
        string map = File.ReadAllText(Path.Combine(root, "SlayMyStatsCode", "MapAdvicePatch.cs")).Replace("\r\n", "\n");
        bool told = Regex.IsMatch(map, @"\bNoteAsk\(screen, lastResult, noCallback: asked == null\);");
        bool forwarded = Regex.IsMatch(map, @"void NoteAsk\([^)]*\bbool noCallback\)[\s\S]*?HelpLog\.Map\([^;]*, noCallback\)\)");
        check("source gate: the map's press tells NoteAsk whether it had no callback, and NoteAsk passes that to HelpLog.Map", told && forwarded);
        return loose.Count == 0 && offers == wired && offers >= 6 && told && forwarded;
    }
}
