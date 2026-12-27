using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What <see cref="JobGate.Effective"/>'s table reads off one deck card. <paramref name="Id"/> is the game's own id
/// object, compared by value; the enums are kept as numbers.</summary>
public readonly record struct GateCard(object Id, int Rarity, int Type, bool Exhaust, bool CardsVar, bool Colorless, bool Upgraded,
    int RollType = 0, int RollRider = 0);

/// <summary>
/// The last gated synergy table (<see cref="JobGate.Effective"/>), kept until something it was made from changes, so a hover does not make it
/// again. The caller calls <see cref="Begin"/>, fills <see cref="Cards"/> (deck order, duplicates kept: gating reads the first copy of an id)
/// and <see cref="Relics"/>, then <see cref="Get"/>. The table it returns is shared and only ever read. No Godot or game code.
/// </summary>
public sealed class GateCache
{
    public List<GateCard> Cards { get; } = [];
    public List<object> Relics { get; } = [];

    /// <summary>How many times the table was made.</summary>
    public int Rebuilds { get; private set; }

    private JsonObject? _value, _table;
    private object? _lists, _advice, _player, _character;
    private GateCard[] _cards = [];
    private object[] _relics = [];

    public void Begin()
    {
        Cards.Clear();
        Relics.Clear();
    }

    /// <param name="table">The synergy table as the file gave it; it, <paramref name="lists"/>, <paramref name="advice"/> and
    /// <paramref name="player"/> are compared by reference.</param>
    /// <param name="make">Makes the gated table from <paramref name="table"/>; run only on a change. Nothing is kept when it throws.</param>
    public JsonObject Get(JsonObject table, object? lists, object advice, object player, object character, Func<JsonObject, JsonObject> make)
    {
        if (_value != null && ReferenceEquals(table, _table) && ReferenceEquals(lists, _lists) && ReferenceEquals(advice, _advice) &&
            ReferenceEquals(player, _player) && character.Equals(_character) &&
            CollectionsMarshal.AsSpan(Cards).SequenceEqual(_cards) && Relics.SequenceEqual(_relics))
            return _value;
        JsonObject value = make(table);
        (_value, _table, _lists, _advice, _player, _character) = (value, table, lists, advice, player, character);
        _cards = Cards.ToArray();
        _relics = Relics.ToArray();
        Rebuilds++;
        return value;
    }

    /// <summary>Lets go of the table and everything compared with it.</summary>
    public void Clear()
    {
        Begin();
        (_value, _table, _lists, _advice, _player, _character) = (null, null, null, null, null, null);
        _cards = [];
        _relics = [];
    }
}
