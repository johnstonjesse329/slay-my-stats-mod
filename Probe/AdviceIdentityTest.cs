using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Guard: the advice code and rules must not change without a new advice rev and fingerprint
/// (<see cref="AdviceIdentity"/>). Run as <c>SlayMyStatsProbe adviceid</c>.</summary>
public static class AdviceIdentityTest
{
    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        string? root = Root();
        Check("repository root found", root != null);
        if (root == null) return 1;

        string now = AdviceIdentity.Compute(root, out List<string> missing);
        Check("every fingerprinted file exists" + (missing.Count == 0 ? "" : " (missing: " + string.Join(", ", missing) + ")"), missing.Count == 0);

        var h = AdviceIdentity.History;
        Check("history: not empty, revs rise, fingerprints are all different",
            h.Count > 0 && h.Zip(h.Skip(1)).All(p => p.Second.Rev > p.First.Rev) && h.Select(x => x.Build).Distinct().Count() == h.Count);
        Check($"the built-in advice file's rev ({AdviceIdentity.Rev}) is the newest history rev ({h[^1].Rev}): a new rev needs a new fingerprint, and the other way round",
            AdviceIdentity.Rev == h[^1].Rev);
        bool same = missing.Count == 0 && now == h[^1].Build;
        Check(same ? $"advice code unchanged since rev {h[^1].Rev} (fingerprint {now})"
                : $"advice code changed: bump the advice rev and update the fingerprint with a new History line (recorded {h[^1].Build}, now {now})", same);

        string commit = BuildCommit.Value;
        Check($"build commit has a known shape ({commit})", commit == "unknown" || System.Text.RegularExpressions.Regex.IsMatch(commit, "^[0-9a-f]{12}(\\-dirty)?$"));
        if (commit == "unknown" || commit.EndsWith("-dirty")) Console.WriteLine($"note build commit is {commit}: build from a committed, clean tree (-p:RequireCleanCommit=true) for an installed or uploaded build");

        Console.WriteLine(ok ? "advice identity: all passed" : "advice identity: FAILED");
        return ok ? 0 : 1;
    }

    private static string? Root()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (DirectoryInfo? d = new(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "SlayMyStats.csproj")) && Directory.Exists(Path.Combine(d.FullName, "Probe"))) return d.FullName;
        return null;
    }
}
