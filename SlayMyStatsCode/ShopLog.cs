using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One thing on a shop shelf: its place in the shop's entry list, its id, the price shown and whether it is on sale.</summary>
public sealed record ShopItem(int Slot, string Id, int Price, bool Sale);

/// <summary>
/// What every player's shop showed and what was bought there, sent with the run as "shops" (left out when there is none) and
/// kept in the checkpoint like "chests". One entry per floor and seat (an index in the run's player list; no ids or names):
/// the shelf as it opened and, per purchase, only the places that changed, so a reader can rebuild the shelf at any point.
/// "moves" (left out when empty) holds gold that changed in the shop other than by paying a price, each as
/// [purchases recorded before it, gold held after it].
/// An entry with "gap": true missed something, so its chain must not be trusted. The shelf is asked for once when an entry is
/// opened and once per purchase, never otherwise. No Godot or game types, so the probe can link it.
/// </summary>
public static class ShopLog
{
    public const int MaxEntries = 100;
    public const int MaxBuys = 40;
    public const int MaxMoves = 40;

    /// <summary>A purchase that has started: what is being bought, the price it was shown at (0 when free) and the gold before.</summary>
    private sealed record Pending(string Id, int Price, int Gold);

    private static readonly List<JsonObject> Entries = [];
    // Per shop entry, not one for all: a card removal waits for its pick while other players buy.
    private static readonly ConditionalWeakTable<object, Pending> Holds = new();
    // The floor whose event was rebuilt under a finished fight on load (see Restoring). Reset leaves it: the checkpoint
    // is loaded between that and the shop opening.
    private static int _restored = -1;

    public static void Reset() => Entries.Clear();

    /// <summary>The entries as they are sent, or null when there are none.</summary>
    public static JsonArray? Take() => Snapshot();

    /// <summary>A copy of the entries for the checkpoint, or null when there are none.</summary>
    public static JsonArray? Snapshot() => Entries.Count == 0 ? null : new JsonArray(Entries.Select(e => e.DeepClone()).ToArray());

    /// <summary>A saved copy of <paramref name="shops"/> made fit to send, or null when it holds nothing.</summary>
    public static JsonArray? ForUpload(JsonArray? shops) => shops is { Count: > 0 } ? (JsonArray)shops.DeepClone() : null;

    public static void Restore(JsonArray? shops)
    {
        if (shops == null) return;
        foreach (JsonObject e in shops.OfType<JsonObject>()) Put((JsonObject)e.DeepClone());
    }

    /// <summary>An event room is being entered. <paramref name="floor"/> is its floor when the game is only rebuilding it under
    /// a finished fight (quit and continue after a Fake Merchant fight), else -1.</summary>
    public static void Restoring(int floor) => _restored = floor;

    /// <summary>
    /// A player's shop was created: replaces what was held for this floor and seat, which undoes purchases a reload threw
    /// away. A rebuilt event (<see cref="Restoring"/>) makes a full shelf again although the purchases stayed, so there
    /// the held entry is kept and the shelf is not read. Returns whether the log changed.
    /// </summary>
    public static bool Open(int floor, int seat, int gold, bool inEvent, Func<IReadOnlyList<ShopItem>> shelf)
    {
        int at = Find(floor, seat);
        if (at >= 0 ? inEvent && floor == _restored : Entries.Count >= MaxEntries) return false;
        Put(new JsonObject
        {
            ["floor"] = floor,
            ["seat"] = seat,
            ["gold"] = gold,
            ["shelf"] = Rows(shelf()),
            ["buys"] = new JsonArray(),
        });
        return true;
    }

    /// <summary>A purchase of <paramref name="entry"/> (the shop's own object for that place) is starting.</summary>
    public static void Begin(object entry, string id, int price, int gold) => Holds.AddOrUpdate(entry, new Pending(id, price, gold));

    /// <summary>Forgets a started purchase of <paramref name="entry"/>.</summary>
    public static void Cancel(object entry) => Holds.Remove(entry);

