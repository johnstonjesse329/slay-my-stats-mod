using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The record, per modded profile, that it has been seeded from the standard profile (see <see cref="CarryMerge"/>), kept
/// in the mod's storage next to the backups: <c>carry/seeded-profileN.json</c>. A seed copies counts and totals, so it
/// must never happen twice. The marker carries the profile file's own unique_id: when the game starts a profile over (a
/// new progress file has a new id) the old marker no longer applies and the new, empty profile can be seeded.
/// </summary>
public static class CarrySeeded
{
    public static string PathFor(int profile) => $"{ModFiles.UserRoot}/carry/seeded-profile{profile}.json";

    /// <summary>Whether this profile file (identified by its unique_id) has been seeded.</summary>
    public static bool IsSeeded(int profile, string uniqueId)
    {
        string path = PathFor(profile);
        try
        {
            if (!ModFiles.Exists(path)) return false;
            return JsonNode.Parse(ModFiles.ReadAllText(path))?["unique_id"]?.GetValue<string>() == uniqueId;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            // An unreadable marker is not a reason to seed again: a seed over a played profile is the harm this guards against.
            return true;
        }
    }

    public static void Mark(int profile, string uniqueId, string from)
    {
        var node = new JsonObject
        {
            ["profile"] = profile,
            ["unique_id"] = uniqueId,
            ["seeded_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            ["from"] = from,
        };
        ModFiles.WriteAllText(PathFor(profile), node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
