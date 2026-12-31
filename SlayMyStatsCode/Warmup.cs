using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Judges one made-up card reward and shop on a background thread after launch, so the player's first screen does not pay for compiling
/// the advice code. The deck and synergy table are its own, so it shares nothing with a real screen beyond what <see cref="Advice"/>,
/// <see cref="JobGate"/> and <see cref="Synergy"/> keep safely for any caller, and the pick model, which is only read. It must stay
/// that way: no game objects, no help log, no file or log writes (the Probe "warmup" test walks the calls from <see cref="Once"/>).
/// No Godot or game code.
/// </summary>
public static class Warmup
{
    private static int _started;
    /// <summary>The started thread; the performance check waits for it before it starts counting.</summary>
    internal static Thread? Launched;
    /// <summary>The player's suggestions are off, so there is deliberately no thread to wait for.</summary>
    internal static bool Skipped;

    /// <summary>Starts the warm-up, once per process; null when it did not start.</summary>
    /// <param name="suggestions">The player's suggestion switch as already read; null when not known, which warms.</param>
    /// <param name="logError">Told once if the warm-up fails; nothing else comes of a failure.</param>
    /// <param name="body">For the Probe, to plant a failure; the mod never sets it.</param>
    internal static Thread? Start(bool? suggestions, PickModel? model, Action<string> logError, Action? body = null)
    {
        try
        {
            if (suggestions == false)
            {
                Skipped = true;
                return null;
            }
            if (Interlocked.Exchange(ref _started, 1) != 0) return null;
            Thread thread = new(() =>
            {
                try
                {
                    if (body != null) body();
                    else Once(model);
                }
                catch (Exception e)
                {
                    Tell(logError, $"Suggestion warm-up failed; the first screen just takes longer: {e}");
                }
            }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "SlayMyStats warm-up" };
            thread.Start();
            Launched = thread;
            return thread;
        }
        catch (Exception e)
        {
            Tell(logError, $"Suggestion warm-up did not start: {e}");
            return null;
        }
    }

    /// <summary>A logger that throws is ignored: an exception leaving the background thread would end the game.</summary>
    private static void Tell(Action<string> logError, string message)
    {
        try { logError(message); }
        catch { }
    }

    /// <summary>The made-up screens. Returns what was said, so the Probe can see the rules really ran.</summary>
    internal static string Once(PickModel? model)
    {
        // Card ids the advice file knows, with tags that pair up and two the deck does not earn, so the table is copied as on a real screen.
        (string Id, string Type, string Rarity, int Cost, string Makes, string Needs)[] made =
        [
            ("CARD.STRIKE_IRONCLAD", "Attack", "Basic", 1, "", ""),
            ("CARD.DEFEND_IRONCLAD", "Skill", "Basic", 1, "block", ""),
            ("CARD.BASH", "Attack", "Basic", 2, "power:Vulnerable", ""),
            ("CARD.BULK_UP", "Skill", "Uncommon", 1, "dark slots", ""),
            ("CARD.ARSENAL", "Power", "Rare", 1, "power:Strength", ""),
            ("CARD.BURNING_PACT", "Skill", "Uncommon", 1, "exhaust", ""),
            ("CARD.INFLAME", "Power", "Uncommon", 1, "power:Strength", ""),
            ("CARD.BARRICADE", "Power", "Rare", 3, "", "block"),
            ("CARD.CRUELTY", "Power", "Rare", 1, "", "power:Vulnerable"),
            ("CARD.POMMEL_STRIKE", "Attack", "Common", 1, "", "power:Strength"),
        ];
        static JsonArray Words(string word) => word.Length == 0 ? [] : [word];
        JsonObject cards = [];
        foreach (var c in made) cards[c.Id] = new JsonArray(Words(c.Makes), Words(c.Needs));
        JsonObject table = new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = new JsonObject() } };
        List<CardFacts> all = made.Select(c =>
        {
            string name = c.Id["CARD.".Length..];
            Dictionary<string, int> vars = c.Id == "CARD.POMMEL_STRIKE" ? new() { ["Cards"] = 1 } : [];
            return new CardFacts(new SynergyItem(c.Id, name), name, c.Type, c.Rarity, false, c.Cost, -1, c.Makes == "block", false, false,
                new HashSet<string>(), vars);
        }).ToList();
        List<CardFacts> deck = [.. all, .. all.Take(3)];
        List<CardFacts> reward = [all[6], all[7], all[9]], shop = [all[3], all[4], all[5], all[6], all[7], all[8], all[9]];
        List<SynergyItem> relics = [new("RELIC.BURNING_BLOOD", "BURNING_BLOOD", Relic: true)];
        RunFacts run = new("IRONCLAD", 3, 2, 24, 10, deck, relics, table, Advice.Solves, null, null);
        List<string> ids = deck.Select(c => c.Id).ToList();
        List<(string, int)> levels = deck.Select(c => (c.Id, 0)).ToList();

        List<CardReasons> rules = CardJudge.Judge(run, reward);
        IReadOnlyDictionary<int, string> why = CardJudge.BarredWhy(reward, ids, deck, rules, run);
        Marked marked = PickMarks.Compose(model, true, run.Character, run.Ascension, run.Act, run.Floor, levels,
            reward.Select(c => (c.Id, 0)).ToList(), rules, true, why.Keys.ToHashSet(), CardJudge.SizeSkip(run), 0, why);
        string said = marked.Suggestion is { } s
            ? SuggestionWords.Lines(s, SuggestionWords.NoBars, marked.Cards, [], why.Keys.ToHashSet())
            : PickReasons.Words(marked.Cards);

        List<CardReasons> onSale = CardJudge.Judge(run, shop);
        ShopBudgetResult budget = ShopBudget.Apply(run, shop, onSale, shop.Select((_, i) => new ShopRow(40 + i * 15, false)).ToList(), 999, 75);
        IReadOnlyDictionary<int, string> shopWhy = CardJudge.BarredWhy(shop, ids, deck, budget.Cards, run);
        GridCall values = PickMarks.ShopValues(model, run.Character, run.Ascension, run.Act, run.Floor, levels,
            shop.Select(c => (c.Id, 0)).ToList(), budget.Cards, shopWhy.Keys.ToHashSet(), null);
        ShopLine? removal = ShopRules.Advise(new(deck.Select(c => new ShopCard(c.Id, c.Name, false, false, true,
            c.Id == "CARD.STRIKE_IRONCLAD", c.Id == "CARD.DEFEND_IRONCLAD", c.Rarity == "Basic", false)).ToList(),
            relics.Select(r => r.Id).ToList(), 75, 999, 0, CardJudge.Solved(run).Block));
        return said + "\n" + SuggestionWords.ShopLines(values, SuggestionWords.NoBars, budget.Cards) + "\n" + removal;
    }
}