    /// <summary>The purchase of <paramref name="entry"/> at <paramref name="slot"/> went through and the shop has updated itself.
    /// Returns whether the log changed.</summary>
    public static bool Bought(int floor, int seat, object entry, int slot, int after, Func<IReadOnlyList<ShopItem>> shelf)
    {
        bool started = Holds.TryGetValue(entry, out Pending? held);
        Holds.Remove(entry);
        int at = Find(floor, seat);
        if (at < 0) return false;
        JsonObject shop = Entries[at];
        JsonArray buys = shop["buys"]!.AsArray();
        if (!started || buys.Count >= MaxBuys) return Gap(floor, seat);

        Dictionary<int, ShopItem> before = Held(shop);
        IReadOnlyList<ShopItem> now = shelf();
        if (!before.TryGetValue(slot, out ShopItem? was) || was.Id != held!.Id) shop["gap"] = true;
        HashSet<int> stocked = now.Select(i => i.Slot).ToHashSet();
        buys.Add((JsonNode)new JsonObject
        {
            ["slot"] = slot,
            ["id"] = held!.Id,
            ["price"] = held.Price,
            ["gold"] = held.Gold,
            ["after"] = after,
            ["set"] = Rows(now.Where(i => !before.TryGetValue(i.Slot, out ShopItem? old) || old != i)),
            ["gone"] = new JsonArray(before.Keys.Where(s => !stocked.Contains(s)).Order().Select(s => (JsonNode?)s).ToArray()),
        });
        return true;
    }

    /// <summary>Gold changed in a shop other than by paying a price (a Foul Potion at the merchant, a relic). Only for a floor
    /// and seat with an entry. Returns whether the log changed.</summary>
    public static bool Moved(int floor, int seat, int gold)
    {
        int at = Find(floor, seat);
        if (at < 0) return false;
        JsonObject shop = Entries[at];
        if (shop["moves"] is not JsonArray moves) shop["moves"] = moves = [];
        if (moves.Count >= MaxMoves) return Gap(floor, seat);
        moves.Add((JsonNode)new JsonArray(shop["buys"]!.AsArray().Count, gold));
        return true;
    }

    /// <summary>The player's gold once the room is entered (Maw Bank pays after the shop is made), for an entry of this floor
    /// with nothing bought yet. Returns whether the log changed.</summary>
    public static bool Gold(int floor, int seat, int gold)
    {
        int at = Find(floor, seat);
        if (at < 0 || floor == _restored) return false;
        JsonObject shop = Entries[at];
        if (shop["buys"]!.AsArray().Count > 0 || Number(shop, "gold") == gold) return false;
        shop["gold"] = gold;
        return true;
    }

    /// <summary>Marks this floor and seat's entry as not to be trusted. Returns whether the log changed.</summary>
    public static bool Gap(int floor, int seat)
    {
        int at = Find(floor, seat);
        if (at < 0 || Entries[at]["gap"] != null) return false;
        Entries[at]["gap"] = true;
        return true;
    }

    /// <summary>The shelf as an entry last had it: how it opened, with each purchase's changes applied.</summary>
    private static Dictionary<int, ShopItem> Held(JsonObject shop)
    {
        Dictionary<int, ShopItem> shelf = [];
        void Apply(JsonNode? rows)
        {
            foreach (JsonArray row in rows!.AsArray().OfType<JsonArray>())
            {
                ShopItem item = new(row[0]!.GetValue<int>(), row[1]!.GetValue<string>(), row[2]!.GetValue<int>(), row.Count > 3);
                shelf[item.Slot] = item;
            }
        }
        Apply(shop["shelf"]);
        foreach (JsonNode? buy in shop["buys"]!.AsArray())
        {
            Apply(buy!["set"]);
            foreach (JsonNode? gone in buy["gone"]!.AsArray()) shelf.Remove(gone!.GetValue<int>());
        }
        return shelf;
    }

    /// <summary>One [slot, id, price] row per item, with a fourth 1 when it is on sale.</summary>
    private static JsonArray Rows(IEnumerable<ShopItem> items) => new(items.Select(i =>
    {
        JsonArray row = new(i.Slot, i.Id, i.Price);
        if (i.Sale) row.Add((JsonNode)1);
        return (JsonNode?)row;
    }).ToArray());

    private static int Find(int floor, int seat) => Entries.FindIndex(e => Number(e, "floor") == floor && Number(e, "seat") == seat);

    private static void Put(JsonObject entry)
    {
        int at = Find(Number(entry, "floor"), Number(entry, "seat"));
        if (at >= 0) Entries[at] = entry;
        else if (Entries.Count < MaxEntries) Entries.Add(entry);
    }

    private static int Number(JsonObject e, string key) => e[key] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
}
