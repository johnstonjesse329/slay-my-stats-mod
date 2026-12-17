using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botpick: the bot's pick as the shown suggestion, off the game, with a fake engine and a fake clock. Precedence (bot answers / fails / late / reroll /
/// chosen first / answers out of order / co-op), identity for duplicate cards, the worker's answer path, and the help entry shapes (call.src, no bars, taken).
/// </summary>
public static class BotPickTest
{
    private static bool _ok = true;

    private static void Check(string what, bool passed)
    {
        Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
        _ok &= passed;
    }

    private static double _now;

    private static BotAnswer Ok(long id, int rev, BotPickAction pick) => new(id, rev, pick, null, "abcdef012345");
    private static BotAnswer Fail(long id, int rev, string reason = "failed") => new(id, rev, null, reason, "abcdef012345");

    private static Suggestion Ours(int card) => new(card, 2, 0.6, [0.6, 0.2, 0.1], 0.1, 1234);

    private static HelpOption O(string id) => new(id, 0, null);

    public static int SelfTest()
    {
        BotPicks.Clock = () => _now;
        BotPicks.Enabled = true;
        BotPicks.Reset();
        _now = 0;
        var cardPick = new BotPickAction("card", "CARD.B", 1);

        // ---- the bot answers in time: the bot is the shown call ----
        object s1 = new();
        BotPickSlot a = BotPicks.Open(s1, "card_reward", 1, 0);
        int fired = 0;
        a.WhenResolved(_ => fired++);
        Check("pending: nothing is resolved or drawn yet", a.State == BotPickState.Pending && fired == 0 && !BotPicks.IsLive(a));
        _now = 120;
        BotPicks.Deliver(Ok(1, 0, cardPick));
        Check("answer in time: the bot's pick is shown, once", a.State == BotPickState.Bot && a.Pick == cardPick && fired == 1 && Math.Abs(a.Ms - 120) < 1e-9 && BotPicks.IsLive(a));
        BotPicks.Settle(a, true);
        BotPicks.Deliver(Ok(1, 0, new BotPickAction("card", "CARD.A", 0)));
        Check("a second answer for the same request changes nothing", a.Pick == cardPick && fired == 1);

        // ---- the bot fails: ours ----
        object s2 = new();
        BotPickSlot b = BotPicks.Open(s2, "card_reward", 2, 0);
        BotPicks.Deliver(Fail(2, 0));
        Check("bot fails: ours is shown, reason failed", b.State == BotPickState.Ours && b.Reason == "failed" && b.Pick == null);
        BotPicks.Settle(b, true);

        // ---- the answer comes after 1.5 s: ours, the late answer is ignored ----
        object s3 = new();
        _now = 1000;
        BotPickSlot c = BotPicks.Open(s3, "card_reward", 3, 0);
        _now = 1000 + 1499;
        BotPicks.Tick();
        Check("before 1.5 s the wait goes on", c.State == BotPickState.Pending);
        _now = 1000 + 1500;
        BotPicks.Tick();
        Check("at 1.5 s ours is shown, reason late", c.State == BotPickState.Ours && c.Reason == "late");
        BotPicks.Deliver(Ok(3, 0, cardPick));
        Check("the late answer is ignored", c.State == BotPickState.Ours && c.Pick == null);
        BotPicks.Settle(c, true);
        object s3b = new();
        BotPickSlot c2 = BotPicks.Open(s3b, "card_reward", 31, 0);
        _now += 1600;
        BotPicks.Deliver(Ok(31, 0, cardPick));
        Check("an answer that arrives after 1.5 s before any tick is late too", c2.State == BotPickState.Ours && c2.Reason == "late");
        BotPicks.Settle(c2, false);

        // ---- reroll mid-flight: the stale answer is dropped ----
        object s4 = new();
        BotPickSlot r0 = BotPicks.Open(s4, "card_reward", 4, 0);
        BotPickSlot r1 = BotPicks.Open(s4, "card_reward", 5, 1);
        int firedOld = 0;
        r0.WhenResolved(_ => firedOld++);
        Check("reroll: the first slot is dropped and never fires", r0.State == BotPickState.Dropped && firedOld == 0 && BotPicks.For(s4) == r1);
        BotPicks.Deliver(Ok(4, 0, cardPick));
        Check("reroll: the old answer is ignored", r1.State == BotPickState.Pending && firedOld == 0);
        // two answers in reverse order: only the current one counts
        BotPicks.Deliver(Ok(5, 1, new BotPickAction("card", "CARD.A", 0)));
        BotPicks.Deliver(Ok(4, 0, cardPick));
        Check("two answers in reverse order: only the current one is shown", r1.State == BotPickState.Bot && r1.Pick!.Id == "CARD.A");
        BotPicks.Settle(r1, true);
        // wrong revision for the current request
        object s4b = new();
        BotPickSlot r2 = BotPicks.Open(s4b, "card_reward", 6, 3);
        BotPicks.Deliver(Ok(6, 2, cardPick));
        Check("an answer with another revision is dropped", r2.State == BotPickState.Pending);
        BotPicks.Deliver(Ok(6, 3, cardPick));
        BotPicks.Settle(r2, true);

        // ---- the player chooses before the answer: nothing recorded for the bot ----
        object s5 = new();
        BotPickSlot d = BotPicks.Open(s5, "card_reward", 7, 0);
        BotPickState? seen = null;
        d.WhenResolved(s => seen = s.State);
        BotPicks.Chosen(s5);
        Check("choice first: the slot closes (ours is recorded), the waiter sees Closed", d.State == BotPickState.Closed && seen == BotPickState.Closed && !BotPicks.IsLive(d));
        BotPicks.Deliver(Ok(7, 0, cardPick));
        Check("choice first: the answer afterwards is ignored", d.Pick == null && d.State == BotPickState.Closed);
        HelpLog.Reset();
        HelpLog.Card("card", 5, [O("CARD.A"), O("CARD.B")], false, _ => 0, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("ours", 0));
        JsonObject closed = (JsonObject)HelpLog.Take()![0]!;
        Check("choice first: the entry has ours as the call and nothing from the bot", closed["call"]!["src"]!.ToString() == "ours" && closed["bot"] == null && closed["ours"] == null);

        // ---- co-op: ours, counted ----
        object s6 = new();
        BotPickSlot e = BotPicks.Skip(s6, "card_reward", "skipped_coop");
        int firedCoop = 0;
        e.WhenResolved(_ => firedCoop++);
        Check("co-op: resolved at once with ours, reason skipped_coop", e.Final && e.State == BotPickState.Ours && e.Reason == "skipped_coop" && firedCoop == 1);
        BotPicks.Settle(e, true);
        BotPickSlot e2 = BotPicks.Skip(new object(), "card_reward", "skipped_unknown_id");
        BotPicks.Settle(e2, false);
        BotPicks.Uncovered(true);
        BotPicks.Uncovered(false);

        // ---- counts: one outcome per covered screen ----
        JsonObject h = BotPicks.HealthJson()!;
        Console.WriteLine("  " + h.ToJsonString());
        Check("bot_health: shape and counts",
            (long)h["covered"]! == 10 && (long)h["bot_shown"]! == 3 && (long)h["none"]! == 2 && (long)h["uncovered_ours"]! == 1 &&
            (long)h["ours"]!["failed"]! == 1 && (long)h["ours"]!["late"]! == 1 && (long)h["ours"]!["skipped_coop"]! == 1 && (long)h["ours"]!["stale"]! == 2);
        Check("bot_health: every covered screen has exactly one outcome", BotPicks.Unreconciled == 0);

        // ---- identity: duplicate offered cards ----
        var acts = new List<BotAction>
        {
            new("pick_card", "card", "CARD.X", 0, 0), new("pick_card", "card", "CARD.X", 1, 1), new("pick_card", "card", "CARD.Y", 0, 2),
            new("choose_option", "alt", "Skip", 0, 0), new("choose_option", "alt", "Reroll", 0, 1), new("proceed", "proceed", null, 0, 0),
        };
        BotPickAction? second = BotPicks.Identify(acts[1]);
        Check("identity: the second copy of a card is slot 1, not slot 0", second == new BotPickAction("card", "CARD.X", 1) && BotPicks.Identify(acts[0]) == new BotPickAction("card", "CARD.X", 0));
        Check("identity: Skip is skip, another button is alt, proceed has none",
            BotPicks.Identify(acts[3]) == new BotPickAction("skip", "SKIP", 0) && BotPicks.Identify(acts[4])!.Kind == "alt" && BotPicks.Identify(acts[5]) == null);

        // ---- kinds ----
        Check("kinds: card_reward, ancient, shop, card_select, grid, map, rest, reward, treasure and event and bundle on",
            BotKinds.Enabled.SetEquals(["card_reward", "ancient", "shop", "card_select", "grid", "map", "rest", "reward", "treasure", "event", "bundle"]) &&
            BotKinds.IsOn("shop") && BotKinds.IsOn("card_select") && BotKinds.IsOn("grid") && BotKinds.IsOn("bundle"));

        // ---- identity: shop and card-select actions (the decoded identity BotNetLive hands over) ----
        BotPickAction? buy = BotPicks.Identify(new("shop", "shop_entry", "CARD.X", 0, 3));
        Check("identity: a shop entry keeps its id and its index in the inventory", buy == new BotPickAction("shop_entry", "CARD.X", 3));
        Check("identity: leaving the shop is skip LEAVE, a potion action is a potion",
            BotPicks.Identify(new("shop", "skip", "LEAVE", 0, 0)) == new BotPickAction("skip", "LEAVE", 0) &&
            BotPicks.Identify(new("shop", "potion", "USE.POTION.FIRE", 0, 1)) == new BotPickAction("potion", "USE.POTION.FIRE", 1));
        Check("identity: a card-select candidate keeps its class ordinal, cancel is skip CANCEL, confirm is confirm",
            BotPicks.Identify(new("card_select", "card_select", "CARD.STRIKE", 0, 2)) == new BotPickAction("card_select", "CARD.STRIKE", 2) &&
            BotPicks.Identify(new("card_select", "skip", "CANCEL", 0, 0)) == new BotPickAction("skip", "CANCEL", 0) &&
            BotPicks.Identify(new("card_select", "confirm", "CONFIRM", 0, 0)) == new BotPickAction("confirm", "CONFIRM", 0));
        ShopAndSelectSlots();

        WorkerPath();
        HelpShapes();
        RoomKinds();

        Console.WriteLine(_ok ? "PASS" : "FAIL");
        return _ok ? 0 : 1;
    }

