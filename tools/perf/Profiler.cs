using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Godot;
using HarmonyLib;

namespace SmsPerf;

/// <summary>
/// Counts and times every method of the measured assemblies from outside, with Harmony. The entry point of a call
/// is the bottom-most measured frame on the thread's stack; everything counted under it is charged to it.
/// Counted APIs are counted only while a measured frame is on the stack, once per outermost call of a category
/// (File.ReadAllText calling another File method is one file operation).
/// </summary>
internal static class Profiler
{
    public static readonly string[] Cats = ["file", "store", "godotfile", "search", "slots", "reflection", "json", "copy", "parse"];
    private const int File_ = 0, Store = 1, GodotFile = 2, Search = 3, Slots = 4, Reflection = 5, Json = 6, Copy = 7, Parse = 8;
    private const int Samples = 1024;

    private sealed class ThreadState
    {
        public int Depth, Entry;
        public long Bytes, Ticks;
        public readonly int[] Cat = new int[Cats.Length];
    }

    [ThreadStatic] private static ThreadState? _state;
    private static ThreadState State => _state ??= new ThreadState();

    internal sealed class Stat
    {
        public long Calls, OffCalls, Exceptions, MethodCalls, OffMethodCalls, Ever;
        public long FrameCalls, MaxFrameCalls;
        public readonly long[] Total = new long[Cats.Length], Off = new long[Cats.Length], Frame = new long[Cats.Length], MaxFrame = new long[Cats.Length];
        public readonly long[] Ticks = new long[Samples], Bytes = new long[Samples];
        public long ByteSum, TickSum, FrameBytes, MaxFrameBytes;
        public int Sampled;

        public void Clear()
        {
            Calls = OffCalls = Exceptions = MethodCalls = OffMethodCalls = FrameCalls = MaxFrameCalls = 0;
            ByteSum = TickSum = FrameBytes = MaxFrameBytes = 0;
            Sampled = 0;
            Array.Clear(Total); Array.Clear(Off); Array.Clear(Frame); Array.Clear(MaxFrame);
        }
    }

    private static readonly Dictionary<MethodBase, int> Ids = [];
    private static readonly List<MethodBase> Methods = [];
    private static Stat[] _stats = [];
    private static int _main;

    public static readonly List<string> PatchFailures = [];
    public static readonly List<string> Skipped = [];

    public static int Count => Methods.Count;

