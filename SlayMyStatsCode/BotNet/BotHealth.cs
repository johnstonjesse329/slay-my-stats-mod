using System.Text;
using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// Makes a bot that is not running impossible to miss, and records where each suggestion came from. No game types, so the probe runs it.
/// Fixed log tags (grep them; tools/check_game_log.py reads them):
///   ERROR "SlayMyStats BOT DOWN &lt;CHARACTER&gt;: &lt;reason&gt;"   the bot is not running and the config did not turn it off (once per run)
///   INFO  "SlayMyStats BOT CONFIG bot_picks=on|off (&lt;kind&gt;) v=&lt;version&gt;"   at launch: how the switch was set and which build this is
///   ERROR "SlayMyStats BOT CONFIG PROBLEM bot_picks: &lt;what&gt;"   a config file the switch could not be read from (never an opt-out)
///   INFO  "SlayMyStats BOT OFF by &lt;file&gt; &lt;key&gt;"        the player's config turned it off
///   INFO  "SlayMyStats BOT SKIP &lt;reason&gt;"                   a run the bot never covers (co-op beyond 4 seats, modifiers, a non-standard mode, a character with no network)
///   INFO  "SlayMyStats BOT READY &lt;CHARACTER&gt; v=&lt;version&gt; manifest=&lt;12 hex&gt; seats=&lt;n&gt;"   the engine that answers picks is loaded
///   WARN  "SlayMyStats BOT FALLBACK &lt;screen&gt;: &lt;reason&gt; (&lt;what caused it&gt;) character=&lt;CHARACTER&gt;"  the first covered screen of a run that fell back to our rules, for any reason but an opt-out
/// Every covered screen's outcome is also one line of suggest_log.jsonl (always written; tiny; never uploaded).
/// </summary>
public static class BotHealth
{
    public const string SuggestFile = "suggest_log.jsonl";

    public static Action<string> Info { get; set; } = _ => { };
    public static Action<string> Warn { get; set; } = _ => { };
    public static Action<string> Error { get; set; } = _ => { };

    /// <summary>Appends one line (no newline) to suggest_log.jsonl; the probe swaps it.</summary>
    public static Action<string> AppendSuggest { get; set; } = line => ModFiles.AppendAllText(ModFiles.UserRoot + "/" + SuggestFile, line + "\n");

    /// <summary>The run's seed and total floor, or null when no run is up.</summary>
    public static Func<(string Seed, int Floor)?> RunContext { get; set; } = () => null;

    public static string ModVersion { get; set; } = "";

    /// <summary>The local character of the run (named in every fallback line); null outside a run.</summary>
    public static Func<string?> CharacterOf { get; set; } = () => null;

    /// <summary>How "bot_picks" was set (read once at launch).</summary>
    public static BotSwitch Switch { get; set; } = new(true, BotSwitchKind.Default, null, "bot_picks", null);

    private static readonly object Gate = new();
    private static readonly HashSet<string> Told = [];
    private static bool _fallbackTold, _writeFailTold;

    /// <summary>Which refusals are a legitimate "never covered" rather than a bot that should be up.</summary>
    public static bool IsLegitSkip(string reason) => reason is "skipped_coop" or "skipped_modifiers" or "skipped_gamemode" or "skipped_coop_untrained";

    /// <summary>A run starts (or is loaded): every once-per-run line may be said again.</summary>
    public static void BeginRun()
    {
        lock (Gate)
        {
            Told.Clear();
            _fallbackTold = false;
        }
    }

    private static bool First(string key)
    {
        lock (Gate) return Told.Add(key);
    }

    /// <summary>The player's config turned the bot off: INFO, never an error.</summary>
    public static void Off()
    {
        if (First("off")) Info($"SlayMyStats BOT OFF by {Switch.File ?? "config"} {Switch.Key}");
    }

    /// <summary>A run the bot is not meant to cover.</summary>
    public static void Skip(string reason)
    {
        if (First("skip:" + reason)) Info($"SlayMyStats BOT SKIP {reason}");
    }

    /// <summary>
    /// The bot is not running for <paramref name="character"/>. An explicit opt-out is INFO "BOT OFF"; anything else is the ERROR "BOT DOWN", once per run.
    /// <paramref name="reason"/> is plain words (the refusal's own message). Safe from any thread.
    /// </summary>
    public static void Down(string character, string reason)
    {
        if (Switch.Kind == BotSwitchKind.Off)
        {
            Off();
            return;
        }
        if (!First("down:" + character)) return;
        string extra = Switch.Problem != null ? $" (config: {Switch.Problem})" : "";
        Error($"SlayMyStats BOT DOWN {character}: {OneLine(reason)}{extra}");
    }

    public static void Ready(string character, string modVersion, string manifestHash, int seats) =>
        Info($"SlayMyStats BOT READY {character} v={modVersion} manifest={BotPicks.NetOf(manifestHash)} seats={seats}");

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ");

    /// <summary>One covered screen's outcome, as a suggest_log.jsonl line. <paramref name="source"/>: "bot" | "rules" | "none".</summary>
    public static string SuggestLine(DateTime utc, string runSeed, int floor, string screen, string source, string? reason, string? pick, string modVersion, bool shown = true, string? detail = null, string? unk = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("type", "suggest");
            w.WriteString("time", utc.ToString("O"));
            w.WriteString("run_seed", runSeed);
            w.WriteNumber("floor", floor);
            w.WriteString("screen", screen);
            w.WriteString("source", source);
            w.WriteString("reason", reason);
            w.WriteString("pick", pick);
            w.WriteString("mod_version", modVersion);
            if (detail != null) w.WriteString("detail", detail); // what caused the reason (the unknown ids, the error), written only when known
            if (unk != null) w.WriteString("unk", unk); // label names the vocabulary lacked (encoded as UNK, the bot still ran)
            if (!shown) w.WriteBoolean("shown", false); // the pick was made but no box or highlight was shown (written only then)
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Records where the screen's suggestion came from. Never throws: a failed write is logged once and the game carries on.</summary>
    public static void Suggest(string screen, string source, string? reason, string? pick, bool shown = true, string? detail = null, string? unk = null)
    {
        try
        {
            // A covered screen that fell back to our rules for any reason but an opt-out: said once per run, where it can't be missed.
            if (source != "bot" && reason != null && reason is not ("opt_out" or "stale") && !IsLegitSkip(reason))
            {
                bool say;
                lock (Gate)
                {
                    say = !_fallbackTold;
                    _fallbackTold = true;
                }
                if (say) Warn($"SlayMyStats BOT FALLBACK {screen}: {OneLine(reason)}{(detail != null ? " (" + OneLine(detail) + ")" : "")}{(CharacterOf() is { } ch ? " character=" + ch : "")}");
            }
            (string Seed, int Floor)? ctx = RunContext();
            AppendSuggest(SuggestLine(DateTime.UtcNow, ctx?.Seed ?? "", ctx?.Floor ?? 0, screen, source, reason, pick, ModVersion, shown, detail, unk));
        }
        catch (Exception e)
        {
            bool say;
            lock (Gate)
            {
                say = !_writeFailTold;
                _writeFailTold = true;
            }
            if (say)
                try { Error($"SlayMyStats suggest_log write failed: {e.GetType().Name}: {e.Message}"); } catch { /* nothing more to do */ }
        }
    }
}