    private sealed class FakeEngine(int delayMs, float[] logits, Action? onDispose = null, List<int>? taken = null) : IBotEngine
    {
        public void RecordTaken(int row) => taken?.Add(row);

        public BotInference Infer(byte[] frame)
        {
            Thread.Sleep(delayMs);
            return new BotInference(logits, 0f, 0, 0);
        }

        public void Dispose() => onDispose?.Invoke();
    }

    private static BotSnapshot Snap(long id, int rev, string screen, IReadOnlyList<BotAction> actions) =>
        new(id, screen, rev, "SEED", 3, 1, 10, 1, "IRONCLAD", null, [1], actions, 0.5, DateTime.UtcNow);

    /// <summary>The worker with a fake engine: the answer carries the chosen legal action's identity; failures answer; Preload loads before the first screen.</summary>
    private static void WorkerPath()
    {
        Console.WriteLine("worker answers");
        var answers = new List<BotAnswer>();
        int engines = 0;
        float[] logits = [0f, 5f, 1f];
        IReadOnlyList<BotAction> acts =
        [
            new("pick_card", "card", "CARD.X", 0, 0), new("pick_card", "card", "CARD.X", 1, 1), new("choose_option", "alt", "Skip", 0, 0),
        ];
        using BotNetService svc = BotNetService.Start(true, c =>
        {
            if (c == "BROKEN") throw new BotNetRefusedException("no files");
            Interlocked.Increment(ref engines);
            return new FakeEngine(60, logits);
        }, _ => { }, _ => { }, "test")!;
        svc.OnAnswer = a => { lock (answers) answers.Add(a); };
        for (int i = 0; i < 200 && !svc.Ready; i++) Thread.Sleep(10);
        svc.Preload("IRONCLAD");
        svc.Drain(TimeSpan.FromSeconds(5));
        Check("preload: the character's network is loaded before any screen, and no answer is made for it", engines == 1 && svc.LoadedCharacter == "IRONCLAD" && answers.Count == 0);
        svc.Submit(Snap(10, 2, "card_reward", acts));
        svc.Drain(TimeSpan.FromSeconds(5));
        BotAnswer? got = answers.SingleOrDefault();
        Check("answer: request id, revision and the best legal action by identity (the second copy: slot 1)",
            got is { RequestId: 10, Revision: 2, Reason: null } && got.Pick == new BotPickAction("card", "CARD.X", 1) && got.Net == BotPicks.NetOf(svc.ManifestHash));
        Check("answer: net is the first 12 hex of the manifest hash", got!.Net.Length == 12);
        svc.Submit(Snap(11, 0, "card_reward", acts) with { Character = "BROKEN" });
        svc.Drain(TimeSpan.FromSeconds(5));
        Check("a character whose network will not load answers failed", answers.Count == 2 && answers[1].Pick == null && answers[1].Reason == "failed");
        Check("log off: the worker still answers with no log sink", svc.Errors == 0);

        // slow engine (fake delay): the game side times out at 1.5 s and ignores the answer when it comes
        object screen = new();
        _now = 0;
        BotPickSlot slot = BotPicks.Open(screen, "card_reward", 20, 0);
        _now = 1500;
        BotPicks.Tick();
        BotPicks.Deliver(new BotAnswer(20, 0, new BotPickAction("skip", "SKIP", 0), null, "x"));
        Check("slow engine: ours after 1.5 s, the engine's answer is ignored", slot.State == BotPickState.Ours && slot.Reason == "late" && slot.Pick == null);
        BotPicks.Settle(slot, true);
    }

