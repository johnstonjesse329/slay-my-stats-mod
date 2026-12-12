using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// A test set for the card suggestions: the reward screens of the player's own runs that the ruler rates OP. For
/// each one the deck and relics are rebuilt as they stood on that floor, today's rules judge the offered cards, and
/// the answer is set against the card the player took. Disagreements are places to look, not proof either way; the
/// player's picks never feed the suggestions themselves. The rules are the game's own: <see cref="CardJudge"/> is
/// the code CardAdvicePatch runs, fed here from the run history and card data (<see cref="CardCatalog"/>), with the
/// act's damage against winners and the recent fights read by <see cref="Ruler"/> as the top-bar panel reads them.
/// </summary>
public static class Replay
{
    internal sealed record Screen(string Run, string Character, int Ascension, int Act, int Floor,
        IReadOnlyList<string> Offered, IReadOnlyList<PickState> States, IReadOnlyList<bool> Picked, bool SkipGood, IReadOnlyList<string> Why,
        JsonObject State, Marked? Composed = null, int Stage = 0, string Kind = "fight_reward", string PointType = "")
    {
        public bool Took => Picked.Any(p => p);
        public bool AnyGreen => States.Any(Green);
        /// <summary>Agreed: took a green card, or took nothing with no green card on offer.</summary>
        public bool Agree => Took ? Picked.Zip(States).Any(x => x.First && Green(x.Second)) : !AnyGreen;
    }

    private static bool Green(PickState s) => s is PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data;

    /// <summary>What kind of screen a map point's card choices were: a combat reward (any fight room, an event's fight too), a shop's stock,
    /// or "event" (an event or ancient's card reward or grid, told apart by the picks in the loop).</summary>
    internal static string KindOf(JsonObject point)
    {
        List<string> rooms = (point["rooms"] as JsonArray)?.Select(r => (string?)r?["room_type"] ?? "").ToList() ?? [];
        string type = (string?)point["map_point_type"] ?? "";
        if (rooms.Count == 0) rooms.Add(type);
        if (rooms.Any(r => r is "monster" or "elite" or "boss")) return "fight_reward";
        if (rooms.Contains("shop")) return "shop";
        return "event";
    }

