using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// <see cref="Warmup"/>: it runs without the game, reaches no log or file writer and sets no static field, a first screen after it
/// answers as in a cold process and faster (fresh processes on one core), and a failure in it is logged once and goes no further.
/// </summary>
public static class WarmupTest
{
    private static readonly string[] Writers =
    [
        "HelpLog", "ShopLog", "ChestLog", "EventLog", "BotNetLog", "RunHealth", "LogHealth", "ModFiles", "CheckpointFile", "RunCheckpoint",
        "Uploader", "MainFile",
    ];

    private static readonly string[] IoTypes =
        ["System.IO.File", "System.IO.Directory", "System.IO.FileStream", "System.IO.StreamWriter", "System.IO.FileInfo", "System.Console"];

    public static int SelfTest()
    {
        int failed = 0;
        void Check(string what, bool ok)
        {
            Console.WriteLine($"{(ok ? "ok" : "FAIL")}  {what}");
            if (!ok) failed++;
        }

        // Fresh processes first, alternating, so neither side gets the quieter machine.
        const int runs = 7;
        List<double> cold = [], warm = [];
        HashSet<string> coldSaid = [], warmSaid = [];
        for (int i = 0; i < runs; i++)
            foreach ((string mode, List<double> ms, HashSet<string> said) in new[] { ("cold", cold, coldSaid), ("warm", warm, warmSaid) })
            {
                string[] line = Child(mode).Split(' ');
                ms.Add(double.Parse(line[0], System.Globalization.CultureInfo.InvariantCulture));
                said.Add(line[1]);
            }
        cold.Sort();
        warm.Sort();
        Console.WriteLine($"  first screen, ms, {runs} processes each: cold median {cold[runs / 2]:0.0} ({cold[0]:0.0}-{cold[^1]:0.0}), " +
                          $"warmed median {warm[runs / 2]:0.0} ({warm[0]:0.0}-{warm[^1]:0.0})");
        Check("warm-up: the first screen after it answers exactly as in a cold process",
            coldSaid.Count == 1 && warmSaid.SetEquals(coldSaid));
        Check("warm-up: the first screen's median is under 70% of the cold one", warm[runs / 2] < 0.7 * cold[runs / 2]);

        string? help = HelpLog.Snapshot()?.ToJsonString();
        string answer = Warmup.Once(null);
        Check("warm-up: runs without the game and its screens get words", answer.Length > 20);
        Check("warm-up: the help log is as it was", HelpLog.Snapshot()?.ToJsonString() == help);
        // FallbackMode is a switch a file leaves out to mean off; every real screen asks for it too.
        List<string> lacking = Rules.Missing.Where(n => n != "FallbackMode").ToList();
        Check("warm-up: asks for no name the advice file lacks" + (lacking.Count == 0 ? "" : " (" + string.Join(", ", lacking) + ")"),
            lacking.Count == 0);
        (List<MethodBase> reached, List<string> writes, List<string> staticSets) = Walk(typeof(Warmup).GetMethod("Once",
            BindingFlags.Static | BindingFlags.NonPublic)!);
        Console.WriteLine($"  warm-up reaches {reached.Count} methods: " + string.Join("; ", reached.GroupBy(m => Outer(m.DeclaringType!).Name)
            .OrderBy(g => g.Key).Select(g => g.Key + " (" + string.Join(", ", g.Select(m => m.Name).Distinct().Order()) + ")")));
        Check("warm-up: the walk reaches the judge, the gate, the rows and the shop budget",
            new[] { "Judge", "Derive", "Parse", "Apply" }.All(n => reached.Any(m => m.Name == n)));
        Check("warm-up: reaches no log or file writer" + (writes.Count == 0 ? "" : " (" + string.Join(", ", writes) + ")"), writes.Count == 0);
        Check("warm-up: sets no static field" + (staticSets.Count == 0 ? "" : " (" + string.Join(", ", staticSets) + ")"), staticSets.Count == 0);
        // The advice file's JSON is read by both threads; this runtime builds a node's children safely for that.
        Check("warm-up: this runtime's JSON nodes are built for concurrent reads",
            new[] { typeof(JsonObject), typeof(JsonArray) }.All(t =>
                t.GetMethod("GetUnderlyingRepresentation", BindingFlags.Instance | BindingFlags.NonPublic) != null));

        List<string> logged = [];
        Check("warm-up: not started with suggestions off", Warmup.Start(false, null, logged.Add) == null);
        using ManualResetEventSlim looked = new();
        Thread? thread = Warmup.Start(null, null, logged.Add, () =>
        {
            looked.Wait();
            throw new InvalidOperationException("planted");
        });
        bool low = thread is { IsBackground: true, Priority: ThreadPriority.BelowNormal };
        looked.Set();
        thread?.Join();
        Check("warm-up: runs in the background at low priority", low);
        Check("warm-up: a failure is logged once and goes no further", logged.Count == 1 && logged[0].Contains("planted"));
        Check("warm-up: starts once per process", Warmup.Start(true, null, logged.Add) == null);
        // Its own process: an exception leaving the thread ends it, and this one has already started its warm-up.
        bool survived;
        try { survived = Child("throwlog") == "survived"; }
        catch (InvalidOperationException) { survived = false; }
        Check("warm-up: a failure whose logger throws does not end the process", survived);
        Console.WriteLine(failed == 0 ? "warm-up: all passed" : $"warm-up: {failed} FAILED");
        return failed == 0 ? 0 : 1;
    }

