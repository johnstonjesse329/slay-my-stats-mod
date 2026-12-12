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
    private sealed record Screen(string Run, string Character, int Ascension, int Act, int Floor,
        IReadOnlyList<string> Offered, IReadOnlyList<PickState> States, IReadOnlyList<bool> Picked, bool SkipGood, IReadOnlyList<string> Why,
        JsonObject State, Marked? Composed = null, int Stage = 0)
    {
        public bool Took => Picked.Any(p => p);
        public bool AnyGreen => States.Any(Green);
        /// <summary>Agreed: took a green card, or took nothing with no green card on offer.</summary>
        public bool Agree => Took ? Picked.Zip(States).Any(x => x.First && Green(x.Second)) : !AnyGreen;
    }

    private static bool Green(PickState s) => s is PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data;

    /// <summary>Rooms whose card offer is a combat reward. Shops log their stock as an offer too; price decides
    /// there, so they are left out.</summary>
    private static readonly HashSet<string> Rewards = ["monster", "elite", "boss"];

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
        Report(screens);
        if (model != null) ReportComposed(screens);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile))!);
        string extra = model == null ? "" : "\tcomposed offer (* taken)\tcomposed green\tcomposed skip\toverridden\tsuggested\tbars\tconfidence\tstage\trule";
        File.WriteAllLines(outFile, new[] { "run\trating\tcharacter\tascension\tact\tfloor\tagree\tskip suggested\toffer (* taken)\twhy" + extra + "\tadvice_rev\tadvice_build\tprobe_commit" }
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
                $"\t{AdviceIdentity.Rev}\t{AdviceIdentity.Build}\t{BuildCommit.Value}")));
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
    private static List<Screen>? Screens(string name, JsonObject run, RunRecord record, SolveLists lists,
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
        foreach ((int act, int at, JsonObject point) in Enumerable.Reverse(points))
        {
            if (point["player_stats"]?[0] is not JsonObject stats) continue;
            List<Held> deck = unwound.Before[at - 1];
            if (stats["card_choices"] is not JsonArray choices || choices.Count == 0 ||
                !Rewards.Contains((string?)point["map_point_type"] ?? "")) continue;
            List<(string Id, int Floor)> heldRelics = relics.Where(r => r.Floor < at).ToList();
            List<SynergyItem> have = deck.Select(c => Item(c)).Concat(heldRelics
                .Select(r => new SynergyItem(r.Id, r.Id[(r.Id.IndexOf('.') + 1)..], Relic: true))).ToList();
            List<Held> offered = choices.Select(c => Card(c!["card"]!)).ToList();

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
            (double, double)? actDamage = Strength.Of(sofar, demand, act - 1, 0) is { } strength && strength.Current.Act == act - 1
                ? (strength.Current.Taken, strength.Current.WinTaken) : null;
            RecentFights? recent = Ruler.Recent(Ruler.RunFights(sofar), demand, f => f.Taken, SolveLists.HurtFights);
            // Whether the Decimillipede elite is fought by this screen (its own reward counts: the fight is behind the player, as live).
            string until = PickReasons.AllEnemyUntilEncounter;
            bool encounterFought = points.Any(p => p.Floor <= at &&
                (p.Point["rooms"]?.AsArray().Any(r => (string?)r?["model_id"] == until) ?? false));
            List<CardReasons> raw = Advice.Judge(lists, table, catalog, character, have,
                offered.Select(c => (Item(c), 1)).ToList(), act, ascension, at, recent, actDamage, encounterFought);
            List<CardReasons> judged = PickReasons.OneKind(raw);
            // With a model, the marks the game would show: the one function the game's card screen calls too.
            IReadOnlySet<int> barred = CardJudge.Barred(offered.Select(c => catalog.Facts(Item(c), 1)).ToList(), deck.Select(c => c.Id),
                deck.Select(c => catalog.Facts(Item(c), 1)).ToList(), raw,
                Advice.Run(lists, table, catalog, character, have, act, ascension, at, recent, actDamage, encounterFought));
            // How far through the act's map rows the floor is, as the game reads it live (LateBar.Stage).
            int actStart = points.Count(p => p.Act < act), actLength = points.Count(p => p.Act == act);
            int stage = LateBar.Stage(act, at - 1 - actStart, actLength);
            Marked? composed = model == null ? null : PickMarks.Compose(model, true, character, ascension, act, at,
                deck.Select(c => (c.Id, c.Level)).ToList(), offered.Select(c => (c.Id, c.Level)).ToList(), raw, oneKind: true, barred,
                stage: stage);
            // What the rules alone show once a barred card's green is put away (the fallback PickMarks.Compose uses).
            IReadOnlyList<CardReasons> unbarred = PickReasons.OneKind(raw.Select((c, i) =>
                c.Green && barred.Contains(i) ? new CardReasons(c.Name, [], []) : c).ToList());
            screens.Add(new Screen(name, character, ascension, act, at, judged.Select(j => j.Name).ToList(),
                judged.Select(j => j.State).ToList(), choices.Select(c => (bool)c!["was_picked"]!).ToList(),
                PickReasons.SkipIsGood(act, judged),
                judged.Select(j => string.Join(';', j.With) + "|" + string.Join(';', j.Solves) + "|" + j.Detail).ToList(),
                // The screen as the game would know it: what the pick model reads (PickModel) and trains on.
                new JsonObject
                {
                    ["run"] = name, ["character"] = character, ["ascension"] = ascension, ["act"] = act, ["floor"] = at,
                    ["deck"] = new JsonArray(deck.Select(c => (JsonNode)new JsonArray(c.Id, c.Level)).ToArray()),
                    ["offered"] = new JsonArray(offered.Select((c, i) =>
                        (JsonNode)new JsonArray(c.Id, c.Level, (bool)choices[i]!["was_picked"]!)).ToArray()),
                    ["states"] = new JsonArray(judged.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["needs"] = new JsonArray(judged.Select(j => (JsonNode)string.Join(';', j.Solves)).ToArray()),
                    ["raw"] = new JsonArray(raw.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["barred"] = new JsonArray(barred.Order().Select(i => (JsonNode)i).ToArray()),
                    ["rulesStates"] = new JsonArray(unbarred.Select(j => (JsonNode)j.State.ToString()).ToArray()),
                    ["rulesGreen"] = new JsonArray(unbarred.Select(j => (JsonNode)j.Green).ToArray()),
                    ["rulesSkip"] = PickReasons.SkipIsGood(act, unbarred),
                }, composed, stage));
        }

        screens.Reverse();
        return screens;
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

    private static Held Card(JsonNode card) => new((string)card["id"]!, (int)(card["current_upgrade_level"] ?? 0));

    private static SynergyItem Item(Held card)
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
