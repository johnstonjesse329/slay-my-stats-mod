// Adapted from spirenet py/spire/removal.py (RemovalRule). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System.Text.Json;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// The removal rule: the target of an out-of-combat card removal is fixed rule knowledge. Among the prompt's own SELECT_CARD rows the rule
/// takes a curse (lowest card id first), else a starter Strike of the acting character (not upgraded first), else a starter Defend, else the
/// lowest rating of removal-ratings.json (ties: not upgraded first, then the lowest card id, then the lower action row); with no pick left
/// to make (SEL_COUNT at SEL_MAX, or no SELECT_CARD row) it is the CONFIRM_SELECTION row. Built from the pinned removal-ratings.json
/// (manifest shared role "removal_ratings").
/// </summary>
internal sealed class BotRemovalRule
{
    private const int ClsCurse = 0, ClsStrike = 1, ClsDefend = 2, ClsOther = 3;
    private const int VerbSelectCard = 7, VerbConfirm = 8;
    private const int ActVerb = 0, ActSrcRow = 3;
    private const int SeatSeat = 0, SeatCharacter = 1;
    private const int CardId = 4, CardUpgrade = 5;
    private const int GActingSeat = 5, GSelMax = 28, GSelCount = 29;

    private readonly int[] _rating;                         // by card id, -1 = unrated
    private readonly Dictionary<int, int[]> _classes = [];  // character vocab id -> class rank by card id
    private readonly string[] _names;

    private BotRemovalRule(int[] rating, Dictionary<int, int[]> classes, string[] names)
    {
        _rating = rating; _classes = classes; _names = names;
    }

    public static BotRemovalRule Load(string path, VocabSet vocab)
    {
        using JsonDocument doc = JsonDocument.Parse(ModFiles.ReadAllText(path));
        JsonElement t = doc.RootElement;
        if (t.GetProperty("version").GetInt32() != 1) throw new InvalidDataException("removal ratings: unknown table version");
        VocabSet.Category cards = vocab["card"], chars = vocab["character"];
        int Cid(string name) => cards.Index.TryGetValue(name, out int i) ? i : throw new InvalidDataException($"removal ratings: card {name} is not in the vocabulary");
        int n = cards.Count;
        var rating = new int[n];
        System.Array.Fill(rating, -1);
        foreach (JsonProperty p in t.GetProperty("ratings").EnumerateObject()) rating[Cid(p.Name)] = p.Value.GetInt32();
        var baseCls = new int[n];
        System.Array.Fill(baseCls, ClsOther);
        foreach (JsonElement c in t.GetProperty("curses").EnumerateArray()) baseCls[Cid(c.GetString()!)] = ClsCurse;
        var classes = new Dictionary<int, int[]>();
        JsonElement defend = t.GetProperty("defend");
        foreach (JsonProperty ch in t.GetProperty("strike").EnumerateObject())
        {
            int[] cls = (int[])baseCls.Clone();
            foreach (JsonElement c in ch.Value.EnumerateArray()) cls[Cid(c.GetString()!)] = ClsStrike;
            foreach (JsonElement c in defend.GetProperty(ch.Name).EnumerateArray()) cls[Cid(c.GetString()!)] = ClsDefend;
            if (!chars.Index.TryGetValue(ch.Name, out int chId)) throw new InvalidDataException($"removal ratings: character {ch.Name} is not in the vocabulary");
            classes[chId] = cls;
        }

        return new BotRemovalRule(rating, classes, cards.Entries.ToArray());
    }

    /// <summary>The rule's one legal row of the removal prompt in the frame.</summary>
    public int Choose(int[] W, long[] P, long[] n, long[] o, long g)
    {
        long tAct = P[NP.T_ACTIONS], ncAct = P[NP.NCOLS + tAct], nAct = n[tAct];
        int selCount = W[g + GSelCount], selMax = W[g + GSelMax];
        var sel = new List<int>();
        int confirm = -1, confirms = 0;
        for (int r = 0; r < nAct; r++)
        {
            int verb = W[o[tAct] + r * ncAct + ActVerb];
            if (verb == VerbSelectCard) sel.Add(r);
            else if (verb == VerbConfirm) { confirm = r; confirms++; }
        }

        if (selCount < selMax && sel.Count > 0)
        {
            long tSeat = P[NP.T_SEATS], ncSeat = P[NP.NCOLS + tSeat];
            int seatIdx = W[g + GActingSeat], character = -1, found = 0;
            for (long r = 0; r < n[tSeat]; r++)
                if (W[o[tSeat] + r * ncSeat + SeatSeat] == seatIdx) { character = W[o[tSeat] + r * ncSeat + SeatCharacter]; found++; }
            if (found != 1) throw new InvalidDataException("removal rule: the acting seat has no single SEATS row");
            if (!_classes.TryGetValue(character, out int[]? classes)) throw new InvalidDataException($"removal rule: no starter cards for character {character}");
            long tCard = P[NP.T_CARDS], ncCard = P[NP.NCOLS + tCard];
            int best = -1;
            (int Cls, int Rate, int Upg, int Id, int Row) bestKey = default;
            foreach (int row in sel)
            {
                long b = o[tCard] + W[o[tAct] + row * ncAct + ActSrcRow] * ncCard;
                int id = W[b + CardId], upg = W[b + CardUpgrade];
                int rate = id >= 0 && id < _rating.Length ? _rating[id] : -1;
                if (rate < 0) throw new InvalidDataException($"removal rule: offered card {(id >= 0 && id < _names.Length ? _names[id] : id.ToString())} has no rating");
                int cls = classes[id];
                var key = (cls, cls == ClsOther ? rate : 0, cls == ClsCurse ? 0 : upg, id, row);
                if (best < 0 || key.CompareTo(bestKey) < 0) { best = row; bestKey = key; }
            }

            return best;
        }

        if (confirms != 1) throw new InvalidDataException($"removal rule: no row for the rule (SEL_COUNT {selCount}, SEL_MAX {selMax})");
        return confirm;
    }
}
