using System.Text.Json;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// What the site says about an upload once it has processed it: the small result file the site's own upload page
/// polls (<c>/users/_uploads/&lt;uploadId&gt;.json.gz</c>), turned into the one line the mod logs. Pure text in, text
/// out, so it can be tested without the network (the probe's "uploadresult"). No Godot or game code.
/// </summary>
public static class UploadResult
{
    /// <summary>The line to log for an upload, from the result file's JSON text; null or unreadable text gives the
    /// "no result" line.</summary>
    public static string Describe(string? json, string uploadId)
    {
        try
        {
            if (json != null && JsonNode.Parse(json) is JsonObject result)
            {
                string? status = result["status"]?.GetValue<string>();
                if (status != null && status != "done")
                {
                    // Draft wording (not yet approved): the site says it could not process the upload.
                    string? code = result["code"]?.ToString();
                    return $"Site couldn't process upload {uploadId}: {code ?? status}.";
                }

                if (result["added"] != null)
                {
                    int added = Count(result, "added");
                    int duplicates = Count(result, "duplicates");
                    int rejected = Count(result, "rejected");
                    int held = Count(result, "held");

                    string line = $"Site added {added} run(s).";
                    if (duplicates > 0) line += $" {duplicates} already there.";
                    if (rejected > 0)
                    {
                        line += $" Site rejected {rejected} run(s)";
                        if (result["rejectedWhy"] is JsonArray why && why.Count > 0)
                            line += " because of: " + string.Join(", ", why.Select(w => w?.ToString()));
                        line += ".";
                    }
                    if (held > 0) line += $" {held} held.";
                    return line;
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            // unreadable: falls through to the "no result" line
        }

        return NoResult(uploadId);
    }

    /// <summary>The player's slug in the result file's JSON text, or null.</summary>
    public static string? SlugOf(string? json)
    {
        try
        {
            return json == null ? null : RunLink.SlugOf(JsonNode.Parse(json));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The counts in a result file as a note for whoever watches the upload (<see cref="UploadNote"/>), or
    /// null when the text isn't a result. A status other than "done" is a failure of the whole batch. Counts are
    /// the batch's, never one run's.</summary>
    public static UploadNote? Note(string? json, IReadOnlyList<long> starts)
    {
        try
        {
            if (json == null || JsonNode.Parse(json) is not JsonObject result) return null;
            string? status = result["status"]?.GetValue<string>();
            if (status != null && status != "done") return new UploadNote(UploadNoteKind.Result, starts, Failed: true);
            if (result["added"] == null) return null;
            return new UploadNote(UploadNoteKind.Result, starts, Added: Count(result, "added"),
                Duplicates: Count(result, "duplicates"), Rejected: Count(result, "rejected"), Held: Count(result, "held"));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    public static string NoResult(string uploadId) => $"No result from the site for upload {uploadId}.";

    private static int Count(JsonObject result, string key) =>
        result[key] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
}