    private static string Child(string mode)
    {
        ProcessStartInfo start = new(Environment.ProcessPath!) { RedirectStandardOutput = true, UseShellExecute = false };
        // Run as "dotnet Probe.dll", the path is dotnet's and it needs the dll named.
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") start.ArgumentList.Add(typeof(WarmupTest).Assembly.Location);
        start.ArgumentList.Add("warmup");
        start.ArgumentList.Add(mode);
        using Process child = Process.Start(start)!;
        string said = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        if (child.ExitCode != 0) throw new InvalidOperationException($"warm-up child {mode} failed: {said}");
        return said.Trim().Split('\n')[^1].Trim();
    }

    /// <summary>One process: a warm-up that fails with a logger that throws.</summary>
    private static int ThrowingLogger()
    {
        int told = 0;
        Thread? thread = Warmup.Start(null, null, _ =>
        {
            told++;
            throw new InvalidOperationException("planted logger");
        }, () => throw new InvalidOperationException("planted"));
        thread?.Join();
        if (thread == null || told != 1) return 1;
        Console.WriteLine("survived");
        return 0;
    }

    /// <summary>One process: the first card reward of a screen unlike the warm-up's, with or without the warm-up before it.</summary>
    public static int Time(string mode)
    {
        if (mode == "throwlog") return ThrowingLogger();
        // One core, never logical CPU 0.
        if (OperatingSystem.IsWindows() && Environment.ProcessorCount > 2) Process.GetCurrentProcess().ProcessorAffinity = 4;
        Dictionary<string, IReadOnlyList<string>> pairs = SourceGateTest.FixturePairs();
        string[] cards = pairs.Keys.Where(k => k.StartsWith("CARD.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        JsonArray Arr(IEnumerable<string> words) => new(words.Select(w => (JsonNode?)w).ToArray());
        JsonObject rows = [];
        foreach (string id in cards) rows[id] = new JsonArray(Arr(pairs[id]), Arr([]));
        JsonObject table = new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = rows, ["relics"] = new JsonObject() } };
        CardFacts Card(int i)
        {
            string id = cards[i * 7 % cards.Length], name = id["CARD.".Length..];
            return new(new SynergyItem(id, name), name, i % 2 == 0 ? "Attack" : "Skill", "Common", false, i % 3, -1, i % 3 == 0, false,
                false, new HashSet<string>(), new Dictionary<string, int>());
        }
        List<CardFacts> deck = Enumerable.Range(0, 35).Select(Card).ToList(), offered = Enumerable.Range(40, 3).Select(Card).ToList();
        // The game has read the lists by the end of loading (MainFile), so neither side is timed on that.
        SolveLists? lists = Rules.Solves;

        if (mode == "warm")
        {
            List<string> errors = [];
            Thread? thread = Warmup.Start(true, null, errors.Add);
            thread?.Join();
            if (thread == null || errors.Count > 0) return 1;
        }

        long from = Stopwatch.GetTimestamp();
        RunFacts run = new("SILENT", 3, 3, 40, 10, deck, [], table, lists, null, null);
        List<CardReasons> rules = CardJudge.Judge(run, offered);
        var why = CardJudge.BarredWhy(offered, deck.Select(c => c.Id), deck, rules, run);
        Marked marked = PickMarks.Compose(null, true, run.Character, run.Ascension, run.Act, run.Floor, deck.Select(c => (c.Id, 0)).ToList(),
            offered.Select(c => (c.Id, 0)).ToList(), rules, true, why.Keys.ToHashSet(), CardJudge.SizeSkip(run), 0, why);
        string words = PickReasons.Words(marked.Cards);
        double ms = Stopwatch.GetElapsedTime(from).TotalMilliseconds;

        string said = JsonSerializer.Serialize(rules) + JsonSerializer.Serialize(marked) + string.Join(",", why.OrderBy(p => p.Key)) + words;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(said)))[..16];
        Console.WriteLine(FormattableString.Invariant($"{ms:0.00} {hash}"));
        return 0;
    }

    private static Type Outer(Type t) => t.DeclaringType is { } d ? Outer(d) : t;

    /// <summary>Every method of this assembly reached by calls and delegates from <paramref name="root"/> (static constructors and
    /// calls through interfaces into another class are not followed), the writers among what they call, and the static fields they set.</summary>
    private static (List<MethodBase>, List<string> Writes, List<string> StaticSets) Walk(MethodBase root)
    {
        Dictionary<short, OpCode> codes = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);
        HashSet<MethodBase> seen = [root];
        Queue<MethodBase> todo = new([root]);
        SortedSet<string> writes = [], sets = [];
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.DeclaredOnly;
        void Reach(MethodBase next)
        {
            Type type = next.DeclaringType!;
            if (Writers.Contains(Outer(type).Name) || IoTypes.Contains(type.FullName))
                writes.Add(Outer(type).Name + "." + next.Name);
            if (type.Assembly != root.Module.Assembly) return;
            if (seen.Add(next)) todo.Enqueue(next);
            // An iterator's or lambda class's work is in its own methods.
            if (next is ConstructorInfo && type.Name.StartsWith('<'))
                foreach (MethodInfo m in type.GetMethods(all))
                    if (seen.Add(m)) todo.Enqueue(m);
        }

        while (todo.Count > 0)
        {
            MethodBase method = todo.Dequeue();
            byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
            Type[]? typeArgs = method.DeclaringType!.IsGenericType ? method.DeclaringType.GetGenericArguments() : null;
            Type[]? methodArgs = method is MethodInfo { IsGenericMethod: true } g ? g.GetGenericArguments() : null;
            for (int at = 0; at < il.Length;)
            {
                short value = il[at++];
                if (value == 0xFE) value = (short)(0xFE00 | il[at++]);
                OpCode op = codes[value];
                if (op.OperandType == OperandType.InlineMethod)
                    Reach(method.Module.ResolveMethod(BitConverter.ToInt32(il, at), typeArgs, methodArgs)!);
                // Compiler-made delegate caches aside: they are filled with equal values whoever gets there first.
                if (op == OpCodes.Stsfld && method.Module.ResolveField(BitConverter.ToInt32(il, at), typeArgs, methodArgs) is { } f &&
                    !f.DeclaringType!.Name.StartsWith('<') && method is not ConstructorInfo { IsStatic: true })
                    sets.Add(f.DeclaringType.Name + "." + f.Name);
                at += op.OperandType switch
                {
                    OperandType.InlineNone => 0,
                    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                    OperandType.InlineVar => 2,
                    OperandType.InlineI8 or OperandType.InlineR => 8,
                    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
                    _ => 4,
                };
            }
        }
        return (seen.ToList(), writes.ToList(), sets.ToList());
    }
}