    public static bool Measurable(MethodBase m, out string why)
    {
        why = "";
        if (m.IsAbstract) why = "abstract";
        else if (m.ContainsGenericParameters || m.DeclaringType!.ContainsGenericParameters) why = "generic";
        else if ((m.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native)) != 0) why = "not IL";
        else if (m.GetMethodBody() == null) why = "no body";
        else if (m is ConstructorInfo { IsStatic: true }) why = "static constructor";
        return why.Length == 0;
    }

    public static IEnumerable<MethodBase> AllMethods(IEnumerable<Type> types)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (Type t in types)
        {
            foreach (MethodInfo m in t.GetMethods(all)) yield return m;
            foreach (ConstructorInfo c in t.GetConstructors(all)) yield return c;
        }
    }

    /// <summary>A name that does not move when an unrelated lambda is added: compiler ordinals are dropped.</summary>
    public static string Name(MethodBase m) => Unique.GetValueOrDefault(m) ?? Plain(m);

    private static readonly Dictionary<MethodBase, string> Unique = [];

    /// <summary>Two methods that would share a name (two lambdas of one method, overloads) get a number, in the order
    /// the assembly lists them, so one that never ran is not hidden behind one that did.</summary>
    public static void NameAll(Type[] types)
    {
        foreach (var group in AllMethods(types).GroupBy(Plain))
        {
            List<MethodBase> same = group.OrderBy(m => m.MetadataToken).ToList();
            for (int i = 1; i < same.Count; i++) Unique[same[i]] = $"{group.Key}#{i + 1}";
        }
    }

    private static string Plain(MethodBase m)
    {
        string type = m.DeclaringType!.FullName ?? m.DeclaringType.Name;
        type = Regex.Replace(type, @"^SlayMyStats(\.SlayMyStatsCode)?\.", "");
        type = Regex.Replace(type, @"\+<>c(__DisplayClass[\d_]+)?", "");
        type = Regex.Replace(type, @"\+<([^>]+)>d__\d+", ".$1.async");
        string name = m.Name;
        name = Regex.Replace(name, @"^<([^>]*)>g__(\w+)\|[\d_]+$", "$1.$2");
        name = Regex.Replace(name, @"^<([^>]*)>b__[\d_]+$", "$1.lambda");
        return $"{type}.{name}".Replace('+', '.').Replace("..", ".");
    }

    /// <summary>Patch these methods with the profiling hooks. A method that cannot be patched is recorded.</summary>
    public static void Patch(Harmony harmony, IEnumerable<MethodBase> methods)
    {
        _main = System.Environment.CurrentManagedThreadId;
        var prefix = new HarmonyMethod(typeof(Profiler), nameof(Enter)) { priority = Priority.First };
        var finalizer = new HarmonyMethod(typeof(Profiler), nameof(Leave)) { priority = Priority.Last };
        List<MethodBase> wanted = [];
        foreach (MethodBase m in methods)
        {
            if (!Measurable(m, out string why)) { if (why != "abstract") Skipped.Add($"{Name(m)}: {why}"); continue; }
            Ids[m] = Methods.Count;
            Methods.Add(m);
            wanted.Add(m);
        }
        var stats = new Stat[Methods.Count];
        for (int i = 0; i < stats.Length; i++) stats[i] = i < _stats.Length ? _stats[i] : new Stat();
        _stats = stats;
        foreach (MethodBase m in wanted)
        {
            try { harmony.Patch(m, prefix: prefix, finalizer: finalizer); }
            catch (Exception e) { PatchFailures.Add($"{Name(m)}: {e.GetBaseException().Message}"); }
        }
    }

    private static void Enter(MethodBase __originalMethod, out bool __state)
    {
        __state = false;
        if (!Ids.TryGetValue(__originalMethod, out int id)) return;
        ThreadState s = State;
        __state = true;
        Stat stat = _stats[id];
        bool main = System.Environment.CurrentManagedThreadId == _main;
        Interlocked.Increment(ref stat.MethodCalls);
        Interlocked.Increment(ref stat.Ever);
        if (!main) Interlocked.Increment(ref stat.OffMethodCalls);
        if (s.Depth++ != 0) return;
        s.Entry = id;
        s.Bytes = GC.GetAllocatedBytesForCurrentThread();
        s.Ticks = Stopwatch.GetTimestamp();
    }

    private static void Leave(bool __state, Exception? __exception)
    {
        if (!__state) return;
        ThreadState s = State;
        if (__exception != null) Interlocked.Increment(ref _stats[s.Entry].Exceptions);
        if (--s.Depth != 0) return;
        long ticks = Stopwatch.GetTimestamp() - s.Ticks, bytes = GC.GetAllocatedBytesForCurrentThread() - s.Bytes;
        Stat stat = _stats[s.Entry];
        if (System.Environment.CurrentManagedThreadId != _main) { Interlocked.Increment(ref stat.OffCalls); return; }
        stat.Calls++;
        stat.FrameCalls++;
        stat.FrameBytes += bytes;
        stat.ByteSum += bytes;
        stat.TickSum += ticks;
        int at = stat.Sampled++ % Samples;
        stat.Ticks[at] = ticks;
        stat.Bytes[at] = bytes;
    }

    // ---- counted APIs

    private static bool Hit(int cat)
    {
        ThreadState s = State;
        if (s.Depth == 0) return false;
        // What the game's storage does inside one store call is that store call, not the mod's own file operations.
        if ((cat == File_ || cat == GodotFile) && s.Cat[Store] > 0) return false;
        if (s.Cat[cat]++ == 0)
        {
            Stat stat = _stats[s.Entry];
            Interlocked.Increment(ref stat.Total[cat]);
            if (System.Environment.CurrentManagedThreadId == _main) stat.Frame[cat]++;
            else Interlocked.Increment(ref stat.Off[cat]);
        }
        return true;
    }

    private static void Done(int cat, bool hit)
    {
        if (hit) State.Cat[cat]--;
    }

    private static void P0(out bool __state) => __state = Hit(File_);
    private static void F0(bool __state) => Done(File_, __state);
    private static void P1(out bool __state) => __state = Hit(Store);
    private static void F1(bool __state) => Done(Store, __state);
    private static void P2(out bool __state) => __state = Hit(GodotFile);
    private static void F2(bool __state) => Done(GodotFile, __state);
    private static void P3(out bool __state) => __state = Hit(Search);
    private static void F3(bool __state) => Done(Search, __state);
    private static void P4(out bool __state) => __state = Hit(Slots);
    private static void F4(bool __state) => Done(Slots, __state);
    private static void P5(out bool __state) => __state = Hit(Reflection);
    private static void F5(bool __state) => Done(Reflection, __state);
    private static void P6(out bool __state) => __state = Hit(Json);
    private static void F6(bool __state) => Done(Json, __state);
    // The synergy table is the only object the mod copies that has a "synergy" key.
    private static void P7(object __instance, out bool __state) =>
        __state = __instance is JsonObject o && o.ContainsKey("synergy") && Hit(Copy);
    private static void F7(bool __state) => Done(Copy, __state);
    private static void P8(out bool __state) => __state = Hit(Parse);
    private static void F8(bool __state) => Done(Parse, __state);

    public static readonly JsonObject Counted = [];

    /// <summary>Patch the counted APIs. A target that names no patchable method is a failure of its own.</summary>
    /// <param name="only">For the target test: the one category to patch.</param>
    public static void PatchCounters(Harmony harmony, Assembly mod, string? only = null)
    {
        foreach (var (cat, target, methods) in CounterTargets(mod))
        {
            if (only != null && Cats[cat] != only) continue;
            var pre = new HarmonyMethod(typeof(Profiler), "P" + cat);
            var fin = new HarmonyMethod(typeof(Profiler), "F" + cat);
            int n = 0;
            if (methods.Count == 0) PatchFailures.Add($"counter {Cats[cat]} {target}: no method to patch");
            foreach (MethodBase m in methods)
            {
                try { harmony.Patch(m, prefix: pre, finalizer: fin); n++; }
                catch (Exception e) { PatchFailures.Add($"counter {Cats[cat]} {m.DeclaringType!.Name}.{m.Name}: {e.GetBaseException().Message}"); }
            }
            Counted[Cats[cat]] = (Counted[Cats[cat]]?.GetValue<int>() ?? 0) + n;
        }
    }

    /// <summary>What each counter patches: its category, the target's name, and the patchable methods it resolves to.</summary>
    public static List<(int Cat, string Target, List<MethodBase> Methods)> CounterTargets(Assembly mod)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        List<(int, string, List<MethodBase>)> found = [];
        void Add(int cat, IEnumerable<MethodBase> methods, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(methods))] string target = "") =>
            found.Add((cat, target, methods.Where(m => Measurable(m, out _)).ToList()));
        IEnumerable<MethodBase> Of(Type t, params string[] names) =>
            t.GetMethods(all).Where(m => names.Length == 0 || names.Contains(m.Name));

        Add(File_, Of(typeof(System.IO.File)).Where(m => ((MethodInfo)m).IsPublic));
        Add(File_, Of(typeof(System.IO.Directory)).Where(m => ((MethodInfo)m).IsPublic));
        Add(File_, typeof(System.IO.FileStream).GetConstructors());
        Type store = mod.GetType("SlayMyStats.SlayMyStatsCode.GameStore", true)!;
        Add(Store, Of(store).Where(m => !m.IsStatic));
        Add(GodotFile, Of(typeof(Godot.FileAccess), "Open", "OpenCompressed", "OpenEncrypted", "OpenEncryptedWithPass", "FileExists",
            "GetFileAsBytes", "GetFileAsString", "GetModifiedTime", "GetMd5", "GetSha256"));
        Add(GodotFile, Of(typeof(DirAccess), "Open", "DirExists", "DirExistsAbsolute", "FileExists", "GetFilesAt", "GetDirectoriesAt",
            "MakeDirAbsolute", "MakeDirRecursiveAbsolute", "RemoveAbsolute", "RenameAbsolute", "CopyAbsolute", "ListDirBegin"));
        // Load<T> is generic and cannot be patched; it calls this one.
        Add(GodotFile, Of(typeof(ResourceLoader), "Load"));
        Add(Search, Of(typeof(Node), "GetNode", "GetNodeOrNull", "FindChild", "FindChildren", "GetChildren", "FindParent"));
        Type merchant = typeof(MegaCrit.Sts2.Core.Nodes.Screens.Shops.NMerchantInventory);
        Add(Slots, Of(merchant, "GetAllSlots"));
        Add(Reflection, Of(typeof(AccessTools), "Field", "DeclaredField", "Property", "DeclaredProperty", "Method", "DeclaredMethod",
            "Constructor", "DeclaredConstructor", "TypeByName", "Inner"));
        Add(Reflection, Of(typeof(Traverse), "Field", "Property", "Method", "Type"));
        Add(Reflection, Of(typeof(object).GetType(), "GetField", "GetPropertyImpl", "GetMethodImpl"));
        Add(Json, Of(typeof(JsonNode), "Parse"));
        Add(Json, Of(typeof(JsonDocument), "Parse"));
        // JsonSerializer.Deserialize<T> is generic and cannot be patched whole: every parse builds a reader, so that is counted too.
        Add(Json, typeof(Utf8JsonReader).GetConstructors().Where(c => c.GetParameters().Length == 3));
        // Deep copies of the synergy table only (see P7); the mod's other copies are not this cost.
        Add(Copy, Of(typeof(JsonNode), "DeepClone"));
        // Every read of one synergy row from the table's JSON.
        Add(Parse, Of(mod.GetType("SlayMyStats.SlayMyStatsCode.Synergy", true)!, "Parse"));
        return found;
    }

    // ---- windows

    public static void Clear()
    {
        foreach (Stat s in _stats) s.Clear();
    }

    public static void EndFrame()
    {
        foreach (Stat s in _stats)
        {
            if (s.FrameCalls > s.MaxFrameCalls) s.MaxFrameCalls = s.FrameCalls;
            if (s.FrameBytes > s.MaxFrameBytes) s.MaxFrameBytes = s.FrameBytes;
            s.FrameCalls = s.FrameBytes = 0;
            for (int c = 0; c < Cats.Length; c++)
            {
                if (s.Frame[c] > s.MaxFrame[c]) s.MaxFrame[c] = s.Frame[c];
                s.Frame[c] = 0;
            }
        }
    }

    private static double Us(long ticks) => Math.Round(ticks * 1e6 / Stopwatch.Frequency, 2);

    /// <summary>Entry points seen since the last clear, and every method called (name to calls).</summary>
    public static (JsonArray Entries, JsonObject Called) Snapshot()
    {
        JsonArray entries = [];
        SortedDictionary<string, long> called = new(StringComparer.Ordinal);
        for (int i = 0; i < _stats.Length; i++)
        {
            Stat s = _stats[i];
            if (s.MethodCalls > 0) called[Name(Methods[i])] = called.GetValueOrDefault(Name(Methods[i])) + s.MethodCalls;
            if (s.Calls == 0 && s.OffCalls == 0 && s.Total.Sum() == 0) continue;
            int n = Math.Min(s.Sampled, Samples);
            long[] ticks = s.Ticks.Take(n).Order().ToArray(), bytes = s.Bytes.Take(n).Order().ToArray();
            JsonObject cats = [];
            for (int c = 0; c < Cats.Length; c++)
                if (s.Total[c] > 0) cats[Cats[c]] = new JsonObject { ["total"] = s.Total[c], ["max_frame"] = s.MaxFrame[c], ["off"] = s.Off[c] };
            entries.Add(new JsonObject
            {
                ["entry"] = Name(Methods[i]), ["calls"] = s.Calls, ["off_calls"] = s.OffCalls, ["exceptions"] = s.Exceptions,
                ["max_frame_calls"] = s.MaxFrameCalls, ["ops"] = cats,
                ["us_median"] = n == 0 ? 0 : Us(ticks[n / 2]), ["us_p95"] = n == 0 ? 0 : Us(ticks[n * 95 / 100]), ["us_total"] = Us(s.TickSum),
                ["bytes_median"] = n == 0 ? 0 : bytes[n / 2], ["bytes_total"] = s.ByteSum, ["bytes_max_frame"] = s.MaxFrameBytes,
            });
        }
        JsonObject o = [];
        foreach (var (k, v) in called) o[k] = v;
        return (entries, o);
    }

    /// <summary>Every method called since it was patched, windows or not.</summary>
    public static JsonArray CalledEver() =>
        new(_stats.Select((s, i) => (s, i)).Where(x => x.s.Ever > 0).Select(x => Name(Methods[x.i])).Distinct()
            .Order(StringComparer.Ordinal).Select(n => (JsonNode?)n).ToArray());

    // ---- entry points, read from the built assembly

    /// <summary>Every way the game can get into the mod: its Harmony patches, delegates its code hands to something
    /// that keeps them (events, signals, timers, tasks, its own holders), and overrides on its node classes.</summary>
    public static JsonObject Inventory(Assembly mod, Type[] types)
    {
        JsonObject found = [];
        void Add(MethodBase m, string how)
        {
            string name = Name(m);
            if (found[name] == null) found[name] = how;
        }
        foreach (MethodBase original in Harmony.GetAllPatchedMethods())
        {
            Patches info = Harmony.GetPatchInfo(original);
            foreach (Patch p in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers).Concat(info.Transpilers))
                if (p.owner == "SlayMyStats") Add(p.PatchMethod, $"patch on {original.DeclaringType!.Name}.{original.Name}");
        }
        foreach (MethodBase m in AllMethods(types))
        {
            if (!Measurable(m, out _)) continue;
            List<KeyValuePair<OpCode, object>> il = PatchProcessor.ReadMethodBody(m).ToList();
            for (int i = 0; i < il.Count; i++)
            {
                if ((il[i].Key != OpCodes.Ldftn && il[i].Key != OpCodes.Ldvirtftn) || il[i].Value is not MethodBase target) continue;
                if (target.DeclaringType!.Assembly != mod) continue;
                MethodBase? sink = il.Skip(i + 1).Where(x => x.Key == OpCodes.Call || x.Key == OpCodes.Callvirt || x.Key == OpCodes.Newobj)
                    .Select(x => x.Value as MethodBase).FirstOrDefault(x => x != null && !typeof(Delegate).IsAssignableFrom(x.DeclaringType));
                string holder = sink?.DeclaringType?.Namespace ?? "";
                // Run at once by the callee, so it is part of the caller's cost and not a way in of its own.
                if (holder == "System.Linq" || holder == "System.Collections.Generic" || sink?.DeclaringType == typeof(Array)) continue;
                Add(target, sink == null ? $"delegate stored in {Name(m)}" : $"delegate given to {sink.DeclaringType!.Name}.{sink.Name} in {Name(m)}");
            }
        }
        foreach (Type t in types.Where(t => typeof(GodotObject).IsAssignableFrom(t)))
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (m.IsVirtual && m.GetBaseDefinition().DeclaringType!.Assembly != mod && m.Name.StartsWith('_')) Add(m, "Godot override");
        return found;
    }
}