    /// <summary>The wait for the bot on a shop and on a card selection: shown when in time, ours (with the reason counted) on a failure or when late.</summary>
    private static void ShopAndSelectSlots()
    {
        Console.WriteLine("shop and card_select slots");
        BotPicks.Reset();
        _now = 0;
        object shop = new(), sel = new(), sel2 = new(), shop2 = new();
        BotPickSlot a = BotPicks.Open(shop, "shop", 300, 0);
        _now = 90;
        BotPicks.Deliver(Ok(300, 0, new BotPickAction("shop_entry", "CARD.X", 1)));
        Check("shop: the bot's pick in time is the shown call", a.State == BotPickState.Bot && a.Pick == new BotPickAction("shop_entry", "CARD.X", 1) && BotPicks.IsLive(a));
        BotPicks.Settle(a, true);
        BotPickSlot b = BotPicks.Open(shop2, "shop", 301, 0);
        BotPicks.Deliver(Fail(301, 0));
        Check("shop: the bot fails, ours is shown with reason failed", b.State == BotPickState.Ours && b.Reason == "failed" && b.Pick == null);
        BotPicks.Settle(b, true);
        BotPickSlot c = BotPicks.Open(sel, "card_select", 302, 0);
        _now = 1500 + 90;
        BotPicks.Tick();
        BotPicks.Deliver(Ok(302, 0, new BotPickAction("card_select", "CARD.STRIKE", 0)));
        Check("card_select: an answer after 1.5 s is late, ours stands", c.State == BotPickState.Ours && c.Reason == "late" && c.Pick == null);
        BotPicks.Settle(c, true);
        BotPickSlot d = BotPicks.Open(sel2, "card_select", 303, 0);
        BotPicks.Deliver(Ok(303, 0, new BotPickAction("potion", "USE.POTION.FIRE", 0)));
        BotPicks.Demote(d, "skipped_potion");
        Check("shop/card_select: a potion pick has no mark, ours stands and the reason is counted", d.State == BotPickState.Ours && d.Reason == "skipped_potion");
        BotPicks.Settle(d, true);
        JsonObject h = BotPicks.HealthJson()!;
        Check("shop/card_select: bot_health counts one outcome each and every screen is reconciled",
            (long)h["covered"]! == 4 && (long)h["bot_shown"]! == 1 && (long)h["ours"]!["failed"]! == 1 && (long)h["ours"]!["late"]! == 1 && (long)h["ours"]!["skipped_potion"]! == 1 && BotPicks.Unreconciled == 0);
        BotPicks.Reset();

        // The bot's pick is the suggestion on every covered screen: a relic or potion still for sale is shown (decision "show bot"), ours only when it is gone.
        string?[] shelf = ["CARD.X", "RELIC.ANCHOR", "POTION.STRENGTH_POTION", null, "CARD_REMOVAL"];
        Check("shop: a RELIC.* pick for an entry on the shelf is shown (show bot)", ShopBotPick.Decide("RELIC.ANCHOR", 1, shelf) == "show bot");
        Check("shop: a POTION.* pick for an entry on the shelf is shown (show bot)", ShopBotPick.Decide("POTION.STRENGTH_POTION", 2, shelf) == "show bot");
        Check("shop: an item sold out, moved or out of range is not shown, reason skipped_no_entry",
            ShopBotPick.Decide("RELIC.ANCHOR", 3, shelf) == "skipped_no_entry" && ShopBotPick.Decide("RELIC.ANCHOR", 2, shelf) == "skipped_no_entry"
            && ShopBotPick.Decide("POTION.STRENGTH_POTION", 9, shelf) == "skipped_no_entry" && ShopBotPick.Decide("POTION.STRENGTH_POTION", -1, shelf) == "skipped_no_entry");
        Check("shop: only RELIC.* and POTION.* ids are items", ShopBotPick.IsItem("RELIC.X") && ShopBotPick.IsItem("POTION.X") && !ShopBotPick.IsItem("CARD.X") && !ShopBotPick.IsItem("CARD_REMOVAL"));
        BotPickWords();
        object shopItem = new();
        BotPickSlot it = BotPicks.Open(shopItem, "shop", 310, 0);
        BotPicks.Deliver(Ok(310, 0, new BotPickAction("shop_entry", "POTION.STRENGTH_POTION", 2)));
        BotPicks.Settle(it, true, "CARD.X");
        Check("shop: a shown item pick is a bot outcome", it.State == BotPickState.Bot && it.Pick!.Id == "POTION.STRENGTH_POTION" && BotPicks.Unreconciled == 0);
        BotPicks.Reset();

        // The map opened from a shop, rest or treasure room: the game enables travel on room entry with the map hidden, so an open asks again
        // when the screen's last ask never ended shown and recorded; an ask still waiting, or already recorded, stands.
        object map = new();
        Check("map: opened with no earlier ask, it asks", BotPicks.AskAgainOnOpen(BotPicks.For(map)));
        BotPickSlot m1 = BotPicks.Open(map, "map", 320, 0);
        Check("map: an ask still waiting stands on open", !BotPicks.AskAgainOnOpen(BotPicks.For(map)));
        BotPicks.Deliver(Ok(320, 0, new BotPickAction("map_node", "3_4", 0)));
        Check("map: answered while the room (shop, event, rest, treasure) hid the map, never recorded: the open asks again", BotPicks.AskAgainOnOpen(BotPicks.For(map)));
        BotPicks.Settle(m1, false);
        Check("map: an ask already shown and recorded stands on open", !BotPicks.AskAgainOnOpen(BotPicks.For(map)));
        BotPickSlot m2 = BotPicks.Open(map, "map", 321, 1);
        BotPicks.Deliver(Ok(321, 1, new BotPickAction("map_node", "3_5", 0)));
        BotPicks.Settle(m2, false);
        Check("map: the open's own ask is recorded as the bot's and every map screen is reconciled", m2.State == BotPickState.Bot && BotPicks.Unreconciled == 0);
        object map2 = new();
        BotPicks.Skip(map2, "map", "failed");
        Check("map: a skipped ask (no network at room entry) asks again on open", BotPicks.AskAgainOnOpen(BotPicks.For(map2)));
        BotPicks.Reset();
    }