    public static int Run(string solvesFile, string synergyFile, string cardDataFile, string packFile, string outFile,
        IReadOnlyList<string> folders, bool any = false, string? picksFile = null, bool lateBarOff = false)
    {
        PickModel? model = null;
        if (picksFile != null && (model = PickStore.Read(File.ReadAllBytes(picksFile))) == null)
        {
            Console.WriteLine("FAIL the pick model did not load");
            return 1;
        }
        SolveLists? lists = Advice.LoadLists(solvesFile);
        // The rising bar can be switched off for a comparison run: the advice file in use (the solves file given, when it is an advice file) with "LateBar" false.
        if (lateBarOff)
        {
            JsonObject copy = JsonNode.Parse(Rules.Current.Root.ToJsonString())!.AsObject();
            copy["LateBar"] = false;
            Rules.Use(AdviceFile.Parse(System.Text.Encoding.UTF8.GetBytes(copy.ToJsonString())));
        }
        Console.WriteLine($"Rising bar (LateBar): {(LateBar.Enabled ? "on" : "off")}");
        JsonObject table = JsonNode.Parse(File.ReadAllText(synergyFile))!.AsObject();
        JsonObject cardData = JsonNode.Parse(File.ReadAllText(cardDataFile))!.AsObject();
        using GZipStream zip = new(File.OpenRead(packFile), CompressionMode.Decompress);
        RulerData? demand = JsonSerializer.Deserialize<PackData>(zip)?.Ruler;
        if (lists == null || demand == null)
        {
            Console.WriteLine("FAIL the solves file or the pack's ruler did not load");
            return 1;
        }

        CardCatalog catalog = new(cardData);
        if (catalog.FromSource == 0)
            Console.WriteLine("note: no decompiled card classes found (set SMST_CARD_SOURCE); GainsBlock and targets are approximated");
        Cover.Reset();
        int files = 0, solo = 0, wins = 0, op = 0, broken = 0, notSolo = 0, notWon = 0, notOp = 0;
        Dictionary<DropReason, List<string>> drops = [];
        List<string> inexactRuns = [], reorderedRuns = [];
        List<Screen> screens = [];
        Dictionary<string, string> ratings = [];
        foreach (string file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*.run")).Order())
        {
            files++;
            string text = File.ReadAllText(file);
            RunRecord? record = JsonSerializer.Deserialize<RunRecord>(text);
            if (record?.Players is not { Count: 1 } || record.GameMode is not (null or "standard")) { notSolo++; continue; }
            solo++;
            if (!any && !record.Win) { notWon++; continue; }
            if (record.Win) wins++;
            RunReading? reading = Ruler.ReadRun(Ruler.ActReadings(Ruler.RunFights(record), demand, f => f.Taken,
                min: Ruler.ActMin), demand.Cuts);
            if (!any && reading is not { Op: true }) { notOp++; continue; }
            ratings[Path.GetFileNameWithoutExtension(file)] = reading == null ? "" : reading.Op ? "OP"
                : reading.Verdict == Ruler.Ahead ? "Hype" : reading.Verdict == Ruler.Behind ? "Rough" : "Mid";
            op++;
            List<Screen>? found = Screens(Path.GetFileNameWithoutExtension(file), JsonNode.Parse(text)!.AsObject(),
                record, lists, table, catalog, demand, model, out DropReason? dropped, out bool inexact, out bool reordered);
            string runName = Path.GetFileNameWithoutExtension(file);
            if (found == null)
            {
                broken++;
                Cover.Dropped(JsonNode.Parse(text)!.AsObject(), dropped);
                if (!drops.TryGetValue(dropped ?? DropReason.StarterDeckCheckFailed, out List<string>? names)) drops[dropped ?? DropReason.StarterDeckCheckFailed] = names = [];
                names.Add(runName);
            }
            else
            {
                screens.AddRange(found);
                if (inexact) inexactRuns.Add(runName);
                if (reordered) reorderedRuns.Add(runName);
            }
        }

        Console.WriteLine($"{files} run files, {solo} solo standard, {wins} won, " +
                          (any ? $"{op} replayed (any result)" : $"{op} rated OP") +
                          (broken > 0 ? $" ({broken} left out: the deck could not be rebuilt)" : ""));
        ReportUnwind(files, notSolo, notWon, notOp, op, broken, drops, inexactRuns, reorderedRuns);
        Cover.Report();
        Report(screens.Where(s => s.Kind == "fight_reward").ToList());
        if (model != null) ReportComposed(screens.Where(s => s.Kind == "fight_reward").ToList());
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        string extra = model == null ? "" : "\tcomposed offer (* taken)\tcomposed green\tcomposed skip\toverridden\tsuggested\tbars\tconfidence\tstage\trule";
        File.WriteAllLines(outFile, new[] { "run\trating\tcharacter\tascension\tact\tfloor\tagree\tskip suggested\toffer (* taken)\twhy" + extra + "\tadvice_rev\tadvice_build\tprobe_commit\tscreen\tpoint_type" }
            .Concat(screens.Select(s => string.Join('\t', s.Run, ratings[s.Run], s.Character, s.Ascension, s.Act, s.Floor,
                s.Agree ? "yes" : "NO", s.SkipGood ? "yes" : "",
                string.Join(", ", s.Offered.Select((c, i) => $"{(s.Picked[i] ? "*" : "")}{c}={s.States[i]}")), string.Join(" ## ", s.Why)) +
                (s.Composed is not { } c ? "" : "\t" + string.Join('\t',
                    string.Join(", ", s.Offered.Select((n, i) => $"{(s.Picked[i] ? "*" : "")}{n}={c.Cards[i].State}")),
                    c.Cards.Any(x => x.Green) ? "yes" : "", c.Skip ? "yes" : "", c.Overridden,
                    c.Suggestion is not { } g ? "" : g.Card < 0 ? "SKIP" : s.Offered[g.Card],
                    c.Suggestion?.Bars.ToString() ?? "",
                    c.Suggestion?.Confidence.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    s.Stage, c.Suggestion?.Rule ?? "")) +
                $"\t{AdviceIdentity.Rev}\t{AdviceIdentity.Build}\t{BuildCommit.Value}\t{s.Kind}\t{s.PointType}")));
        File.WriteAllLines(outFile + ".state.jsonl", screens.Select(s =>
        {
            s.State["rating"] = ratings[s.Run];
            return s.State.ToJsonString();
        }));
        Console.WriteLine($"Every screen: {outFile}");
        return 0;
    }

    /// <summary>Runs the downloaded pick model (<see cref="PickModel"/>) over every screen in a replay's state file and
    /// writes its numbers, one screen per line (screen, skip, then one per offered card), for the parity check against
    /// the Python that trained it.</summary>
    public static int Picks(string modelFile, string stateFile, string outFile)
    {
        PickModel? model = PickModel.Parse(JsonNode.Parse(File.ReadAllText(modelFile)) as JsonObject);
        if (model == null)
        {
            Console.WriteLine("FAIL the pick model did not load");
            return 1;
        }
        int n = 0;
        using StreamWriter writer = new(outFile);
        foreach (string line in File.ReadLines(stateFile))
        {
            JsonObject s = JsonNode.Parse(line)!.AsObject();
            PickCall call = model.Call((string)s["character"]!, (int)s["ascension"]!, (int)s["act"]!, (int)s["floor"]!,
                s["deck"]!.AsArray().Select(c => ((string)c![0]!, (int)c[1]!)).ToList(),
                s["offered"]!.AsArray().Select(c => ((string)c![0]!, (int)c[1]!)).ToList());
            writer.WriteLine(string.Join('\t', new[] { n++.ToString(), call.Skip.ToString("F9", System.Globalization.CultureInfo.InvariantCulture) }
                .Concat(call.Take.Select(p => p.ToString("F9", System.Globalization.CultureInfo.InvariantCulture)))));
        }
        Console.WriteLine($"{n} screens: {outFile}");
        return 0;
    }

    /// <summary>The run's combat reward screens, judged; null (with the reason in <paramref name="dropped"/>) when undoing the
    /// run's logged changes from the final deck does not end at a starter deck, so the decks in between can't be trusted.
    /// <paramref name="inexact"/>: kept, but another copy of a card stood in where none had the logged level.</summary>
    internal static List<Screen>? Screens(string name, JsonObject run, RunRecord record, SolveLists lists,
        JsonObject table, CardCatalog catalog, RulerData demand, PickModel? model, out DropReason? dropped, out bool inexact, out bool reordered)
    {
        JsonObject player = run["players"]![0]!.AsObject();
        string character = ((string)player["character"]!).Split('.')[^1];
        int ascension = (int)(run["ascension"] ?? 0);
        List<(string Id, int Floor)> relics = player["relics"]!.AsArray()
            .Select(r => ((string)r!["id"]!, (int)(r["floor_added_to_deck"] ?? 0))).ToList();

        List<(int Act, int Floor, JsonObject Point)> points = [];
        int floor = 0, actNumber = 0;
        foreach (JsonNode? act in run["map_point_history"]!.AsArray())
        {
            actNumber++;
            foreach (JsonNode? point in act!.AsArray()) points.Add((actNumber, ++floor, point!.AsObject()));
        }

        // Backwards from the final deck: the deck as it stood on arriving at each floor (see DeckUnwind).
        Unwound unwound = DeckUnwind.Run(run, id => catalog.Facts(Item(new Held(id, 0))).Rarity == "Basic");
        dropped = unwound.Dropped;
        inexact = unwound.Inexact;
        reordered = unwound.Reordered;
        if (unwound.Before == null) return null;

        List<Screen> screens = [];
        int removalsUsed = 0;
        Dictionary<int, int> removalsBefore = [];
        foreach ((int _, int f, JsonObject p) in points)
        {
            removalsBefore[f] = removalsUsed;
            if (KindOf(p) == "shop") removalsUsed += (p["player_stats"]?[0]?["cards_removed"] as JsonArray)?.Count ?? 0;
        }
        foreach ((int act, int at, JsonObject point) in Enumerable.Reverse(points))
        {
            if (point["player_stats"]?[0] is not JsonObject stats) continue;
            List<Held> deck = unwound.Before[at - 1];
            if (stats["card_choices"] is not JsonArray choices || choices.Count == 0) continue;
            int pickedCount = choices.Count(c => (bool)c!["was_picked"]!);
            string pointType = (string?)point["map_point_type"] ?? "";
            string kind = KindOf(point);
            if (kind == "event") kind = pickedCount >= 2 ? "grid" : "event_reward";
            List<(string Id, int Floor)> heldRelics = relics.Where(r => r.Floor < at).ToList();
            List<SynergyItem> have = deck.Select(c => Item(c)).Concat(heldRelics
                .Select(r => new SynergyItem(r.Id, r.Id[(r.Id.IndexOf('.') + 1)..], Relic: true))).ToList();
            List<Held> offered = choices.Select(c => Card(c!["card"]!)).ToList();
            List<bool> took = choices.Select(c => (bool)c!["was_picked"]!).ToList();
            // A shop writes its stock when it closes (the game's MerchantSynchronizer): the cards left, with a bought slot cleared, but the
            // game sometimes still flags a bought card was_picked. The site's rule (run.py shop_buys): a flagged entry claims one matching
            // buy; the buys left over are offers of their own, added taken; an unflagged entry with a bought card's id is a separate,
            // unbought copy. A card gained that the shop never stocks (curse, status, event, token, quest) is counted, not placed.
            if (kind == "shop")
            {
                Dictionary<string, int> buys = [];
                List<Held> buyCards = [];
                int colorless = 0, flagged = 0, extra = 0;
                foreach (JsonNode? g in stats["cards_gained"] as JsonArray ?? [])
                {
                    Held card = Card(g!);
                    if (catalog.NotShop(card.Id)) { Cover.ShopNotPlaced(card.Id, catalog.Pool(card.Id)); continue; }
                    buys[card.Id] = buys.GetValueOrDefault(card.Id) + 1;
                    buyCards.Add(card);
                    if (catalog.Pool(card.Id) == "colorless") colorless++;
                }
                for (int i = 0; i < offered.Count; i++)
                    if (took[i] && buys.GetValueOrDefault(offered[i].Id) > 0) { buys[offered[i].Id]--; flagged++; }
                foreach (Held card in buyCards)
                    if (buys.GetValueOrDefault(card.Id) > 0)
                    {
                        buys[card.Id]--;
                        // The bought copy and an unflagged copy of it still on the shelf: the stock held two.
                        if (Enumerable.Range(0, offered.Count).Any(i => !took[i] && offered[i].Id == card.Id)) Cover.ShopSecondCopy();
                        offered.Add(card);
                        took.Add(true);
                        extra++;
                    }
                Cover.ShopVisit(extra, flagged, colorless, (stats["bought_colorless"] as JsonArray)?.Count ?? 0);
            }
            bool fightReward = kind == "fight_reward";
            if (fightReward && pickedCount >= 2) Cover.Note("fight_reward", "several reward screens merged in one list (2+ picks), judged as one screen");

            // The run as the game's record has it on this reward screen: every floor up to this one.
            RunRecord sofar = new()
            {
                InProgress = true,
                GameMode = record.GameMode,
                Ascension = record.Ascension,
                Players = [new RunPlayer { Relics = heldRelics.Select(r => new RunRelic { Id = r.Id, Floor = r.Floor }).ToList() }],
                Acts = record.Acts!.Select((a, i) => a.Take(Math.Max(0, Math.Min(a.Count, at - record.Acts!.Take(i).Sum(x => x.Count)))).ToList())
                    .Where(a => a.Count > 0).ToList(),
            };
            // The fight inputs the rules get (RunFacts.Recent, ActDamage, EncounterFought), read as the game's LiveRun reads them.
            FightReading read = ReadFights(sofar, demand, act);
            List<Fight> fightsSoFar = read.Fights;
            (double, double)? actDamage = read.ActDamage;
            RecentFights? recent = read.Recent;
            Strength? strength = read.Strength;
            // Whether the Decimillipede elite is fought by this screen (its own reward counts: the fight is behind the player, as live).
            string until = PickReasons.AllEnemyUntilEncounter;
            bool encounterFought = points.Any(p => p.Floor <= at &&
                (p.Point["rooms"]?.AsArray().Any(r => (string?)r?["model_id"] == until) ?? false));
            string? recentWhy = recent != null ? null : Cover.WhyNoRecent(sofar, fightsSoFar, demand);
            string? actWhy = ActWhy(read);
            Cover.Inputs(kind, recent != null, recentWhy, actDamage != null, actWhy);
            RunFacts runFacts = Advice.Run(lists, table, catalog, character, have, act, ascension, at, recent, actDamage, encounterFought);
            List<CardFacts> offeredFacts = offered.Select(c => catalog.Facts(Item(c), 1)).ToList();
            List<CardReasons> raw = Advice.Judge(lists, table, catalog, character, have,
                offered.Select(c => (Item(c), 1)).ToList(), act, ascension, at, recent, actDamage, encounterFought);

            // The shop: the gold limit on the marks and the removal line, as the shop patch runs them (ShopBudget, ShopRules). Price
            // and gold are not in the run file, so they are estimated (see ShopCosts); the removal is always taken as on offer.
            JsonObject? shop = null;
            List<CardReasons> rules = raw;
            if (kind == "shop")
            {
                ShopEstimate est = Cover.Shop(runFacts, offeredFacts, raw, deck.Select(c => catalog.Facts(Item(c), 1)).ToList(),
                    heldRelics.Select(r => r.Id).ToList(), points.Select(p => (p.Floor, p.Point)).ToList(), at, removalsBefore[at]);
                rules = est.Budget.Cards.ToList();
                shop = est.Json;
            }
            // Deck-size skip and the barred cards' reasons, then the marks the game would show (PickMarks.Compose).
            // How far through the act's map rows the floor is, as the game reads it live (LateBar.Stage); only a combat reward has one.
            int actStart = points.Count(p => p.Act < act), actLength = points.Count(p => p.Act == act);
            int stage = fightReward ? LateBar.Stage(act, at - 1 - actStart, actLength) : 0;
            bool oneKind = kind != "shop";
            (IReadOnlyDictionary<int, string> barredWhy, IReadOnlySet<int> barred, List<CardReasons> judged, Marked? composed) =
                Marks(model, fightReward, character, ascension, act, at, deck, offered, rules, oneKind, runFacts, offeredFacts, catalog, stage);
            // What the rules alone show once a barred card's green is put away (the fallback PickMarks.Compose uses).
            IReadOnlyList<CardReasons> unbarred = oneKind ? PickReasons.OneKind(rules.Select((c, i) =>
                c.Green && barred.Contains(i) ? new CardReasons(c.Name, [], []) : c).ToList()) : rules;
            // A grid has no Skip and takes the model's per-card values (PickMarks.GridValues).
            GridCall? grid = null;
            if (kind == "grid" && model != null && composed != null)
            {
                HashSet<int> never = Enumerable.Range(0, offered.Count).Where(i => PickReasons.NeverSuggested.Contains(offered[i].Id)
                    || PickReasons.LateAllEnemy(composed.Cards[i])).ToHashSet();
                grid = PickMarks.GridValues(model, character, ascension, act, at, deck.Select(c => (c.Id, c.Level)).ToList(),
                    offered.Select(c => (c.Id, c.Level)).ToList(), composed.Cards, barred, never, Math.Max(1, pickedCount));
            }
            JsonObject inputs = InputsJson(read, recentWhy, actWhy, encounterFought, runFacts);
            Cover.Judged(kind);
            screens.Add(new Screen(name, character, ascension, act, at, judged.Select(j => j.Name).ToList(),
                judged.Select(j => j.State).ToList(), took,
                PickReasons.SkipIsGood(act, judged),
                judged.Select(j => string.Join(';', j.With) + "|" + string.Join(';', j.Solves) + "|" + j.Detail).ToList(),
                // The screen as the game would know it: what the pick model reads (PickModel) and trains on.
                new JsonObject
                {
                    ["run"] = name, ["character"] = character, ["ascension"] = ascension, ["act"] = act, ["floor"] = at,
                    ["screen"] = kind, ["pointType"] = pointType, ["inputs"] = inputs, ["shop"] = shop,
                    ["grid"] = grid == null ? null : new JsonObject
                    {
                        ["need"] = grid.Need, ["take"] = new JsonArray(grid.Take.Select(t => (JsonNode)t).ToArray()),
                        ["bars"] = new JsonArray(grid.Bars.Select(b => (JsonNode)b).ToArray()),
                    },
                    ["deck"] = new JsonArray(deck.Select(c => (JsonNode)new JsonArray(c.Id, c.Level)).ToArray()),
                    ["offered"] = new JsonArray(offered.Select((c, i) =>
                        (JsonNode)new JsonArray(c.Id, c.Level, took[i])).ToArray()),
                    ["states"] = new JsonArray(judged.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["needs"] = new JsonArray(judged.Select(j => (JsonNode)string.Join(';', j.Solves)).ToArray()),
                    ["raw"] = new JsonArray(raw.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["barred"] = new JsonArray(barred.Order().Select(i => (JsonNode)i).ToArray()),
                    ["rulesStates"] = new JsonArray(unbarred.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["rulesGreen"] = new JsonArray(unbarred.Select(j => (JsonNode)j.Green).ToArray()),
                    ["rulesSkip"] = PickReasons.SkipIsGood(act, unbarred),
                }, composed, stage, kind, pointType));
        }

        screens.Reverse();
        return screens;
    }

    /// <summary>The fight inputs the rules read, from a run record as it stood on the screen: the fights so far, the act's damage against
    /// winners, and the recent fights. The one place both the replay and the probe's serve mode build them.</summary>
    internal sealed record FightReading(List<Fight> Fights, Strength? Strength, (double, double)? ActDamage, RecentFights? Recent);

    internal static FightReading ReadFights(RunRecord sofar, RulerData demand, int act)
    {
        List<Fight> fightsSoFar = Ruler.RunFights(sofar);
        Strength? strength = Strength.Of(sofar, demand, act - 1, 0);
        (double, double)? actDamage = strength is { } st && st.Current.Act == act - 1 ? (st.Current.Taken, st.Current.WinTaken) : null;
        RecentFights? recent = Ruler.Recent(fightsSoFar, demand, f => f.Taken, SolveLists.HurtFights);
        return new FightReading(fightsSoFar, strength, actDamage, recent);
    }

    /// <summary>Why the act's damage reading is absent, or null when it is there.</summary>
    internal static string? ActWhy(FightReading read) => read.ActDamage != null ? null : read.Strength == null
        ? "no readable fight yet (run strength is null)" : "no fight read in this act yet (the reading is of an earlier act)";

    /// <summary>The "inputs" object of a screen: which fight inputs the rules got, present or absent and why (written to the state file
    /// by the replay and answered by the probe's serve mode).</summary>
    internal static JsonObject InputsJson(FightReading read, string? recentWhy, string? actWhy, bool encounterFought, RunFacts runFacts) => new()
    {
        ["recentPresent"] = read.Recent != null, ["recentWhy"] = recentWhy,
        ["recent"] = read.Recent == null ? null : new JsonObject { ["took"] = read.Recent.Took, ["winners"] = read.Recent.Winners, ["turns"] = read.Recent.Turns, ["winTurns"] = read.Recent.WinTurns },
        ["actDamagePresent"] = read.ActDamage != null, ["actDamageWhy"] = actWhy,
        ["actDamage"] = read.ActDamage == null ? null : new JsonObject { ["taken"] = read.ActDamage.Value.Item1, ["winTaken"] = read.ActDamage.Value.Item2 },
        ["encounterFought"] = encounterFought, ["fightsSoFar"] = read.Fights.Count, ["hurtFights"] = SolveLists.HurtFights,
        ["sizeSkip"] = CardJudge.SizeSkip(runFacts), ["playEnergy"] = runFacts.PlayEnergy,
    };

    /// <summary>The barred cards and the marks the game's card screen would show: the rules' answer put together with the pick model's
    /// by <see cref="PickMarks.Compose"/>, exactly as CardAdvicePatch does it. <c>Composed</c> is null without a model.</summary>
    internal static (IReadOnlyDictionary<int, string> BarredWhy, IReadOnlySet<int> Barred, List<CardReasons> Judged, Marked? Composed) Marks(
        PickModel? model, bool fightReward, string character, int ascension, int act, int at, IReadOnlyList<Held> deck,
        IReadOnlyList<Held> offered, List<CardReasons> rules, bool oneKind, RunFacts runFacts, IReadOnlyList<CardFacts> offeredFacts,
        CardCatalog catalog, int stage)
    {
        IReadOnlyDictionary<int, string> barredWhy = CardJudge.BarredWhy(offeredFacts, deck.Select(c => c.Id),
            deck.Select(c => catalog.Facts(Item(c), 1)).ToList(), rules, runFacts);
        IReadOnlySet<int> barred = barredWhy.Keys.ToHashSet();
        List<CardReasons> judged = oneKind ? PickReasons.OneKind(rules).ToList() : rules;
        Marked? composed = model == null ? null : PickMarks.Compose(model, fightReward, character, ascension, act, at,
            deck.Select(c => (c.Id, c.Level)).ToList(), offered.Select(c => (c.Id, c.Level)).ToList(), rules, oneKind, barred,
            CardJudge.SizeSkip(runFacts), stage, barredWhy);
        return (barredWhy, barred, judged, composed);
    }

    /// <summary>The loud guard for the deck rebuild: every run file ends in exactly one named, counted line, so a new kind of failure shows up here.</summary>
    private static void ReportUnwind(int files, int notSolo, int notWon, int notOp, int tried, int broken,
        Dictionary<DropReason, List<string>> drops, List<string> inexactRuns, List<string> reorderedRuns)
    {
        Console.WriteLine($"Run files by outcome (add up to {files}):");
        Console.WriteLine($"  other filter, not a solo standard run: {notSolo}");
        Console.WriteLine($"  other filter, not won: {notWon}");
        Console.WriteLine($"  other filter, not rated OP: {notOp}");
        foreach (DropReason reason in Enum.GetValues<DropReason>())
        {
            List<string> names = drops.GetValueOrDefault(reason) ?? [];
            Console.WriteLine($"  dropped, {reason}: {names.Count}" + (names.Count == 0 ? "" : " (" + string.Join(", ", names) + ")"));
        }
        Console.WriteLine($"  replayed: {tried - broken} ({inexactRuns.Count} inexact, {reorderedRuns.Count} needed another same-floor undo order)");
        Console.WriteLine($"  check: {notSolo + notWon + notOp + broken + (tried - broken)} = {files}");
        if (inexactRuns.Count > 0) Console.WriteLine("  inexact runs (another copy of the card stood in for a missing level): " + string.Join(", ", inexactRuns));
        if (reorderedRuns.Count > 0) Console.WriteLine("  reordered runs: " + string.Join(", ", reorderedRuns));
    }

    private static void ReportComposed(List<Screen> screens)
    {
        List<Marked> all = screens.Select(s => s.Composed!).ToList();
        Console.WriteLine($"With the pick model: {all.Count} screens, {all.Count(m => m.Cards.Any(c => c.State == PickState.Data))} with a data green, " +
                          $"{all.Count(m => m.Cards.Any(c => c.Green))} with any rules green, {all.Count(m => m.Skip)} with a skip suggested, " +
                          $"{all.Sum(m => m.Overridden)} where a data green replaced a yellow or red rule mark");
        Console.WriteLine($"Suggestions: {all.Count(m => m.Suggestion != null)} screens; bars 3: {all.Count(m => m.Suggestion?.Bars == 3)}, " +
                          $"2: {all.Count(m => m.Suggestion?.Bars == 2)}, 1: {all.Count(m => m.Suggestion?.Bars == 1)}; " +
                          $"Skip suggested on {all.Count(m => m.Suggestion?.Card == -1)}");
    }

    internal static Held Card(JsonNode card) => new((string)card["id"]!, (int)(card["current_upgrade_level"] ?? 0));

    internal static SynergyItem Item(Held card)
    {
        string name = card.Id[(card.Id.IndexOf('.') + 1)..];
        return new(card.Id, card.Level > 0 ? name + "+" : name, Upgraded: card.Level > 0);
    }

    private static void Report(List<Screen> screens)
    {
        static string Share(int part, int whole) => whole == 0 ? "-" : $"{part} of {whole} ({100.0 * part / whole:0}%)";
        Console.WriteLine($"{screens.Count} combat reward screens, {screens.Select(s => s.Run).Distinct().Count()} runs");
        Console.WriteLine($"Rules and pick agree: {Share(screens.Count(s => s.Agree), screens.Count)}");
        foreach (IGrouping<int, Screen> act in screens.GroupBy(s => s.Act).OrderBy(g => g.Key))
            Console.WriteLine($"  act {act.Key}: {Share(act.Count(s => s.Agree), act.Count())}");

        List<Screen> took = screens.Where(s => s.Took).ToList(), skipped = screens.Where(s => !s.Took).ToList();
        Console.WriteLine($"Took a card: {took.Count}. A rules-green card: {Share(took.Count(s => s.Agree), took.Count)}");
        Console.WriteLine($"  took an unmarked card while another was rules green: {took.Count(s => !s.Agree && s.AnyGreen)}");
        Console.WriteLine($"  took a card with no rules green on offer: {took.Count(s => !s.AnyGreen)}" +
                          $" (skip was the suggestion on {took.Count(s => s.SkipGood)})");
        Console.WriteLine($"Skipped: {skipped.Count}. No rules green: {Share(skipped.Count(s => s.Agree), skipped.Count)}");

        void Top(string title, IEnumerable<(string Card, PickState State)> rows, Func<string, int> outOf)
        {
            Console.WriteLine(title);
            foreach (var g in rows.GroupBy(r => r.Card.TrimEnd('+')).OrderByDescending(g => g.Count()).Take(25))
                Console.WriteLine($"  {g.Count(),3} of {outOf(g.Key),3}  {g.Key}  " +
                                  string.Join(", ", g.GroupBy(r => r.State).OrderByDescending(s => s.Count())
                                      .Select(s => $"{s.Key} {s.Count()}")));
        }
        IEnumerable<(string Card, PickState State, bool Picked)> all = screens.SelectMany(s =>
            s.Offered.Select((c, i) => (c, s.States[i], s.Picked[i]))).ToList();
        int Taken(string card) => all.Count(r => r.Picked && r.Card.TrimEnd('+') == card);
        int Passed(string card) => all.Count(r => !r.Picked && r.Card.TrimEnd('+') == card);
        Top("Taken but not marked green (times, of times taken, and what the rules said):",
            all.Where(r => r.Picked && !Green(r.State)).Select(r => (r.Card, r.State)), Taken);
        Top("Marked green but passed over (times, of times passed over):",
            all.Where(r => !r.Picked && Green(r.State)).Select(r => (r.Card, r.State)), Passed);
    }
}
