using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run-end screen's link to the player's own run page on slay-my-stats.com: what it says, where it goes and
/// when it shows. Pure logic with no Godot or game code, so the probe tests it ("runlink"). The page address is
/// built from the profile's slug (the site's name for the player, handed back by the site's own upload answers)
/// and the run's start time; a Steam ID is never part of it. The click itself goes through
/// <c>ModHelper.OpenLink</c> (see <see cref="RunLinkPatch"/>).
/// </summary>
public static class RunLink
{
    /// <summary>The exact line shown on the run-end screen.</summary>
    public const string Text = "See this run on slay-my-stats.com";

    public const string Site = "https://slay-my-stats.com";

    /// <summary>Whether this game process may upload runs: not when it was started with "--headless" (the extra
    /// player of a Couch Co-op game, which runs on a copy of the host's profile and Steam ID). With no uploaders
    /// the run-end link follows, since it only shows for the prod uploader.</summary>
    public static bool UploadsAllowedFor(IEnumerable<string> commandLineArgs) =>
        !commandLineArgs.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether <paramref name="slug"/> has the shape the site gives: lowercase letters and digits, with a
    /// dash only for the "-2" style suffix.</summary>
    public static bool IsSlug(string? slug)
    {
        if (string.IsNullOrEmpty(slug) || slug.Length > 64) return false;
        foreach (char c in slug)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return false;
        return slug[0] != '-' && slug[^1] != '-';
    }

    /// <summary>The run's page, or null when the slug isn't one the site could have given.</summary>
    public static string? Url(string? slug, long start) =>
        IsSlug(slug) && start > 0 ? $"{Site}/u/{slug}#detail/{start}" : null;

    /// <summary>Whether the line shows: uploads are on for this run (config on and its profile listed) and the
    /// player's slug is known. A run still uploading is fine: its page fills in once the site has it.</summary>
    public static bool ShouldShow(bool uploadsOn, string? slug) => uploadsOn && IsSlug(slug);

    /// <summary>The slug in a site answer (the upload authorisation, the runs list or an upload's result file), or null.</summary>
    public static string? SlugOf(JsonNode? answer)
    {
        try
        {
            return answer is JsonObject o && o["slug"] is JsonValue v && v.TryGetValue(out string? s) && IsSlug(s) ? s : null;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}