    /// <summary>The bot's pick is shown alone on every screen: the tip is the pick's name and nothing else (no other option, no Skip row unless Skip is the pick,
    /// no reason), and only that option is outlined.</summary>
    private static void BotPickWords()
    {
        // Cards with reasons of our own (a need and a pairing), so alternatives and reasons would show if they leaked into a bot pick's tip.
        CardReasons[] cards =
        [
            new("Bash", ["Anchor"], ["Block"], PickState.Need),
            new("Inflame", ["Anchor", "Bash"], [], PickState.PaysOff),
            new("Strike", [], [], PickState.TooLate),
        ];
        Check("precondition: our own tip for these cards has several lines and reasons, so a leak would show",
            PickReasons.Words(cards).Contains('\n') && PickReasons.Words(cards).Contains(':'));
        bool Alone(string words, string name) => words == $"[gold]{name}[/gold]" && !words.Contains('\n') && !words.Contains(':') && !words.Contains(SuggestionWords.Skip);
        Check("a bot pick on a card screen: the picked card's name alone, no other card, no Skip row, no reason", Alone(SuggestionWords.BotCard(1, cards), "Inflame"));
        Check("a bot pick on the first and the last card is its name alone too", Alone(SuggestionWords.BotCard(0, cards), "Bash") && Alone(SuggestionWords.BotCard(2, cards), "Strike"));
        Check("a bot Skip is the one Skip row, no card", SuggestionWords.BotCard(-1, cards) == SuggestionWords.Skip && SuggestionWords.BotCard(9, cards) == SuggestionWords.Skip
            && SuggestionWords.BotCard(-1, cards, SuggestionWords.Sacrifice) == SuggestionWords.Sacrifice);
        Check("a bot pick of an item, relic, node, option or removal: the name alone", Alone(SuggestionWords.BotPick("Anchor"), "Anchor") && Alone(SuggestionWords.BotPick("Card Removal Service"), "Card Removal Service"));
        Check("only the bot's pick is outlined (green); the rules' red and every other option get none",
            Enumerable.Range(0, 3).Select(i => PickMarks.BotOutline(1, i)).SequenceEqual([null, "green", null])
            && Enumerable.Range(0, 3).All(i => PickMarks.BotOutline(-1, i) == null));
        // A non-card pick (relic, potion, removal) in the shop: its own name, never a card's title or Skip, never empty.
        string? potion = SuggestionWords.BotBody("Flex Potion", -1, cards);
        Check("a non-card shop pick (potion) has a non-empty body that is its name, not a card title or Skip", potion == "[gold]Flex Potion[/gold]"
            && cards.All(c => !potion.Contains(c.Name)) && !potion.Contains(SuggestionWords.Skip));
        Check("a non-card pick with no name gives no body (the shop counts it failed instead of drawing an empty box)",
            SuggestionWords.BotBody("", -1, cards) == null && SuggestionWords.BotBody("  ", 0, cards) == null && !SuggestionWords.Named(null));
        Check("every bot pick's body is non-empty: cards, Skip, items",
            Enumerable.Range(-1, 4).All(i => SuggestionWords.BotBody(null, i, cards) is { Length: > 0 }) && SuggestionWords.BotBody("Card Removal Service", -1, cards) is { Length: > 0 });
        Check("one real option shows no box or highlight; two or more do", PickMarks.SoleOption(0) && PickMarks.SoleOption(1) && !PickMarks.SoleOption(2) && !PickMarks.SoleOption(5));
        Check("map pick is a jump only when standing on a node, the pick is not its child and free travel is allowed (connected / jump / start of act)",
            !PickMarks.IsMapJump((3, 4), [(3, 5), (4, 5)], (4, 5), true) && PickMarks.IsMapJump((3, 4), [(3, 5), (4, 5)], (0, 5), true)
            && !PickMarks.IsMapJump(null, [], (2, 1), true) && PickMarks.IsMapJump((3, 4), [], (3, 5), true));
        Check("Winged Boots charges remaining after a flight: 3 left -> 2, 1 left -> 0, never negative",
            PickMarks.WingedLeftAfter(0) == 2 && PickMarks.WingedLeftAfter(2) == 0 && PickMarks.WingedLeftAfter(3) == 0 && PickMarks.WingedLeftAfter(7) == 0);
        Check("Winged Boots used up (no free travel): never a jump, and an unconnected pick is not offered; connected and start-of-act picks still are",
            !PickMarks.IsMapJump((3, 4), [(3, 5)], (0, 5), false) && !PickMarks.MapPickOffered((3, 4), [(3, 5)], (0, 5), false)
            && PickMarks.MapPickOffered((3, 4), [(3, 5)], (3, 5), false) && PickMarks.MapPickOffered(null, [], (2, 1), false)
            && PickMarks.MapPickOffered((3, 4), [(3, 5)], (0, 5), true));
        Check("rewards screen: taking a reward is no suggestion; leaving one, or a potion that needs a discard, is",
            !PickMarks.RewardWorthSuggesting("reward", "CARD", false) && !PickMarks.RewardWorthSuggesting("reward", "GOLD", false) &&
            PickMarks.RewardWorthSuggesting("skip", "SKIP", false) && PickMarks.RewardWorthSuggesting("confirm", "PROCEED", false) &&
            PickMarks.RewardWorthSuggesting("reward", "POTION", true) && !PickMarks.RewardWorthSuggesting("reward", "POTION", false) &&
            PickMarks.RewardWorthSuggesting("potion", "DISCARD.POTION.FIRE_POTION", false) && !PickMarks.RewardWorthSuggesting("potion", "USE.POTION.FIRE_POTION", false));
    }

