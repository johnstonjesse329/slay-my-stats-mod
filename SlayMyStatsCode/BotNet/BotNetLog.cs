using System.Text;
using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>One legal action of a screen, decoded: verb, what it points at (card, alternative, event option, potion slot) and its id.</summary>
public sealed record BotAction(string Verb, string Kind, string? Id, int Upgrade, int Ordinal);

/// <summary>
/// What the game thread captured of one screen: the encoded frame, the legal actions in the bot driver's order (the order of the logits), and
/// where in the run it was. Immutable; the worker never touches a game object.
/// </summary>
public sealed record BotSnapshot(long ScreenId, string Screen, int Revision, string RunSeed, int Floor, int Act, int Ascension, int Seats,
    string Character, string? EventId, byte[] Frame, IReadOnlyList<BotAction> Actions, double CaptureMs, DateTime Utc);

/// <summary>What the player did on a screen (card, Skip/Reroll, event option), noted when the game takes it.</summary>
public sealed record BotChoice(long ScreenId, int Revision, string Kind, string? Id, int Upgrade, int Ordinal, DateTime Utc);

/// <summary>The network's answer for one frame.</summary>
/// <summary><paramref name="History"/> = the six history slots (the last of the history input), exactly as fed to the network; null when the model has no history input.</summary>
public sealed record BotInference(float[] Logits, float Value, double TokenizeMs, double InferMs, short[]? History = null);

/// <summary>The JSON lines of botnet_log.jsonl (a local dev file, never uploaded): one per screen, one per choice, one per failure.</summary>
public static class BotNetLog
{
    private static void WriteAction(Utf8JsonWriter w, BotAction a)
    {
        w.WriteStartObject();
        w.WriteString("verb", a.Verb);
        w.WriteString("kind", a.Kind);
        w.WriteString("id", a.Id);
        w.WriteNumber("upgrade", a.Upgrade);
        w.WriteNumber("ordinal", a.Ordinal);
        w.WriteEndObject();
    }

    private static void WriteFloat(Utf8JsonWriter w, float f)
    {
        if (float.IsFinite(f)) w.WriteNumberValue(f);
        else w.WriteNullValue();
    }

    /// <summary>The first and second best logit of the legal actions: index of the best and the gap to the runner-up (null with one action).</summary>
    public static (int Pick, double? Gap) Pick(float[] logits, int nActions)
    {
        int n = Math.Min(nActions, logits.Length);
        if (n == 0) return (-1, null);
        int best = 0;
        for (int i = 1; i < n; i++)
            if (logits[i] > logits[best] || !float.IsFinite(logits[best])) best = i;
        double? gap = null;
        for (int i = 0; i < n; i++)
        {
            if (i == best || !float.IsFinite(logits[i])) continue;
            double d = (double)logits[best] - logits[i];
            if (gap == null || d < gap) gap = d;
        }
        return (best, gap);
    }

    public static string Screen(BotSnapshot s, BotInference inf, double queueWaitMs, long dropped, string modVersion, string manifestHash)
    {
        (int pick, double? gap) = Pick(inf.Logits, s.Actions.Count);
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "screen");
            w.WriteString("time", s.Utc.ToString("O"));
            w.WriteString("run_seed", s.RunSeed);
            w.WriteNumber("floor", s.Floor);
            w.WriteNumber("act", s.Act);
            w.WriteNumber("ascension", s.Ascension);
            w.WriteNumber("seats", s.Seats);
            w.WriteString("character", s.Character);
            w.WriteString("screen", s.Screen);
            w.WriteString("event_id", s.EventId);
            w.WriteNumber("screen_id", s.ScreenId);
            w.WriteNumber("revision", s.Revision);
            w.WriteNumber("frame_bytes", s.Frame.Length);
            w.WriteString("frame_b64", Convert.ToBase64String(s.Frame));
            w.WriteStartArray("actions");
            foreach (BotAction a in s.Actions) WriteAction(w, a);
            w.WriteEndArray();
            w.WriteStartArray("logits");
            for (int i = 0; i < s.Actions.Count && i < inf.Logits.Length; i++) WriteFloat(w, inf.Logits[i]);
            w.WriteEndArray();
            w.WriteNumber("value", inf.Value);
            if (inf.History is { } hist)
            {
                w.WriteStartArray("history");
                foreach (short h in hist) w.WriteNumberValue(h);
                w.WriteEndArray();
            }
            else w.WriteNull("history");
            w.WriteNumber("pick", pick);
            w.WritePropertyName("pick_action");
            if (pick >= 0) WriteAction(w, s.Actions[pick]);
            else w.WriteNullValue();
            if (gap is { } g) w.WriteNumber("gap_top2", g);
            else w.WriteNull("gap_top2");
            w.WriteNumber("capture_ms", s.CaptureMs);
            w.WriteNumber("tokenize_ms", inf.TokenizeMs);
            w.WriteNumber("inference_ms", inf.InferMs);
            w.WriteNumber("queue_wait_ms", queueWaitMs);
            w.WriteNumber("dropped_so_far", dropped);
            w.WriteString("mod_version", modVersion);
            w.WriteString("manifest_hash", manifestHash);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string Choice(BotChoice c, string modVersion, string manifestHash)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "choice");
            w.WriteString("time", c.Utc.ToString("O"));
            w.WriteNumber("screen_id", c.ScreenId);
            w.WriteNumber("revision", c.Revision);
            w.WriteString("kind", c.Kind);
            w.WriteString("id", c.Id);
            w.WriteNumber("upgrade", c.Upgrade);
            w.WriteNumber("ordinal", c.Ordinal);
            w.WriteString("mod_version", modVersion);
            w.WriteString("manifest_hash", manifestHash);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>A covered screen the bot was not asked about: why, and what caused it (the unknown ids, with the character).</summary>
    public static string Skip(long screenId, string kind, string reason, string detail, string modVersion)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "skip");
            w.WriteString("time", DateTime.UtcNow.ToString("O"));
            w.WriteNumber("screen_id", screenId);
            w.WriteString("kind", kind);
            w.WriteString("reason", reason);
            w.WriteString("detail", detail);
            w.WriteString("mod_version", modVersion);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Once per launch: every "category/name" of the running game the vocabulary lacks.</summary>
    public static string VocabMissing(IReadOnlyList<string> names, string modVersion)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "vocab_missing");
            w.WriteString("time", DateTime.UtcNow.ToString("O"));
            w.WriteNumber("count", names.Count);
            w.WriteStartArray("names");
            foreach (string n in names) w.WriteStringValue(n);
            w.WriteEndArray();
            w.WriteString("mod_version", modVersion);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string Error(long screenId, string what, string modVersion, string manifestHash)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "error");
            w.WriteString("time", DateTime.UtcNow.ToString("O"));
            w.WriteNumber("screen_id", screenId);
            w.WriteString("error", what);
            w.WriteString("mod_version", modVersion);
            w.WriteString("manifest_hash", manifestHash);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
