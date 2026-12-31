using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// The warm-up thread against a screen judged at the same moment, on two logical CPUs (never CPU 0): each loop parses a fresh advice file
/// and synergy table, and every answer of both threads is compared with a single-threaded one. Fresh processes cover the statics, which
/// are cold only once. Two planted shared writes must be seen, or a clean run proves nothing.
/// tools/warmup_race_game_runtime.py runs it on the game's own .NET runtime.
/// </summary>
public static class WarmupRaceTest
{
    private enum Plant { None, Advice, Table }

    private static readonly byte[] AdviceBytes = Builtin();
    private static PickModel? _model;
    private static string[] _cards = [];
    private static Dictionary<string, IReadOnlyList<string>> _pairs = [];

    private static byte[] Builtin()
    {
        using Stream from = typeof(Rules).Assembly.GetManifestResourceStream("advice.json")!;
        MemoryStream into = new();
        from.CopyTo(into);
        return into.ToArray();
    }

    private static void Setup(string? picks)
    {
        _pairs = SourceGateTest.FixturePairs();
        _cards = _pairs.Keys.Where(k => k.StartsWith("CARD.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        if (picks == null) return;
        using GZipStream zip = new(File.OpenRead(picks), CompressionMode.Decompress);
        _model = PickModel.Parse(JsonNode.Parse(zip) as JsonObject) ?? throw new InvalidDataException("no pick model in " + picks);
    }

    private static JsonObject Table()
    {
        JsonObject rows = [];
        foreach (string id in _cards)
            rows[id] = new JsonArray(new JsonArray(_pairs[id].Select(w => (JsonNode?)w).ToArray()), new JsonArray());
        JsonObject made = new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = rows, ["relics"] = new JsonObject() } };
        // Through text, so the nodes are unread ones, as a downloaded table's are.
        return JsonNode.Parse(made.ToJsonString())!.AsObject();
    }

    /// <summary>A card reward, a shop and every offered card's hover, for two characters.</summary>
    private static string Screens(JsonObject table)
    {
        System.Text.StringBuilder said = new();
        foreach ((string character, int from) in new[] { ("IRONCLAD", 0), ("SILENT", 300) })
        {
            CardFacts Card(int i)
            {
                string id = _cards[(from + i * 7) % _cards.Length], name = id["CARD.".Length..];
                return new(new SynergyItem(id, name), name, i % 3 == 0 ? "Power" : i % 2 == 0 ? "Attack" : "Skill", "Common", false, i % 3, -1,
                    i % 3 == 1, false, false, new HashSet<string>(), new Dictionary<string, int>());
            }
            List<CardFacts> deck = Enumerable.Range(0, 35).Select(Card).ToList(), offered = Enumerable.Range(40, 3).Select(Card).ToList(),
                shop = Enumerable.Range(50, 7).Select(Card).ToList();
            List<SynergyItem> relics = [new("RELIC.BURNING_BLOOD", "BURNING_BLOOD", Relic: true)];
            RunFacts run = new(character, 3, 2, 24, 10, deck, relics, table, Rules.Solves, null, null);
            List<string> ids = deck.Select(c => c.Id).ToList();
            List<(string, int)> levels = deck.Select(c => (c.Id, 0)).ToList();

            List<CardReasons> rules = CardJudge.Judge(run, offered);
            var why = CardJudge.BarredWhy(offered, ids, deck, rules, run);
            Marked marked = PickMarks.Compose(_model, true, character, run.Ascension, run.Act, run.Floor, levels,
                offered.Select(c => (c.Id, 0)).ToList(), rules, true, why.Keys.ToHashSet(), CardJudge.SizeSkip(run), 0, why);
            said.Append(JsonSerializer.Serialize(rules)).Append(JsonSerializer.Serialize(marked)).Append(PickReasons.Words(marked.Cards));

            List<CardReasons> onSale = CardJudge.Judge(run, shop);
            ShopBudgetResult budget = ShopBudget.Apply(run, shop, onSale,
                shop.Select((_, i) => new ShopRow(40 + i * 15, false)).ToList(), 999, 75);
            var shopWhy = CardJudge.BarredWhy(shop, ids, deck, budget.Cards, run);
            GridCall values = PickMarks.ShopValues(_model, character, run.Ascension, run.Act, run.Floor, levels,
                shop.Select(c => (c.Id, 0)).ToList(), budget.Cards, shopWhy.Keys.ToHashSet(), null);
            said.Append(JsonSerializer.Serialize(budget.Cards)).Append(SuggestionWords.ShopLines(values, SuggestionWords.NoBars, budget.Cards));

            List<SynergyItem> owned = [.. deck.Select(c => c.Item), .. relics];
            foreach (CardFacts c in offered.Concat(shop))
                said.Append(JsonSerializer.Serialize(Synergy.Of(table, character, c.Item, owned, PickReasons.NotALink)));
        }
        return said.ToString();
    }