    /// <summary>Map, rest, reward, treasure and event: identity, the shown call and its fallbacks, the help entries, "taken", the loop-ban feed and the upload check.</summary>
    private static void RoomKinds()
    {
        Console.WriteLine("room kinds");
        BotPicks.Clock = () => _now;
        BotPicks.Enabled = true;
        BotPicks.Reset();
        HelpLog.Reset();
        _now = 0;
        const string net = "abcdef012345";

        // identity: the engine's chosen legal action of each kind
        Check("identity: map node, rest option, reward, treasure, skip and proceed",
            BotPicks.Identify(new("Travel", "map_node", "3_4", 0, 1)) == new BotPickAction("map_node", "3_4", 1) &&
            BotPicks.Identify(new("ChooseOption", "rest_option", "SMITH", 0, 1)) == new BotPickAction("rest_option", "SMITH", 1) &&
            BotPicks.Identify(new("ChooseOption", "reward", "CARD", 0, 2)) == new BotPickAction("reward", "CARD", 2) &&
            BotPicks.Identify(new("ChooseOption", "treasure", "RELIC.X", 0, 0)) == new BotPickAction("treasure", "RELIC.X", 0) &&
            BotPicks.Identify(new("Skip", "skip", "SKIP", 0, 0)) == new BotPickAction("skip", "SKIP", 0) &&
            BotPicks.Identify(new("Proceed", "confirm", "PROCEED", 0, 0)) == new BotPickAction("confirm", "PROCEED", 0) &&
            BotPicks.Identify(new("UsePotion", "potion", "USE.POTION.X", 0, 0)) == null);

        // per kind: the bot answers in time, fails, or is late
        foreach (string kind in new[] { "map", "rest", "reward", "treasure", "event" })
        {
            object s = new();
            BotPickSlot ok = BotPicks.Open(s, kind, 100, 0);
            _now += 80;
            BotPicks.Deliver(Ok(100, 0, new BotPickAction(kind == "map" ? "map_node" : kind == "rest" ? "rest_option" : kind == "event" ? "event_option" : kind, "X", 1)));
            Check($"{kind}: the bot's answer in time is the shown call", ok.State == BotPickState.Bot && BotPicks.IsLive(ok) && Math.Abs(ok.Ms - 80) < 1e-9);
            BotPicks.Settle(ok, kind == "map");
            object s2 = new();
            BotPickSlot fail = BotPicks.Open(s2, kind, 101, 0);
            BotPicks.Deliver(Fail(101, 0));
            Check($"{kind}: a failure falls back (ours, or nothing where we have no call)", fail.State == BotPickState.Ours && fail.Reason == "failed");
            BotPicks.Settle(fail, kind == "map");
            object s3 = new();
            BotPickSlot late = BotPicks.Open(s3, kind, 102, 0);
            _now += 1600;
            BotPicks.Tick();
            BotPicks.Deliver(Ok(102, 0, new BotPickAction("skip", "SKIP", 0)));
            Check($"{kind}: late is ours, the late answer is ignored", late.State == BotPickState.Ours && late.Reason == "late" && late.Pick == null);
            BotPicks.Settle(late, false);
            object s4 = new();
            BotPickSlot chosen = BotPicks.Open(s4, kind, 103, 0);
            BotPicks.Chosen(s4);
            BotPicks.Deliver(Ok(103, 0, new BotPickAction("skip", "SKIP", 0)));
            Check($"{kind}: a choice before the answer ends the wait and the answer is never shown", chosen.State == BotPickState.Closed && chosen.Pick == null);
        }
        Check("bot_health: every room screen has one outcome", BotPicks.Unreconciled == 0);

        // help entries: the shown call, ours under ours, no bars, taken
        var botMap = new BotShown("map_node", "3_4", 1, net, 61.2);
        string[] nodes = ["2_4", "3_4", "5_4"];
        HelpLog.Room("map_pick", 7, nodes, new ShownCall("bot", 1, botMap), 2, asked: false);
        JsonObject m = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("map_pick/bot: call { src, pick }, bot identity with node 3_4, ours kept, not asked, no bars",
            (string)m["kind"]! == "map_pick" && (string)m["call"]!["src"]! == "bot" && (int)m["call"]!["pick"]! == 1 && (string)m["bot"]!["id"]! == "3_4" &&
            (int)m["bot"]!["slot"]! == 1 && (string)m["bot"]!["net"]! == net && (int)m["ours"]!["pick"]! == 2 && !(bool)m["asked"]! && !J(m).Contains("bars"));
        Check("map_pick: a click on the same screen flips asked and adds no entry", HelpLog.Room("map_pick", 7, nodes, new ShownCall("bot", 1, botMap), 2, asked: true) &&
            (bool)((JsonObject)HelpLog.Snapshot()![0]!)["asked"]! && HelpLog.Snapshot()!.Count == 1);
        Check("map_pick: taken is the node moved to", HelpLog.RoomTaken("map_pick", 7, "5_4") && (string)((JsonObject)HelpLog.Snapshot()![0]!)["taken"]! == "5_4" && !HelpLog.RoomTaken("map_pick", 7, "2_4"));
        HelpLog.Room("map_pick", 8, nodes, new ShownCall("ours", 2), null, asked: false);
        JsonObject mo = (JsonObject)HelpLog.Snapshot()![1]!;
        Check("map_pick/ours (the bot failed): call.src ours, no bot, no ours node", (string)mo["call"]!["src"]! == "ours" && (int)mo["call"]!["pick"]! == 2 && mo["bot"] == null && mo["ours"] == null);

        HelpLog.Room("rest", 9, ["REST", "SMITH"], new ShownCall("bot", 1, new BotShown("rest_option", "SMITH", 1, net, 70)), null, asked: false);
        HelpLog.Room("rest", 9, ["REST", "SMITH"], null, null, asked: false);
        JsonObject r = (JsonObject)HelpLog.Snapshot()![2]!;
        Check("rest: bot call, no ours (we have no rest call), and the same screen noted again adds nothing", (string)r["kind"]! == "rest" && (string)r["call"]!["src"]! == "bot" && r["ours"] == null && HelpLog.Snapshot()!.Count == 3);
        Check("rest: taken is the option", HelpLog.RoomTaken("rest", 9, "SMITH"));

        HelpLog.Room("reward", 10, ["CARD", "POTION"], new ShownCall("bot", -1, new BotShown("skip", "SKIP", 0, net, 55)), null, asked: false);
        Check("reward/bot skip: pick is -1", (int)((JsonObject)HelpLog.Snapshot()![3]!)["call"]!["pick"]! == -1);
        Check("reward: taken SKIP", HelpLog.RoomTaken("reward", 10, "SKIP"));
        HelpLog.Room("reward", 10, ["CARD", "POTION"], new ShownCall("bot", 0, new BotShown("reward", "CARD", 0, net, 58)), null, asked: false);
        Check("reward revisit: the same options after a choice are a new entry", HelpLog.Snapshot()!.Count == 5);
        Check("reward revisit: taken goes to the new entry", HelpLog.RoomTaken("reward", 10, "CARD") && (string)((JsonObject)HelpLog.Snapshot()![4]!)["taken"]! == "CARD");

        HelpLog.Room("treasure", 11, ["RELIC.ANCHOR", "RELIC.LANTERN"], new ShownCall("bot", 0, new BotShown("treasure", "RELIC.ANCHOR", 0, net, 40)), null, asked: false);
        Check("treasure: taken is the relic", HelpLog.RoomTaken("treasure", 11, "RELIC.LANTERN"));
        HelpLog.Room("event", 12, ["EVENT.OPT_A", "EVENT.OPT_B"], new ShownCall("bot", 1, new BotShown("event_option", "EVENT.OPT_B", 1, net, 99)), null, asked: false);
        Check("event: bot call and its option", (string)((JsonObject)HelpLog.Snapshot()![6]!)["call"]!["src"]! == "bot" && (string)((JsonObject)HelpLog.Snapshot()![6]!)["bot"]!["id"]! == "EVENT.OPT_B");

        // no real choice (one option or none, e.g. only Proceed after a rest) is never a help entry, whichever screen
        {
            int before = HelpLog.Snapshot()!.Count;
            bool wrote = HelpLog.Room("rest", 90, [], new ShownCall("bot", -1, new BotShown("confirm", "PROCEED", 0, net, 70)), null, asked: false)
                | HelpLog.Room("rest", 91, ["REST"], new ShownCall("bot", 0, new BotShown("rest_option", "REST", 0, net, 70)), null, asked: false)
                | HelpLog.Room("map_pick", 92, ["3_4"], new ShownCall("bot", 0, new BotShown("map_node", "3_4", 0, net, 70)), null, asked: false)
                | HelpLog.Room("reward", 93, ["CARD"], new ShownCall("bot", 0, new BotShown("reward", "CARD", 0, net, 70)), null, asked: false)
                | HelpLog.Event(94, "SOME_EVENT", ["EVENT.ONLY"], null, asked: false)
                | HelpLog.CardSelect(95, "DeckGeneric", null, ["CARD.A"], null, asked: false);
            Check("no-choice screens (rest with only Proceed, one map node, one reward, one event option, one card) write no help entry", !wrote && HelpLog.Snapshot()!.Count == before);
        }
        // a room id with odd characters is cleaned on the way in
        HelpLog.Room("rest", 13, ["REST", "WEIRD OPT:1,2"], new ShownCall("bot", 1, new BotShown("rest_option", "WEIRD OPT:1,2", 1, net, 70)), null, asked: false);
        HelpLog.RoomTaken("rest", 13, "WEIRD OPT:1,2");
        int bad = 0;
        void Walk(JsonNode? n, string where)
        {
            switch (n)
            {
                case JsonObject ob:
                    foreach ((string k, JsonNode? v) in ob) { if (!Safe(k)) { bad++; Console.WriteLine($"  bad key {k} at {where}"); } Walk(v, where + "." + k); }
                    break;
                case JsonArray ar:
                    foreach (JsonNode? v in ar) Walk(v, where + "[]");
                    break;
                case JsonValue v when v.TryGetValue(out string? str):
                    if (!Safe(str)) { bad++; Console.WriteLine($"  bad string \"{str}\" at {where}"); }
                    break;
            }
        }
        Walk(HelpLog.Snapshot(), "help");
        Check("upload check: every string and key of the room entries matches ^[A-Za-z0-9_.\\-]{0,80}$", bad == 0);

        // the loop-ban feed: every room kind's choice reaches the engine as the row of its frame
        var rows = new List<int>();
        using BotNetService svc = BotNetService.Start(true, c => new FakeEngine(0, [0f, 1f, 0f, 0f], null, rows), _ => { }, _ => { }, "test")!;
        for (int i = 0; i < 200 && !svc.Ready; i++) Thread.Sleep(10);
        long id = 500;
        (string Screen, BotAction[] Acts, int Row)[] frames =
        [
            ("map", [new("Travel", "map_node", "2_4", 0, 0), new("Travel", "map_node", "3_4", 0, 1)], 1),
            ("rest", [new("ChooseOption", "rest_option", "REST", 0, 0), new("ChooseOption", "rest_option", "SMITH", 0, 1)], 0),
            ("reward", [new("ChooseOption", "reward", "CARD", 0, 0), new("ChooseOption", "reward", "POTION", 0, 1), new("Proceed", "skip", "SKIP", 0, 0)], 2),
            ("treasure", [new("ChooseOption", "treasure", "RELIC.A", 0, 0), new("Skip", "skip", "SKIP", 0, 0)], 1),
        ];
        foreach ((string screen, BotAction[] acts, int row) in frames)
        {
            id++;
            svc.Submit(Snap(id, 0, screen, acts));
            svc.Submit(new BotChoice(id, 0, acts[row].Kind, acts[row].Id, 0, acts[row].Ordinal, DateTime.UtcNow));
            svc.Drain(TimeSpan.FromSeconds(5));
        }
        Check("loop ban: each room kind's taken choice is recorded as its frame row", rows.SequenceEqual([1, 0, 2, 1]) && svc.TakenRecorded == 4 && svc.TakenUnmatched == 0);
        id++;
        svc.Submit(Snap(id, 0, "reward", frames[2].Acts));
        svc.Submit(new BotChoice(id, 0, "reward", "GOLD", 0, 0, DateTime.UtcNow));
        svc.Drain(TimeSpan.FromSeconds(5));
        Check("loop ban: a choice that is not on its frame records nothing and is counted", rows.Count == 4 && svc.TakenUnmatched == 1);
        HelpLog.Reset();
        BotPicks.Reset();
    }

