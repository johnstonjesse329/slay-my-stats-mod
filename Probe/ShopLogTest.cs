using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the shop log (<see cref="ShopLog"/>, <see cref="ShopShelf"/>) on the game's own shop entry and inventory
/// objects, filled by hand; purchases are stood in for. The Harmony hooks do not run here: only their targets' names are
/// checked against the game. Needs no game or Steam.</summary>
public static class ShopLogTest
{
    /// <summary>A run with no current room, so a shop entry's price is its own.</summary>
    public class NoRoom : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == "get_CurrentRoom" ? null : throw new NotSupportedException(method.Name);
    }

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Set(object on, string field, object? value)
    {
        for (Type? type = on.GetType(); type != null; type = type.BaseType)
        {
            if (type.GetField(field, Private | BindingFlags.DeclaredOnly) is not { } found) continue;
            found.SetValue(on, value);
            return;
        }
        throw new MissingFieldException(field);
    }

    private static void Property(object on, string name, object? value) => Set(on, $"<{name}>k__BackingField", value);

    private static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static readonly Lazy<CardModel[]> Cards = new(() => [new StrikeIronclad(), new DefendIronclad(), new Bash(), new Anger()]);
    private static readonly Lazy<RelicModel[]> Relics = new(() => [new Anchor(), new Lantern(), new Vajra()]);
    private static readonly Lazy<PotionModel[]> Potions = new(() => [new FirePotion(), new BlockPotion()]);

    private static Player Seat(int gold)
    {
        Player player = Blank<Player>();
        Set(player, "_runState", DispatchProxy.Create<IRunState, NoRoom>());
        Set(player, "_gold", gold);
        return player;
    }

    private static T Entry<T>(Player player, int slot, int cost) where T : MerchantEntry
    {
        T entry = Blank<T>();
        Set(entry, "_player", player);
        Set(entry, "_cost", cost);
        entry.Id = (uint)slot;
        return entry;
    }

    /// <summary>Slot 0 and 1 cards (1 on sale), 2 a relic, 3 a potion, 4 the card removal, in the game's order.</summary>
    private sealed class Shop
    {
        public readonly Player Player;
        public readonly MerchantCardEntry Card, Sale;
        public readonly MerchantRelicEntry Relic;
        public readonly MerchantPotionEntry Potion;
        public readonly MerchantCardRemovalEntry Removal;
        public readonly MerchantInventory Inventory;

        public Shop(int gold)
        {
            Player = Seat(gold);
            Card = Entry<MerchantCardEntry>(Player, 0, 52);
            Property(Card, "CreationResult", new CardCreationResult(Cards.Value[0]));
            Sale = Entry<MerchantCardEntry>(Player, 1, 37);
            Property(Sale, "CreationResult", new CardCreationResult(Cards.Value[1]));
            Property(Sale, "IsOnSale", true);
            Relic = Entry<MerchantRelicEntry>(Player, 2, 160);
            Property(Relic, "Model", Relics.Value[0]);
            Potion = Entry<MerchantPotionEntry>(Player, 3, 49);
            Property(Potion, "Model", Potions.Value[0]);
            Removal = Entry<MerchantCardRemovalEntry>(Player, 4, 75);
            Inventory = new MerchantInventory(Player, [Card, Sale], [], [Relic], [Potion], Removal, []);
        }

        public void Pay(MerchantEntry entry, bool ignoreCost = false) => Set(Player, "_gold", Player.Gold - (ignoreCost ? 0 : entry.Cost));
    }

    /// <summary>A reader of the log: the shelf after the first <paramref name="buys"/> purchases, as the JSON rows.</summary>
    private static string Rebuild(JsonObject entry, int buys)
    {
        SortedDictionary<int, string> shelf = [];
        foreach (JsonNode? row in entry["shelf"]!.AsArray()) shelf[(int)row![0]!] = row.ToJsonString();
        foreach (JsonNode? buy in entry["buys"]!.AsArray().Take(buys))
        {
            foreach (JsonNode? row in buy!["set"]!.AsArray()) shelf[(int)row![0]!] = row.ToJsonString();
            foreach (JsonNode? slot in buy["gone"]!.AsArray()) shelf.Remove((int)slot!);
        }
        return string.Join(";", shelf.Values);
    }

    private static string True(MerchantInventory inventory) => string.Join(";", ShopShelf.Read(inventory)
        .Select(i => i.Sale ? $"[{i.Slot},\"{i.Id}\",{i.Price},1]" : $"[{i.Slot},\"{i.Id}\",{i.Price}]"));

    private static JsonObject At(int floor, int seat) => (JsonObject)ShopLog.Take()!
        .Single(e => (int)e!["floor"]! == floor && (int)e["seat"]! == seat)!;

    private enum Mistake { None, ExtraRead, LostRestock }

    /// <summary>Two players' shops through openings, purchases, gold changes, a reload, a rebuilt Fake Merchant and leaving.
    /// True when the shelf was read exactly once per recorded opening and purchase and every shelf a reader rebuilds is the true
    /// one. A planted mistake has to make it false.</summary>
    private static bool Scenario(Mistake mistake, Action<string, bool>? check)
    {
        int reads = 0, wanted = 0;
        bool shelves = true;
        List<(int Floor, int Seat, int Buys, string Shelf)> seen = [];
        Func<IReadOnlyList<ShopItem>> Counted(Shop shop) => () => { reads++; return ShopShelf.Read(shop.Inventory); };
        void Open(int floor, int seat, Shop shop, bool inEvent = false)
        {
            if (ShopLog.Open(floor, seat, shop.Player.Gold, inEvent, Counted(shop))) wanted++;
        }
        void Finish(int floor, int seat, Shop shop, MerchantEntry entry)
        {
            if (ShopLog.Bought(floor, seat, entry, (int)entry.Id!.Value, shop.Player.Gold, Counted(shop))) wanted++;
            seen.Add((floor, seat, At(floor, seat)["buys"]!.AsArray().Count, True(shop.Inventory)));
        }
        void Rebuilt()
        {
            foreach (var (floor, seat, buys, shelf) in seen)
            {
                JsonObject entry = At(floor, seat);
                if (mistake == Mistake.LostRestock && entry["buys"]!.AsArray().Count > 0) entry["buys"]![0]!["set"] = new JsonArray();
                shelves &= Rebuild(entry, buys) == shelf && entry["gap"] == null;
            }
            seen.Clear();
        }

        ShopLog.Reset();
        ShopLog.Restoring(-1);
        int rebuilds = ShopLog.Rebuilds;
        Shop first = new(400), second = new(500);
        Open(7, 0, first);
        Open(7, 1, second);
        seen.Add((7, 0, 0, True(first.Inventory)));
        seen.Add((7, 1, 0, True(second.Inventory)));
        check?.Invoke("two players open: one read each", reads == 2);

        bool gold = ShopLog.Gold(7, 0, 410, false) && !ShopLog.Gold(7, 0, 410, false) && !ShopLog.Gold(8, 0, 1, false) && (int)At(7, 0)["gold"]! == 410;
        check?.Invoke("room entered: gold updated before any purchase, without a read", gold && reads == 2);

        // The Courier: seat 1's relic is restocked.
        ShopShelf.Begin(second.Relic, false, 7, 1);
        second.Pay(second.Relic);
        Property(second.Relic, "Model", Relics.Value[1]);
        Set(second.Relic, "_cost", 141);
        Finish(7, 1, second, second.Relic);
        check?.Invoke("restock: only the restocked place is in set",
            At(7, 1)["buys"]![0]!.ToJsonString() == """{"slot":2,"id":"RELIC.ANCHOR","price":160,"gold":500,"after":340,"set":[[2,"RELIC.LANTERN",141]],"gone":[]}""");

        // A Membership Card: the purchase reprices what is left.
        ShopShelf.Begin(first.Relic, false, 7, 0);
        first.Pay(first.Relic);
        Property(first.Relic, "Model", null);
        foreach (MerchantEntry left in new MerchantEntry[] { first.Card, first.Potion, first.Removal }) Set(left, "_cost", left.Cost / 2);
        Finish(7, 0, first, first.Relic);
        check?.Invoke("repricing: the new prices are in set, the bought place in gone",
            At(7, 0)["buys"]![0]!["set"]!.ToJsonString() == """[[0,"CARD.STRIKE_IRONCLAD",26],[3,"POTION.FIRE_POTION",24],[4,"CARD_REMOVAL",37]]"""
            && At(7, 0)["buys"]![0]!["gone"]!.ToJsonString() == "[2]");

        // Seat 0's card removal waits for its pick while seat 1 buys a card.
        ShopShelf.Begin(first.Removal, false, 7, 0);
        ShopShelf.Begin(second.Card, false, 7, 1);
        second.Pay(second.Card);
        Property(second.Card, "CreationResult", null);
        Finish(7, 1, second, second.Card);
        first.Pay(first.Removal);
        Property(first.Removal, "Used", true);
        Finish(7, 0, first, first.Removal);
        check?.Invoke("interleaved seats: each purchase keeps its own item, price and gold",
            (string?)At(7, 1)["buys"]![1]!["id"] == "CARD.STRIKE_IRONCLAD" && (int)At(7, 1)["buys"]![1]!["price"]! == 52
            && (string?)At(7, 0)["buys"]![1]!["id"] == "CARD_REMOVAL" && (int)At(7, 0)["buys"]![1]!["price"]! == 37
            && (int)At(7, 0)["buys"]![1]!["gold"]! == 240 && (int)At(7, 0)["buys"]![1]!["after"]! == 203);

        // A Foul Potion at the merchant.
        int before = reads;
        bool moved = ShopLog.Moved(7, 0, 313) && !ShopLog.Moved(3, 0, 9) && !ShopLog.Moved(7, 2, 9);
        Set(first.Player, "_gold", 313);
        check?.Invoke("gold change in the shop: [purchases so far, gold after], only with an entry, and no shelf read",
            moved && At(7, 0)["moves"]!.ToJsonString() == "[[2,313]]" && At(7, 1)["moves"] == null && reads == before);

        // Lord's Parasol: nothing is paid.
        ShopShelf.Begin(first.Potion, true, 7, 0);
        Property(first.Potion, "Model", null);
        Finish(7, 0, first, first.Potion);
        check?.Invoke("free purchase: price 0", (int)At(7, 0)["buys"]![2]!["price"]! == 0 && (int)At(7, 0)["buys"]![2]!["after"]! == 313);
        check?.Invoke("room entered after a purchase changes nothing", !ShopLog.Gold(7, 0, 999, false));
        Rebuilt();

        // Quit and continue inside the shop: the checkpoint comes back and the shop is built again.
        JsonArray saved = ShopLog.Snapshot()!;
        ShopLog.Reset();
        ShopLog.Restore(saved);
        check?.Invoke("restore: the entries come back as saved", ShopLog.Take()!.ToJsonString() == saved.ToJsonString());
        Shop again = new(400);
        before = reads;
        Open(7, 0, again);
        seen.Add((7, 0, 0, True(again.Inventory)));
        check?.Invoke("reload: the entry is replaced, its purchases and gold changes undone, one read",
            At(7, 0)["buys"]!.AsArray().Count == 0 && At(7, 0)["moves"] == null && reads == before + 1 && ShopLog.Take()!.Count == 2);
        Rebuilt();

        // Fake Merchant: bought from, fought, quit and continued, so the game builds the event's shop again.
        Shop fake = new(300);
        Open(9, 0, fake, inEvent: true);
        ShopShelf.Begin(fake.Relic, false, 9, 0);
        fake.Pay(fake.Relic);
        Property(fake.Relic, "Model", null);
        Finish(9, 0, fake, fake.Relic);
        Rebuilt();
        saved = ShopLog.Snapshot()!;
        ShopLog.Restoring(9);
        ShopLog.Reset();
        ShopLog.Restore(saved);
        before = reads;
        Open(9, 0, new Shop(140), inEvent: true);
        check?.Invoke("rebuilt Fake Merchant: the entry is kept, no read, its gold left alone",
            reads == before && !ShopLog.Gold(9, 0, 999, true) && ShopLog.Take()!.ToJsonString() == saved.ToJsonString());
        ShopLog.Restoring(-1);

        // Leaving has no hook: nothing more is read, whatever is asked of the log.
        before = reads;
        ShopLog.Take();
        ShopLog.Snapshot();
        check?.Invoke("leaving: no read", reads == before);
        check?.Invoke("shelves are held: no purchase so far rebuilt one from its entry", ShopLog.Rebuilds == rebuilds);

        if (mistake == Mistake.ExtraRead) Counted(second)();
        check?.Invoke($"reads: {reads} for {wanted} recorded openings and purchases", reads == wanted && wanted == 10);
        check?.Invoke("every shelf rebuilt from the log is the true one", shelves);
        ShopLog.Reset();
        return reads == wanted && shelves;
    }

    /// <summary>The hooks' targets as the game has them: Harmony binds a patch's parameters by name.</summary>
    private static bool Binds(Type type, string method, params string[] parameters) =>
        type.GetMethod(method, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) is { } found
        && parameters.All(p => found.GetParameters().Any(q => q.Name == p));

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        Check("scenario: passes", Scenario(Mistake.None, Check));
        Check("planted mistake, one extra shelf read: the check fails", !Scenario(Mistake.ExtraRead, null));
        Check("planted mistake, a restock left out of the log: the check fails", !Scenario(Mistake.LostRestock, null));

        Check("hooks: the game has the methods and parameter names",
            Binds(typeof(MerchantSynchronizer), "SetMerchantInventory", "player", "inventory")
            && Binds(typeof(MerchantEntry), "OnTryPurchaseUnsynchronized", "ignoreCost")
            && Binds(typeof(MerchantInventory), "UpdateEntries", "boughtEntry")
            && Binds(typeof(EventRoom), "EnterInternal", "runState", "isRestoringRoomStackBase")
            && Binds(typeof(Hook), "AfterGoldGained", "player")
            && Binds(typeof(PlayerCmd), "LoseGold", "player", "goldLossType"));

        // What is read off the game's entries.
        ShopLog.Reset();
        Player buyer = Seat(212);
        BlitzMerchantCardUpgradeEntry blitz = Entry<BlitzMerchantCardUpgradeEntry>(buyer, 0, 0);
        MerchantInventory picks = new(buyer, [], [], [], [], null, [blitz]);
        Check("blitz: BLITZ.<entry type>, price 0",
            ShopShelf.Read(picks).SequenceEqual([new ShopItem(0, "BLITZ.BlitzMerchantCardUpgradeEntry", 0, false)]));
        blitz.SetUsed();
        Check("blitz: a used one is left out", ShopShelf.Read(picks).Count == 0);

        Shop shop = new(212);
        ShopLog.Open(7, 0, 212, false, () => ShopShelf.Read(shop.Inventory));
        const string opened = """[{"floor":7,"seat":0,"gold":212,"shelf":[[0,"CARD.STRIKE_IRONCLAD",52],[1,"CARD.DEFEND_IRONCLAD",37,1],[2,"RELIC.ANCHOR",160],[3,"POTION.FIRE_POTION",49],[4,"CARD_REMOVAL",75]],"buys":[]}]""";
        Check("exact JSON", ShopLog.Take()!.ToJsonString() == opened);
        JsonArray fresh = ShopLog.Snapshot()!;

        // Chains a reader must not trust.
        bool Gapped() => At(7, 0)["gap"] != null;
        void Fresh()
        {
            ShopLog.Reset();
            ShopLog.Restore(fresh);
        }
        IReadOnlyList<ShopItem> Read() => ShopShelf.Read(shop.Inventory);
        Check("gap: a purchase whose start was missed", ShopLog.Bought(7, 0, new object(), 0, 100, Read) && Gapped()
            && At(7, 0)["buys"]!.AsArray().Count == 0);
        Fresh();
        object other = new();
        ShopLog.Begin(other, 7, 0, "CARD.BASH", 1, 212);
        Check("gap: the place held something else", ShopLog.Bought(7, 0, other, 0, 100, Read) && Gapped());
        Fresh();
        Property(shop.Potion, "Model", null);
        ShopShelf.Begin(shop.Potion, false, 7, 0);
        Check("an empty place holds no purchase", ShopLog.Bought(7, 0, shop.Potion, 3, 212, Read) && Gapped());
        Fresh();
        ShopLog.Begin(other, 7, 0, "CARD.STRIKE_IRONCLAD", 1, 212);
        ShopLog.Cancel(other);
        Check("gap: a cancelled start", ShopLog.Bought(7, 0, other, 0, 100, Read) && Gapped());
        Fresh();
        for (int i = 0; i <= ShopLog.MaxBuys; i++)
        {
            if (i == ShopLog.MaxBuys) Check("cap: 40 purchases without a gap", !Gapped() && At(7, 0)["buys"]!.AsArray().Count == 40);
            ShopLog.Begin(other, 7, 0, "CARD.STRIKE_IRONCLAD", 1, 212);
            ShopLog.Bought(7, 0, other, 0, 211, i == ShopLog.MaxBuys ? () => throw new InvalidOperationException("read past the cap") : Read);
        }
        Check("cap: the 41st marks a gap and reads nothing", Gapped() && At(7, 0)["buys"]!.AsArray().Count == 40);
        Fresh();
        for (int i = 0; i < ShopLog.MaxMoves; i++) ShopLog.Moved(7, 0, i);
        Check("cap: 40 gold changes without a gap", !Gapped() && At(7, 0)["moves"]!.AsArray().Count == 40);
        Check("cap: the 41st marks a gap", ShopLog.Moved(7, 0, 41) && Gapped() && At(7, 0)["moves"]!.AsArray().Count == 40
            && !ShopLog.Gap(7, 0));
        ShopLog.Reset();
        for (int f = 0; f < 120; f++) ShopLog.Open(f, 0, 0, false, () => []);
        Check("cap: at most 100 entries", ShopLog.Take()!.Count == 100);

        // Gold that changes while a purchase is under way (Lucky Fysh pays before the price is taken).
        Shop paying = new(212);
        ShopLog.Reset();
        ShopLog.Open(7, 0, 212, false, () => ShopShelf.Read(paying.Inventory));
        ShopLog.Moved(7, 0, 220);
        ShopShelf.Begin(paying.Card, false, 7, 0);
        ShopLog.Moved(7, 0, 235);
        ShopLog.Moved(7, 0, 183);
        Property(paying.Card, "CreationResult", null);
        ShopLog.Bought(7, 0, paying.Card, 0, 183, () => ShopShelf.Read(paying.Inventory));
        Check("gold changes during a purchase are in the buy, the earlier one stays in moves",
            At(7, 0)["buys"]![0]!["during"]!.ToJsonString() == "[235,183]" && At(7, 0)["moves"]!.ToJsonString() == "[[0,220]]");
        ShopShelf.Begin(paying.Sale, false, 7, 0);
        ShopLog.Moved(7, 0, 190);
        Property(paying.Sale, "CreationResult", null);
        ShopLog.Bought(7, 0, paying.Sale, 1, 153, () => ShopShelf.Read(paying.Inventory));
        ShopShelf.Begin(paying.Relic, false, 7, 0);
        Property(paying.Relic, "Model", null);
        ShopLog.Bought(7, 0, paying.Relic, 2, 0, () => ShopShelf.Read(paying.Inventory));
        Check("a buy with no gold change has no during", At(7, 0)["buys"]![1]!["during"]!.ToJsonString() == "[190]"
            && At(7, 0)["buys"]![2]!["during"] == null && At(7, 0)["moves"]!.ToJsonString() == "[[0,220]]");
        // A card removal the player backs out of never completes.
        ShopShelf.Begin(paying.Removal, false, 7, 0);
        ShopLog.Moved(7, 0, 60);
        ShopShelf.Begin(paying.Potion, false, 7, 0);
        Property(paying.Potion, "Model", null);
        ShopLog.Bought(7, 0, paying.Potion, 3, 11, () => ShopShelf.Read(paying.Inventory));
        Check("a cancelled purchase leaves its gold changes in moves",
            At(7, 0)["moves"]!.ToJsonString() == "[[0,220],[3,60]]" && At(7, 0)["buys"]![3]!["during"] == null);

        // Maw Bank pays after the shop is made, while the room is being entered: the payment is noted as a move first.
        Shop bank = new(100);
        ShopLog.Reset();
        ShopLog.Open(5, 0, 100, false, () => ShopShelf.Read(bank.Inventory));
        ShopLog.Moved(5, 0, 112);
        Check("gold paid on entry is in the opening gold only, not also a move",
            ShopLog.Gold(5, 0, 112, false) && (int)At(5, 0)["gold"]! == 112 && At(5, 0)["moves"] == null);
        ShopLog.Moved(5, 0, 130);
        ShopLog.Moved(5, 0, 112);
        Check("gold back to the opening figure by room entry leaves no moves",
            ShopLog.Gold(5, 0, 112, false) && At(5, 0)["moves"] == null);

        // A purchase after a restore rebuilds the shelf from the entry, once.
        Shop resumed = new(400);
        ShopLog.Reset();
        ShopLog.Open(7, 0, 400, false, () => ShopShelf.Read(resumed.Inventory));
        ShopShelf.Begin(resumed.Card, false, 7, 0);
        Property(resumed.Card, "CreationResult", null);
        ShopLog.Bought(7, 0, resumed.Card, 0, 348, () => ShopShelf.Read(resumed.Inventory));
        JsonArray held = ShopLog.Snapshot()!;
        ShopLog.Reset();
        ShopLog.Restore(held);
        int rebuilds = ShopLog.Rebuilds;
        Set(resumed.Potion, "_cost", 20);
        ShopShelf.Begin(resumed.Relic, false, 7, 0);
        Property(resumed.Relic, "Model", null);
        ShopLog.Bought(7, 0, resumed.Relic, 2, 188, () => ShopShelf.Read(resumed.Inventory));
        ShopShelf.Begin(resumed.Sale, false, 7, 0);
        Property(resumed.Sale, "CreationResult", null);
        ShopLog.Bought(7, 0, resumed.Sale, 1, 151, () => ShopShelf.Read(resumed.Inventory));
        Check("restore then buy: the changes are against the restored shelf, rebuilt once",
            !Gapped() && ShopLog.Rebuilds == rebuilds + 1
            && At(7, 0)["buys"]![1]!["set"]!.ToJsonString() == """[[3,"POTION.FIRE_POTION",20]]"""
            && At(7, 0)["buys"]![1]!["gone"]!.ToJsonString() == "[2]" && At(7, 0)["buys"]![2]!["gone"]!.ToJsonString() == "[1]"
            && Rebuild(At(7, 0), 3) == True(resumed.Inventory));

        // A rebuilt event with nothing held for it: its full shelf cannot be trusted.
        ShopLog.Reset();
        ShopLog.Restoring(9);
        Check("rebuilt event, nothing held: recorded with a gap",
            ShopLog.Open(9, 0, 140, true, () => ShopShelf.Read(new Shop(140).Inventory)) && At(9, 0)["gap"] != null);
        // The restored floor is only about the event: a later run's shop room on that floor is not affected.
        ShopLog.Reset();
        ShopLog.Open(9, 0, 140, false, () => []);
        Check("restored floor: a shop room on it has no gap and takes the gold",
            At(9, 0)["gap"] == null && ShopLog.Gold(9, 0, 150, false) && !ShopLog.Gold(9, 0, 160, true));
        ShopLog.Restoring(-1);

        // Through the checkpoint file and the uploader.
        ShopLog.Reset();
        ShopLog.Restore(fresh);
        Check("empty: nothing to send", ShopLog.ForUpload(new JsonArray()) == null && ShopLog.ForUpload(null) == null);
        string dir = Directory.CreateTempSubdirectory("smst-shops").FullName;
        try
        {
            string file = Path.Combine(dir, "1700000000.json");
            CheckpointFile.Write(file, new JsonObject { ["shops"] = ShopLog.Snapshot() }.ToJsonString(), "", whole: false);
            Check("checkpoint: shops are read back", CheckpointFile.Read(file).Shops!.ToJsonString() == opened);
            CheckpointFile.Write(file, "{\"maps\":null}", "", whole: false);
            Check("checkpoint: an older one has none", CheckpointFile.Read(file).Shops == null);

            string Sent(string name, JsonArray? shops)
            {
                string queue = Path.Combine(dir, name);
                Uploader uploader = new(new Uri("https://example.invalid/mod"), queue, () => throw new InvalidOperationException("no network"), _ => { }, "0.0.0");
                uploader.Enqueue("""{"start_time":1700000000,"win":true}""", mods: [], shops: shops);
                return File.ReadAllText(Directory.GetFiles(queue, "*.json").Single());
            }
            string without = Sent("without", null);
            Check("upload: shops are in the mod's note",
                JsonNode.Parse(Sent("with", ShopLog.Take()))!["slay_my_stats_mod"]!["shops"]!.ToJsonString() == opened);
            Check("upload: with no shops it is byte for byte what it was", !without.Contains("shops") && Sent("none", new JsonArray()) == without);

            // A solo run over the size limit is tried again without the shop log before it is dropped.
            const string solo = """{"start_time":1700000000,"win":true}""";
            JsonArray Many() => new(Enumerable.Range(0, 40).Select(f => (JsonNode?)new JsonObject { ["floor"] = f, ["x"] = Guid.NewGuid().ToString("N") }).ToArray());
            var bare = ChestTest.Upload(Path.Combine(dir, "fits-bare"), solo, null, 1_000_000);
            var whole = ChestTest.Upload(Path.Combine(dir, "fits"), solo, null, 1_000_000, Many());
            Check("size: under the limit the shops are sent", whole.Stored!.Contains("\"shops\"") && !whole.Log.Contains("Sending it without"));
            long limit = ChestTest.Gzipped(bare.Stored!);
            var cut = ChestTest.Upload(Path.Combine(dir, "cut"), solo, null, limit, Many());
            Check("size: over it with shops only, sent without, the run as it was before",
                cut.Stored == bare.Stored && cut.Log.Contains("Sending it without") && !cut.Log.Contains("Dropping"));
            var chestsOnly = ChestTest.Upload(Path.Combine(dir, "chests-only"), solo, Many(), 1_000_000);
            var kept = ChestTest.Upload(Path.Combine(dir, "keep-chests"), solo, Many(), ChestTest.Gzipped(chestsOnly.Stored!) + 100, Many());
            Check("size: over it with both but not with chests alone, only the shops are left out",
                kept.Stored!.Contains("\"chests\"") && !kept.Stored.Contains("\"shops\"") && kept.Log.Contains("with its shop log."));
            var both = ChestTest.Upload(Path.Combine(dir, "both"), solo, Many(), limit, Many());
            Check("size: over it with chests and shops, both left out", both.Stored == bare.Stored && !both.Log.Contains("Dropping"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            ShopLog.Reset();
        }

        Console.WriteLine(ok ? "shops: all ok" : "shops: FAILED");
        return ok ? 0 : 1;
    }
}
