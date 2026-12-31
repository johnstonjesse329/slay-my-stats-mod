using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

// usage: PerfTargets <built SlayMyStats.dll> <game data folder>
// Exit 0: every counter target names a method, and the copy counter counted the synergy table copies made here.
string mod = Path.GetFullPath(args[0]), data = args[1];
AssemblyLoadContext.Default.Resolving += (context, name) =>
    new[] { data, Path.GetDirectoryName(mod)! }.Select(d => Path.Combine(d, name.Name + ".dll")).Where(File.Exists)
        .Select(context.LoadFromAssemblyPath).FirstOrDefault();
return Targets.Check(AssemblyLoadContext.Default.LoadFromAssemblyPath(mod));

internal static class Targets
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Check(Assembly mod)
    {
        int bad = 0;
        foreach (var (cat, target, methods) in SmsPerf.Profiler.CounterTargets(mod))
        {
            Console.WriteLine($"{SmsPerf.Profiler.Cats[cat]} {methods.Count} {target}");
            if (methods.Count == 0) bad++;
        }
        var harmony = new HarmonyLib.Harmony("PerfTargets");
        SmsPerf.Profiler.Patch(harmony, [typeof(Targets).GetMethod(nameof(Copies))!]);
        SmsPerf.Profiler.PatchCounters(harmony, mod, "copy");
        Copies();
        var entry = SmsPerf.Profiler.Snapshot().Entries.SingleOrDefault();
        long counted = entry?["ops"]?["copy"]?["total"]?.GetValue<long>() ?? 0;
        foreach (string failure in SmsPerf.Profiler.PatchFailures) Console.WriteLine(failure);
        Console.WriteLine($"copy counter patched {SmsPerf.Profiler.Counted["copy"]}, counted {counted} of 2 table copies");
        return bad == 0 && counted == 2 && SmsPerf.Profiler.PatchFailures.Count == 0 ? 0 : 1;
    }

    /// <summary>Two copies of a synergy table (one through its base type) and one of an object that is not one.</summary>
    public static void Copies()
    {
        JsonObject table = (JsonObject)JsonNode.Parse("""{"synergy":{"cards":{"a":[1]}}}""")!;
        table.DeepClone();
        ((JsonNode)table).DeepClone();
        new JsonObject { ["other"] = new JsonObject() }.DeepClone();
    }
}