    private static bool Safe(string s) => s.Length <= 80 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    private static string J(JsonNode? n) => n?.ToJsonString() ?? "null";

    private static void HelpShapes()
    {
        Console.WriteLine("help entry shapes");
        HelpLog.Reset();
        var deck = new Dictionary<string, int> { ["CARD.A"] = 0, ["CARD.B"] = 0 };
        Func<string, int> count = id => deck.GetValueOrDefault(id);
        var bot = new BotShown("card", "CARD.B", 1, "abcdef012345", 131.6);

        // card, bot shown, not asked
        HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("bot", 1, bot));
        JsonObject e = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("card/bot: call is { src, pick } of the shown pick, the bot's identity and ms are there, ours is kept under ours",
            e["call"]!["src"]!.ToString() == "bot" && (int)e["call"]!["pick"]! == 1 && (string)e["bot"]!["kind"]! == "card" && (string)e["bot"]!["id"]! == "CARD.B" &&
            (int)e["bot"]!["slot"]! == 1 && (string)e["bot"]!["net"]! == "abcdef012345" && (double)e["bot"]!["ms"]! == 132 && (int)e["ours"]!["pick"]! == 0);
        Check("card/bot: not asked, and still carries call.src; no bars anywhere", !(bool)e["asked"]! && e["call"]!["src"] != null && !J(e).Contains("bars"));
        deck["CARD.B"] = 1;
        HelpLog.Resolve(count);
        Check("card: taken is recorded from the deck", J(((JsonObject)HelpLog.Take()![0]!)["taken"]) == "[\"CARD.B\"]");

