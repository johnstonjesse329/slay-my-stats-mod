using System.Diagnostics;
using System.Text.Json;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// "pagerate": every run file under a saves folder, rated by the mod's <see cref="Strength.Of"/> and by the site's run
/// page code on the same demand data (page_ratings.py runs the site's side and compares). No game.
/// </summary>
public static class PageRatingTest
{
    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static object Rate(RunRecord run, RulerData demand, int seat)
    {
        Strength? s = Strength.Of(run, demand, (run.Acts?.Count ?? 1) - 1, seat, over: true);
        return new
        {
            acts = (s?.All ?? []).Select(a => new { a.Act, a.Fights, a.Turns, a.WinTurns, a.Taken, a.WinTaken, a.Verdict }),
            run = s?.Run is { } r
                ? new { r.Totals.Turns, r.Totals.WinTurns, r.Totals.Taken, r.Totals.WinTaken, r.Verdict, r.Op }
                : null,
        };
    }

    public static int Run(string site, string demandFile, string saves, string[] show)
    {
        // The logs the page has on this machine: measured_runs.json beside the demand file, rows by run.
        string logs = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(demandFile))!, "measured_runs.json");
        using JsonDocument measured = JsonDocument.Parse(File.Exists(logs) ? File.ReadAllText(logs) : "{}");
        RulerData demand = JsonSerializer.Deserialize<RulerData>(File.ReadAllText(demandFile))!;
        List<object> rows = [];
        foreach (string file in Directory.EnumerateFiles(saves, "*.run", SearchOption.AllDirectories).Order())
        {
            string text = File.ReadAllText(file);
            RunRecord run = JsonSerializer.Deserialize<RunRecord>(text)!;
            // The seat of the profile the file is under, as the site picks the uploader's; 0 when it isn't listed.
            string[] parts = Path.GetRelativePath(saves, file).Split(Path.DirectorySeparatorChar);
            using JsonDocument raw = JsonDocument.Parse(text);
            int seat = raw.RootElement.TryGetProperty("players", out JsonElement players)
                ? Math.Max(0, players.EnumerateArray().ToList().FindIndex(p =>
                    p.TryGetProperty("id", out JsonElement id) && id.ToString() == parts[0]))
                : 0;
            Dictionary<int, int>? removed = measured.RootElement.TryGetProperty(Path.GetFileNameWithoutExtension(file), out JsonElement log)
                ? log.EnumerateArray().ToDictionary(r => r.GetProperty("floor").GetInt32(), r => r.GetProperty("removed").GetInt32())
                : null;
            run.Removed = removed;
            rows.Add(new
            {
                file, steam = parts[0], rating = Rate(run, demand, seat), logged = removed != null,
            });
        }

        string ratings = Path.GetTempFileName();
        try
        {
            File.WriteAllText(ratings, JsonSerializer.Serialize(rows, Camel));
            string? dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "page_ratings.py"))) dir = Path.GetDirectoryName(dir);
            if (dir == null) { Console.WriteLine("FAIL page_ratings.py not found"); return 1; }
            ProcessStartInfo start = new("python") { UseShellExecute = false };
            foreach (string a in (string[])[Path.Combine(dir, "page_ratings.py"), site, demandFile, ratings, .. show])
                start.ArgumentList.Add(a);
            using Process python = Process.Start(start)!;
            python.WaitForExit();
            return python.ExitCode;
        }
        finally
        {
            File.Delete(ratings);
        }
    }
}
