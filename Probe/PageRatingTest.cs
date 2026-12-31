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
            rows.Add(new
            {
                file, steam = parts[0], rating = Rate(run, demand, seat),
                // Read again as if no Fur Coat were held: a Fur Coat run that then agrees differs by that rule alone.
                noCoat = text.Contains(Ruler.FurCoat)
                    ? Rate(JsonSerializer.Deserialize<RunRecord>(text.Replace(Ruler.FurCoat, "RELIC.NONE"))!, demand, seat)
                    : null,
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