        // card, ours shown
        HelpLog.Reset();
        deck["CARD.B"] = 0;
        HelpLog.Card("card", 5, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("ours", 0));
        JsonObject o = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("card/ours: call carries src ours, pick and today's fields, no bars", o["call"]!["src"]!.ToString() == "ours" && (int)o["call"]!["pick"]! == 0 &&
            o["call"]!["path"] != null && o["bot"] == null && !J(o).Contains("bars"));
        // a click on the same screen flips asked, and a click with the same call changes nothing else
        HelpLog.Card("card", 5, [O("CARD.A"), O("CARD.B")], false, count, asked: true, call: Ours(0), party: 1, shownCall: new ShownCall("ours", 0));
        JsonObject o2 = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("card: a click flips asked and adds no askedDiffers", (bool)o2["asked"]! && o2["askedDiffers"] == null);
        // skip taken (nothing gained, the player moved on)
        HelpLog.Resolve(count, moved: true);
        Check("skip: taken is [SKIP] when the deck gained nothing", J(((JsonObject)HelpLog.Take()![0]!)["taken"]) == "[\"SKIP\"]");

        // bot's skip (-1)
        HelpLog.Reset();
        HelpLog.Card("card", 6, [O("CARD.A")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", -1, new BotShown("skip", "SKIP", 0, "abcdef012345", 90)));
        JsonObject sk = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("card/bot skip: pick is -1", (int)sk["call"]!["pick"]! == -1 && (string)sk["bot"]!["kind"]! == "skip" && sk["ours"] == null);

        // ancient, bot shown; taken
        HelpLog.Reset();
        string[] relics = ["RELIC.A", "RELIC.B", "RELIC.C"];
        HelpLog.Ancient(1, "NEOW", relics, "RELIC.A", null, 0.8, asked: false, shownCall: new ShownCall("bot", 2, new BotShown("event_option", "RELIC.C", 2, "abcdef012345", 140)));
        JsonObject an = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("ancient/bot: call.src bot, pick 2, bot identity, ours kept under ours, no bars, not asked",
            (string)an["call"]!["src"]! == "bot" && (int)an["call"]!["pick"]! == 2 && (string)an["bot"]!["id"]! == "RELIC.C" &&
            (string)an["ours"]!["suggestion"]! == "RELIC.A" && !J(an).Contains("bars") && !(bool)an["asked"]!);
        Check("ancient: taken is the relic chosen", HelpLog.AncientTaken(1, "NEOW", relics, "RELIC.B") && (string)((JsonObject)HelpLog.Snapshot()![0]!)["taken"]! == "RELIC.B");
        HelpLog.Reset();
        HelpLog.Ancient(2, "NEOW", relics, "RELIC.A", null, 0.8, asked: false, shownCall: new ShownCall("ours", 0));
        JsonObject ao = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("ancient/ours: call.src ours, suggestion and weight stay, no bars", (string)ao["call"]!["src"]! == "ours" && (string)ao["suggestion"]! == "RELIC.A" && !J(ao).Contains("bars"));

        // regular event: option text key; taken
        HelpLog.Reset();
        string[] keys = ["EVENT.OPT_A", "EVENT.OPT_B"];
        HelpLog.Event(9, "SOME_EVENT", keys, new ShownCall("bot", 1, new BotShown("event_option", "EVENT.OPT_B", 1, "abcdef012345", 100)), asked: false);
        JsonObject ev = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("event: kind event, call.src bot and the option identity, not asked", (string)ev["kind"]! == "event" && (string)ev["call"]!["src"]! == "bot" && (string)ev["bot"]!["id"]! == "EVENT.OPT_B" && !(bool)ev["asked"]!);
        Check("event: taken is the option's text key", HelpLog.EventTaken(9, "SOME_EVENT", keys, "EVENT.OPT_A") && (string)((JsonObject)HelpLog.Snapshot()![0]!)["taken"]! == "EVENT.OPT_A");
        Check("event: taken is set once", !HelpLog.EventTaken(9, "SOME_EVENT", keys, "EVENT.OPT_B"));

        // shop: bot shown, ours kept under ours, purchases are "taken"
        HelpLog.Reset();
        BotShown shopBot = new("shop_entry", "CARD.B", 4, "abcdef012345", 121.4);
        HelpLog.Card("shop", 8, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", 1, shopBot, 0));
        JsonObject sh = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("shop/bot: call.src bot, pick 1, the bot's identity, ours under ours, no bars, not asked, no deck-diff key",
            (string)sh["kind"]! == "shop" && (string)sh["call"]!["src"]! == "bot" && (int)sh["call"]!["pick"]! == 1 && (string)sh["bot"]!["id"]! == "CARD.B" && (int)sh["bot"]!["slot"]! == 4 &&
            (int)sh["ours"]!["pick"]! == 0 && !J(sh).Contains("bars") && !(bool)sh["asked"]! && sh["_had"] == null);
        Check("shop: purchases (a card, a relic, the removal) are taken, in order", HelpLog.ShopBought(8, "CARD.B") && HelpLog.ShopBought(8, "RELIC.ANCHOR") && HelpLog.ShopBought(8, "CARD_REMOVAL") &&
            J(((JsonObject)HelpLog.Snapshot()![0]!)["taken"]) == "[\"CARD.B\",\"RELIC.ANCHOR\",\"CARD_REMOVAL\"]");
        Check("shop: a purchase on a floor with no shop entry is ignored", !HelpLog.ShopBought(9, "CARD.A"));
        HelpLog.Reset();
        HelpLog.Card("shop", 8, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("ours", 0, null, 0));
        JsonObject so = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("shop/ours: call.src ours with the pick, no bot node", (string)so["call"]!["src"]! == "ours" && (int)so["call"]!["pick"]! == 0 && so["bot"] == null && so["ours"] == null);
        HelpLog.Card("shop", 8, [O("CARD.A"), O("CARD.B")], false, count, asked: true, call: null, party: 1, shownCall: new ShownCall("ours", 0, null, 0));
        Check("shop: a click flips asked with no askedDiffers", (bool)((JsonObject)HelpLog.Snapshot()![0]!)["asked"]! && ((JsonObject)HelpLog.Snapshot()![0]!)["askedDiffers"] == null);
        HelpLog.Reset();
        HelpLog.Card("shop", 8, [O("CARD.A")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", -1, new BotShown("skip", "LEAVE", 0, "abcdef012345", 80)));
        Check("shop/bot leave: pick is -1 and the identity is LEAVE", (int)((JsonObject)HelpLog.Snapshot()![0]!)["call"]!["pick"]! == -1 && (string)((JsonObject)HelpLog.Snapshot()![0]!)["bot"]!["id"]! == "LEAVE");

        // card_select: bot shown / ours (none) / taken, asked flips
        HelpLog.Reset();
        string[] cs = ["CARD.STRIKE_IRONCLAD", "CARD.DEFEND_IRONCLAD", "CARD.BASH"];
        HelpLog.CardSelect(10, "DeckRemoval", "EVENT.BIG_FISH", cs, new ShownCall("bot", 0, new BotShown("card_select", "CARD.STRIKE_IRONCLAD", 0, "abcdef012345", 140)), asked: false);
        JsonObject ce = (JsonObject)HelpLog.Snapshot()![0]!;
        Check("card_select/bot: kind, the prompt's kind and source, call.src bot, pick, bot identity, not asked, no bars",
            (string)ce["kind"]! == "card_select" && (string)ce["select"]! == "DeckRemoval" && (string)ce["source"]! == "EVENT.BIG_FISH" && (string)ce["call"]!["src"]! == "bot" &&
            (int)ce["call"]!["pick"]! == 0 && (string)ce["bot"]!["kind"]! == "card_select" && (int)ce["bot"]!["slot"]! == 0 && !(bool)ce["asked"]! && !J(ce).Contains("bars"));
        Check("card_select: a click flips asked, the same prompt is not a second entry", HelpLog.CardSelect(10, "DeckRemoval", null, cs, null, asked: true) && HelpLog.Snapshot()!.Count == 1 && (bool)((JsonObject)HelpLog.Snapshot()![0]!)["asked"]!);
        Check("card_select: taken is the cards the player chose", HelpLog.CardSelectTaken(10, cs, ["CARD.BASH"]) && J(((JsonObject)HelpLog.Snapshot()![0]!)["taken"]) == "[\"CARD.BASH\"]");
        HelpLog.CardSelect(10, "DeckRemoval", "EVENT.BIG_FISH", cs, null, asked: false);
        Check("card_select: the same options again once the first prompt ended is its own entry, with no call when the bot had none (ours has none here)",
            HelpLog.Snapshot()!.Count == 2 && ((JsonObject)HelpLog.Snapshot()![1]!)["call"] == null);
        Check("card_select: a skip or cancel is taken [] ", HelpLog.CardSelectTaken(10, cs, []) && J(((JsonObject)HelpLog.Snapshot()![1]!)["taken"]) == "[]");

        // ---- the site's upload check: every string (values and keys) must match ^[A-Za-z0-9_.\-]{0,80}$ or the whole run is rejected ----
        HelpLog.Reset();
        BotPicks.Reset();
        string[] relics2 = ["RELIC.A", "RELIC.B"];
        string[] keys2 = ["EVENT.OPT_A", "EVENT.OPT-B.0"];
        string[] odd = ["EVENT.OPT A", "EVENT:OPT,B"];
        HelpLog.Card("card", 1, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("bot", 1, bot));
        HelpLog.Card("card", 2, [O("CARD.A")], false, count, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("bot", -1, new BotShown("skip", "SKIP", 0, "abcdef012345", 90)));
        HelpLog.Card("card", 3, [O("CARD.A")], false, count, asked: false, call: Ours(0), party: 1, shownCall: new ShownCall("ours", 0));
        HelpLog.Ancient(4, "NEOW", relics2, "RELIC.A", null, 0.8, asked: false, shownCall: new ShownCall("bot", 1, new BotShown("event_option", "RELIC.B", 1, "abcdef012345", 140)));
        HelpLog.Event(5, "SOME_EVENT", keys2, new ShownCall("bot", 1, new BotShown("event_option", "EVENT.OPT-B.0", 1, "abcdef012345", 100)), asked: false);
        HelpLog.Event(6, "SOME_EVENT", odd, new ShownCall("bot", 1, new BotShown("event_option", "EVENT:OPT,B", 1, "abcdef012345", 100)), asked: false);
        HelpLog.Card("card", 7, [O("CARD.A")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", 0, new BotShown("map_node", "3,4", 0, "abcdef012345", 100)));
        HelpLog.EventTaken(5, "SOME_EVENT", keys2, "EVENT.OPT_A");
        HelpLog.Card("shop", 11, [O("CARD.A"), O("CARD.B")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", 1, new BotShown("shop_entry", "CARD.B", 4, "abcdef012345", 121), 0));
        HelpLog.Card("shop", 12, [O("CARD.A")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("bot", -1, new BotShown("potion", "USE.POTION.FIRE", 0, "abcdef012345", 121)));
        HelpLog.Card("shop", 13, [O("CARD.A")], false, count, asked: false, call: null, party: 1, shownCall: new ShownCall("ours", 0, null, 0));
        HelpLog.ShopBought(11, "CARD.B");
        HelpLog.ShopBought(11, "RELIC.ANCHOR");
        HelpLog.ShopBought(11, "CARD_REMOVAL");
        HelpLog.ShopBought(12, "POTION.FIRE_POTION");
        HelpLog.CardSelect(14, "DeckUpgrade", "RELIC.WAR_PAINT", ["CARD.STRIKE_IRONCLAD", "CARD.BASH"], new ShownCall("bot", 1, new BotShown("card_select", "CARD.BASH", 1, "abcdef012345", 140)), asked: true);
        HelpLog.CardSelect(15, "DeckGeneric", "odd source:with spaces,and,commas", ["CARD.A", "CARD.B"], new ShownCall("bot", -1, new BotShown("skip", "CANCEL", 0, "abcdef012345", 140)), asked: false);
        HelpLog.CardSelectTaken(14, ["CARD.STRIKE_IRONCLAD", "CARD.BASH"], ["CARD.BASH"]);
        // bot_health: every outcome the bot's counts can name, including reasons with odd characters
        BotPickSlot h1 = BotPicks.Open(new object(), "card_reward", 90, 0);
        BotPicks.Deliver(Ok(90, 0, new BotPickAction("card", "CARD.B", 1)));
        BotPicks.Settle(h1, true);
        BotPickSlot h2 = BotPicks.Open(new object(), "card_reward", 91, 0);
        BotPicks.Deliver(Fail(91, 0, "skipped_no network:for X,y"));
        BotPicks.Settle(h2, true);
        JsonObject? health = BotPicks.HealthJson();
        int bad = 0;
        void Walk(JsonNode? n, string where)
        {
            switch (n)
            {
                case JsonObject ob:
                    foreach ((string k, JsonNode? v) in ob) { if (!Safe(k)) { bad++; Console.WriteLine($"  bad key {k} at {where}"); } Walk(v, where + "." + k); }
                    break;
                case JsonArray ar:
                    foreach (JsonNode? v in ar) Walk(v, where + "[]");
                    break;
                case JsonValue v when v.TryGetValue(out string? str):
                    if (!Safe(str)) { bad++; Console.WriteLine($"  bad string \"{str}\" at {where}"); }
                    break;
            }
        }
        Walk(HelpLog.Snapshot(), "help");
        Walk(health, "bot_health");
        Check("upload check: every string and key in every help entry and bot_health matches ^[A-Za-z0-9_.\\-]{0,80}$", bad == 0 && health != null);
        HelpLog.Reset();
        BotPicks.Reset();
    }
}