    public static int Run(string[] args)
    {
        // Logical CPUs 2 and 4; child processes inherit it.
        if (OperatingSystem.IsWindows() && Environment.ProcessorCount > 4) Process.GetCurrentProcess().ProcessorAffinity = 0b10100;
        if (args is ["child", var mask, ..]) return ChildRun(int.Parse(mask), args.ElementAtOrDefault(2));
        int loops = args.Length > 0 ? int.Parse(args[0]) : 2000, processes = args.Length > 1 ? int.Parse(args[1]) : 100;
        string? picks = args.ElementAtOrDefault(2);
        Setup(picks);
        Console.WriteLine($"runtime: Environment.Version {Environment.Version}, {typeof(object).Assembly.Location}");
        Console.WriteLine($"         System.Text.Json {typeof(JsonNode).Assembly.GetName().Version} at {typeof(JsonNode).Assembly.Location}");
        Console.WriteLine($"pick model: {(_model == null ? "none" : picks)}");

        // The single-threaded reference.
        Rules.Use(AdviceFile.Parse(AdviceBytes));
        string screens = Screens(Table()), warmed = Warmup.Once(_model);
        Rules.Use(AdviceFile.Parse(AdviceBytes));
        if (Screens(Table()) != screens || Warmup.Once(_model) != warmed)
        {
            Console.WriteLine("FAIL: two single-threaded answers differ");
            return 1;
        }

        int failed = 0;
        foreach (Plant plant in new[] { Plant.Advice, Plant.Table })
        {
            (int mismatches, int exceptions, _, _) = Loop(200, plant, screens, warmed);
            bool seen = mismatches + exceptions > 0;
            Console.WriteLine($"{(seen ? "ok" : "FAIL")}  planted {plant} write is seen: 200 loops, {mismatches} mismatches, {exceptions} exceptions");
            if (!seen) failed++;
        }

        Stopwatch watch = Stopwatch.StartNew();
        var clean = Loop(loops, Plant.None, screens, warmed);
        bool ok = clean.Mismatches == 0 && clean.Exceptions == 0;
        Console.WriteLine($"{(ok ? "ok" : "FAIL")}  fresh advice and table: {loops} loops ({clean.Overlapped} with both threads at work), " +
                          $"{clean.Mismatches} mismatches, {clean.Exceptions} exceptions, {watch.Elapsed.TotalSeconds:0} s");
        if (!ok) failed++;

        watch.Restart();
        int bad = 0;
        string expected = Hash(warmed) + " " + Hash(screens);
        for (int i = 0; i < processes; i++)
        {
            // How long the screen waits after the warm-up starts, in milliseconds, spread over the warm-up's length.
            ProcessStartInfo start = new(Environment.ProcessPath!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") start.ArgumentList.Add(typeof(WarmupRaceTest).Assembly.Location);
            foreach (string a in new[] { "warmup-race", "child", (i % 40).ToString() }) start.ArgumentList.Add(a);
            if (picks != null) start.ArgumentList.Add(picks);
            using Process child = Process.Start(start)!;
            Task<string> errors = child.StandardError.ReadToEndAsync();
            string said = child.StandardOutput.ReadToEnd().Trim();
            child.WaitForExit();
            if (child.ExitCode == 0 && said == expected) continue;
            if (bad++ == 0) Console.WriteLine($"  process {i}: exit {child.ExitCode}, {said} {errors.Result}");
        }
        Console.WriteLine($"{(bad == 0 ? "ok" : "FAIL")}  cold processes: {processes}, {bad} wrong or failed, {watch.Elapsed.TotalSeconds:0} s");
        if (bad != 0) failed++;
        Console.WriteLine(failed == 0 ? "warm-up race: all passed" : $"warm-up race: {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    private static string Hash(string s) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..16];

    /// <summary>One process, nothing run before: the real <see cref="Warmup.Start"/> and a screen beside it.</summary>
    private static int ChildRun(int waitMs, string? picks)
    {
        Setup(picks);
        JsonObject table = Table();
        string? warmed = null;
        Exception? error = null;
        Thread? thread = Warmup.Start(true, _model, m => error = new(m), () => warmed = Warmup.Once(_model));
        Thread.Sleep(waitMs);
        string screens = Screens(table);
        thread!.Join();
        if (error != null) throw error;
        Console.WriteLine(Hash(warmed!) + " " + Hash(screens));
        return 0;
    }

    private static (int Mismatches, int Exceptions, int Overlapped, int Loops) Loop(int loops, Plant plant, string screens, string warmed)
    {
        int mismatches = 0, exceptions = 0, overlapped = 0;
        byte[] altered = [];
        if (plant == Plant.Advice)
        {
            JsonObject file = JsonNode.Parse(AdviceBytes)!.AsObject();
            JsonObject lines = file["lines"]!.AsObject();
            foreach (string name in lines.Select(p => p.Key).ToList()) lines[name] = (string)lines[name]! + " (planted)";
            altered = System.Text.Encoding.UTF8.GetBytes(file.ToJsonString());
        }
        using Barrier gate = new(2);
        JsonObject table = [];
        AdviceFile real = Rules.Current, other = plant == Plant.Advice ? AdviceFile.Parse(altered)! : real;
        long warmFrom = 0, warmTo = 0;
        bool screenDone = false;
        void Thrown(Exception e)
        {
            if (Interlocked.Increment(ref exceptions) == 1 && plant == Plant.None) Console.WriteLine("  first exception: " + e);
        }

        Thread warm = new(() =>
        {
            for (int i = 0; i < loops; i++)
            {
                gate.SignalAndWait();
                // Every second loop the warm-up starts late, so either thread gets to a cold name first.
                if (i % 2 == 1) Thread.SpinWait(i % 97 * 2000);
                warmFrom = Stopwatch.GetTimestamp();
                try
                {
                    if (plant == Plant.None)
                    {
                        if (Warmup.Once(_model) != warmed) Interlocked.Increment(ref mismatches);
                    }
                    else
                    {
                        JsonObject rows = table["synergy"]!["cards"]!.AsObject();
                        for (int n = 0; !Volatile.Read(ref screenDone); n++)
                        {
                            if (plant == Plant.Advice) Rules.Use(n % 2 == 0 ? other : real);
                            else rows[_cards[n * 7 % 60]] = new JsonArray(new JsonArray(), new JsonArray());
                        }
                    }
                }
                catch (Exception e)
                {
                    Thrown(e);
                }
                warmTo = Stopwatch.GetTimestamp();
                gate.SignalAndWait();
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
        warm.Start();

        for (int i = 0; i < loops; i++)
        {
            // Both threads are at the gate: everything here is cold again.
            real = AdviceFile.Parse(AdviceBytes)!;
            Rules.Use(real);
            table = Table();
            screenDone = false;
            gate.SignalAndWait();
            if (i % 4 == 2) Thread.SpinWait(i % 89 * 2000);
            long from = Stopwatch.GetTimestamp();
            try
            {
                // As a finished download does: the advice file is replaced by an equal one while the warm-up reads it.
                if (plant == Plant.None && i % 10 == 9) Rules.Use(AdviceFile.Parse(AdviceBytes));
                if (Screens(table) != screens) Interlocked.Increment(ref mismatches);
            }
            catch (Exception e)
            {
                Thrown(e);
            }
            long to = Stopwatch.GetTimestamp();
            Volatile.Write(ref screenDone, true);
            gate.SignalAndWait();
            if (from < warmTo && warmFrom < to) overlapped++;
        }
        warm.Join();
        Rules.Use(AdviceFile.Parse(AdviceBytes));
        return (mismatches, exceptions, overlapped, loops);
    }
}
