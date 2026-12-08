using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One data source the mod chose: what it is, where it came from, and its version or content id.</summary>
public sealed record SourceNote(string What, string Source, string Id);

/// <summary>
/// The one place every "which copy of this data do I use" choice is written down: the snapshot (downloaded or
/// shipped), the advice file (named by the pack, an older cached one, or the built-in one), the synergy table
/// (cached or bundled) and the pick model. Each call replaces the earlier note for the same thing. No Godot or game
/// code.
/// </summary>
public static class Fallbacks
{
    private static readonly object Gate = new();
    private static readonly List<SourceNote> Notes = [];

    public static void Record(string what, string source, string id)
    {
        lock (Gate)
        {
            Notes.RemoveAll(n => n.What == what);
            Notes.Add(new SourceNote(what, source, id));
        }
    }

    /// <summary>What was chosen so far, in the order first recorded.</summary>
    public static IReadOnlyList<SourceNote> All
    {
        get { lock (Gate) return Notes.ToList(); }
    }

    public static void Reset()
    {
        lock (Gate) Notes.Clear();
    }
}

/// <summary>What the mod knows about the stats snapshot it is using, after the last load or update attempt.</summary>
/// <param name="Source">"downloaded", "shipped" or "none".</param>
/// <param name="Built">The pack's build time (unix seconds); null with no snapshot.</param>
/// <param name="ContentId">First 10 hex digits of the SHA-256 of the pack file's bytes; empty with none.</param>
/// <param name="LastUpdate">"none" (no attempt yet, nothing recorded), "ok" or "failed".</param>
/// <param name="Kind">Why the last update failed: "offline", "http", "bad-data", "override"; "none" when it didn't.</param>
/// <param name="Override">The host of a non-default stats address, or null.</param>
/// <param name="Healed">What was renamed aside as unreadable ("pack", "advice", "synergy").</param>
/// <param name="At">When this was worked out (unix seconds).</param>
public sealed record SnapshotRecord(
    string Source, long? Built, string ContentId, string? Etag, string LastUpdate, string Kind, int Status,
    string Error, int Failures, string? Override, IReadOnlyList<string> Healed, long At);

/// <summary>
/// Is the snapshot good enough to trust? Not when it is older than <see cref="StaleDays"/>, when the last update
/// failed, when its build time is missing or from the future, or when there is none. See docs/snapshot-health.md.
/// No Godot or game code.
/// </summary>
public static class SnapshotHealth
{
    public const int StaleDays = 2;
    public const int ClockAllowanceDays = 1;
    public const string DefaultStatsUrl = "https://slay-my-stats.com/mod/v1/pack.json.gz";

    /// <summary>Draft second line (not approved): off until the owner says so, then shown under the first.</summary>
    public static bool ShowRetryLine { get; set; }

    public const string RetryLine = "The mod will try again by itself. Ratings may differ from the site until then.";

    /// <summary>Whether this is the built-in stats address (scheme, host, port and path).</summary>
    public static bool IsDefault(Uri url) =>
        Uri.Compare(url, new Uri(DefaultStatsUrl), UriComponents.SchemeAndServer | UriComponents.Path,
            UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    public static SnapshotRecord? Latest { get; set; }

    private static (SnapshotRecord? Record, IReadOnlyList<SourceNote> Notes)? _pinned;

    /// <summary>The build date shown to players, or null if the pack has no usable one.</summary>
    public static string? DateText(SnapshotRecord r) =>
        UsableBuilt(r) is { } built ? DateTimeOffset.FromUnixTimeSeconds(built).ToString("yyyy-MM-dd") : null;

    private static long? UsableBuilt(SnapshotRecord r) =>
        r.Built is > 0 and var b && b <= r.At + ClockAllowanceDays * 86400L ? b : null;

    public static double? AgeDays(SnapshotRecord r) => r.Built is > 0 and var b ? (r.At - b) / 86400.0 : null;

    /// <summary>Why the snapshot can't be trusted, in one word; null when it can.</summary>
    public static string? Reason(SnapshotRecord r)
    {
        if (r.Source == "none") return "none";
        if (r.Built is not > 0) return "no-build-time";
        if (r.Built > r.At + ClockAllowanceDays * 86400L) return "future-build-time";
        if (AgeDays(r) > StaleDays) return "stale";
        if (r.LastUpdate == "failed") return "update-failed";
        return null;
    }

    public static bool Unhealthy(SnapshotRecord r) => Reason(r) != null;

    /// <summary>The approved warning, or null when the snapshot is healthy or has no usable date. With
    /// <see cref="ShowRetryLine"/> on, the draft second line follows it.</summary>
    public static string? Warning(SnapshotRecord? r)
    {
        if (r == null || !Unhealthy(r) || DateText(r) is not { } date) return null;
        string first = $"Stats are from {date}: update failed";
        return ShowRetryLine ? $"{first}\n{RetryLine}" : first;
    }

    /// <summary>The one error line for an unhealthy snapshot.</summary>
    public static string LogLine(SnapshotRecord r) =>
        $"Stats: SNAPSHOT NOT TRUSTED ({Reason(r)}): {r.Source} snapshot " +
        $"{(r.Built is > 0 ? "built " + DateTimeOffset.FromUnixTimeSeconds(r.Built.Value).ToString("yyyy-MM-dd") : "with no usable build time")}, " +
        $"last update {r.LastUpdate}{(r.Kind != "none" ? $" ({r.Kind})" : "")}, {r.Failures} failed in a row" +
        $"{(r.Override != null ? $", address overridden to {r.Override}" : "")}.";

    /// <summary>The run's copy of the record, as it stands now (the run keeps what it started with).</summary>
    public static void PinForRun() => _pinned = (Latest, Fallbacks.All);

    /// <summary>The run's <c>health</c> object, <c>{"snapshot": {...}}</c>, for the upload note
    /// <c>slay_my_stats_mod.health</c>; null when nothing is known. Well under 1 KB.</summary>
    public static JsonObject? RunJson()
    {
        (SnapshotRecord? record, IReadOnlyList<SourceNote> notes) = _pinned ?? (Latest, Fallbacks.All);
        return record == null ? null : Json(record, notes);
    }

    public static JsonObject Json(SnapshotRecord r, IReadOnlyList<SourceNote> notes)
    {
        JsonArray sources = [];
        foreach (SourceNote n in notes)
            sources.Add(new JsonObject { ["w"] = n.What, ["s"] = n.Source, ["v"] = Cut(n.Id, 40) });
        JsonObject snapshot = new()
        {
            ["source"] = r.Source,
            ["built"] = r.Built,
            ["id"] = r.ContentId == "" ? null : r.ContentId,
            ["etag"] = Cut(r.Etag, 40),
            ["ageDays"] = AgeDays(r) is { } age ? Math.Round(age, 1) : null,
            ["healthy"] = !Unhealthy(r),
            ["why"] = Reason(r),
            ["lastUpdate"] = r.LastUpdate,
            ["failed"] = r.LastUpdate == "failed",
            ["kind"] = r.Kind,
            ["status"] = r.Status,
            ["error"] = Cut(r.Error, 60),
            ["failures"] = r.Failures,
            ["healed"] = new JsonArray(r.Healed.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray()),
            ["sources"] = sources
        };
        if (r.Override != null) snapshot["override"] = r.Override;     // only when a non-default address is set
        return new JsonObject { ["snapshot"] = snapshot };
    }

    private static string? Cut(string? text, int max) =>
        text == null ? null : text.Length <= max ? text : text[..max];
}
