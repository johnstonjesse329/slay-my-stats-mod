using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// What happens when an event-log hook throws, and the small always-on record of it that rides in every upload.
///
/// A hook failure costs at most the fight it happened in, never the run: the exception is caught, one "err" event
/// says what failed, the fight is marked incomplete, and recording goes on. A hook that marks a boundary (a fight,
/// side or turn start or end, an action start) is <i>structural</i>: events after a missing boundary can't be told
/// where they belong, so recording stops until the next fight starts. Any other failure skips just its own event.
/// Only a failure inside the recorder itself (<see cref="EventLog"/> appending or serializing) turns the log off
/// for the rest of the run, and that is reported here too.
///
/// Calls the game makes on cards that belong to nobody (a hover preview of an upgraded card, the card library)
/// are not gameplay: the hooks skip them and count them with <see cref="Preview"/>.
///
/// <see cref="Take"/> does not read the event log's entries and never throws, so the block uploads even when the
/// log is gone. No game types appear here, so a console project can link it.
/// </summary>
public static class LogHealth
{
    /// <summary>Schema of the <c>logHealth</c> object.</summary>
    public const int Version = 1;

    private const int MaxHooks = 30;
    private const int MaxIncomplete = 50;
    private const int MaxErrEventsPerHookFight = 3;
    private const int MessageMax = 300;
    private const int FirstMax = 160;
    private const string Other = "(other)";

    /// <summary>Where the first failure of each hook is reported; the mod points it at its log.</summary>
    public static Action<string> Log { get; set; } = _ => { };

    private sealed class HookFailure
    {
        public int N;
        public long FirstSeq, LastSeq;
        public int FirstFloor;
        public string First = "";
    }

    private static readonly SortedDictionary<string, HookFailure> Failures = new(StringComparer.Ordinal);
    private static readonly SortedDictionary<string, int> Ignored = new(StringComparer.Ordinal);
    private static readonly SortedSet<int> Incomplete = [];
    private static readonly Dictionary<(string Hook, int Fight), int> ErrEvents = [];
    private static bool _paused;
    private static bool _starting;
    private static int _skipped;
    private static int _fightsStarted;
    private static int _fightsEnded;
    private static int _lastFloor;
    private static string? _fatal;

    /// <summary>True from a structural failure until the next fight starts.</summary>
    public static bool Paused => _paused;

    public static int FailureCount
    {
        get { int n = 0; foreach (HookFailure f in Failures.Values) n += f.N; return n; }
    }

    public static int IgnoredCount
    {
        get { int n = 0; foreach (int c in Ignored.Values) n += c; return n; }
    }

    /// <summary>The fights marked incomplete.</summary>
    public static IReadOnlyCollection<int> IncompleteFights => Incomplete;

    /// <summary>The current fight is marked incomplete.</summary>
    public static bool CurrentFightIncomplete => Incomplete.Contains(Math.Max(EventLog.CurrentFight, 0));

    public static void Reset()
    {
        Failures.Clear();
        Ignored.Clear();
        Incomplete.Clear();
        ErrEvents.Clear();
        _paused = _starting = false;
        _skipped = _fightsStarted = _fightsEnded = _lastFloor = 0;
        _fatal = null;
    }

    /// <summary>True when a fight the player kept (not an attempt they quit and replayed) lost events, so a total
    /// read from the whole log would come out short.</summary>
    internal static bool AnyIncompleteExcept(HashSet<int> abandoned) => Incomplete.Any(f => !abandoned.Contains(f));

    // ---- running a hook -------------------------------------------------------

    /// <summary>Runs one hook body under the failure policy. <paramref name="hook"/> is the hook's stable name;
    /// <paramref name="resumes"/> marks the fight start, the one hook that lifts a pause.</summary>
    internal static void Run(Action body, string hook, bool structural, bool resumes = false)
    {
        if (resumes) _paused = false;
        else if (_paused)
        {
            _skipped++;
            return;
        }
        if (EventLog.Broken) return;
        long began = RunHealth.Enabled ? Stopwatch.GetTimestamp() : 0;
        try
        {
            body();
            if (RunHealth.Enabled) RunHealth.Hook(Stopwatch.GetTimestamp() - began);
        }
        catch (Exception e)
        {
            Failed(hook, e, structural);
        }
    }

    /// <summary>A failure a hook absorbed itself (one bad item inside a larger event): counted and flagged like any
    /// other, but the hook went on and no boundary was lost.</summary>
    internal static void Soft(string hook, Exception e) => Failed(hook, e, structural: false);

    /// <summary>The fight start's own work is under way: a failure now belongs to the fight about to begin.</summary>
    internal static void Starting(bool value) => _starting = value;

    private static void Failed(string hook, Exception e, bool structural)
    {
        try
        {
            long seq = EventLog.LastSeq;
            int fight = Math.Max(EventLog.CurrentFight, 0) + (_starting ? 1 : 0);
            _starting = false;
            string key = Failures.ContainsKey(hook) || Failures.Count < MaxHooks ? hook : Other;
            bool first = !Failures.TryGetValue(key, out HookFailure? f);
            if (first)
            {
                f = new HookFailure { FirstSeq = seq, FirstFloor = _lastFloor, First = Cut(Describe(e, withFrames: false), FirstMax) };
                Failures[key] = f;
            }
            f!.N++;
            f.LastSeq = seq;
            Incomplete.Add(fight);
            if (structural) _paused = true;
            if (first)
                Log($"Event log hook {hook} failed (first time this run; {(structural ? "recording stops until the next fight" : "that event is skipped")}): {e}");

            int errs = ErrEvents.GetValueOrDefault((hook, fight));
            if (errs < MaxErrEventsPerHookFight)
            {
                ErrEvents[(hook, fight)] = errs + 1;
                EventLog.Add("err", new JsonObject
                {
                    ["hook"] = hook,
                    ["type"] = e.GetType().Name,
                    ["msg"] = Cut(Describe(e, withFrames: true), MessageMax)
                });
            }
        }
        catch
        {
            // Reporting a failure must never become one.
        }
    }

    /// <summary>The exception type and message, then (with frames) the top three stack frames, on one line.</summary>
    internal static string Describe(Exception e, bool withFrames)
    {
        StringBuilder sb = new();
        sb.Append(e.GetType().Name).Append(": ").Append(e.Message);
        if (withFrames)
        {
            try
            {
                StackFrame[] frames = new StackTrace(e, false).GetFrames();
                int shown = 0;
                foreach (StackFrame frame in frames)
                {
                    System.Reflection.MethodBase? m = frame.GetMethod();
                    if (m == null) continue;
                    sb.Append(shown == 0 ? " @ " : " < ").Append(m.DeclaringType?.Name).Append('.').Append(m.Name);
                    if (++shown == 3) break;
                }
            }
            catch
            {
                // frames are a bonus
            }
        }
        foreach (char c in "\r\n\t") sb.Replace(c, ' ');
        return sb.ToString();
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    // ---- counts ------------------------------------------------------------------

    /// <summary>A call the game made on a card that belongs to nobody (a preview), skipped by <paramref name="hook"/>.</summary>
    internal static void Preview(string hook)
    {
        string key = Ignored.ContainsKey(hook) || Ignored.Count < MaxHooks ? hook : Other;
        Ignored[key] = Ignored.GetValueOrDefault(key) + 1;
    }

    internal static void FightStarted(int floor)
    {
        _fightsStarted++;
        _lastFloor = floor;
    }

    internal static void FightEnded() => _fightsEnded++;

    /// <summary>The recorder itself failed: the log is off for the rest of the run.</summary>
    internal static void Fatal(Exception e)
    {
        try
        {
            _fatal ??= Cut(Describe(e, withFrames: true), MessageMax);
            Log($"Event log recorder failed; the log is off for the rest of this run: {e}");
        }
        catch
        {
            // as above
        }
    }

    // ---- the upload's block --------------------------------------------------------

    /// <summary>The block, for the upload note and the checkpoint. Small (a few hundred bytes when healthy, a few
    /// KB at most) and never throws: a field that can't be read is left out.</summary>
    public static JsonObject Take()
    {
        JsonObject o = new() { ["v"] = Version };
        try
        {
            o["events"] = EventLog.Count;
            o["fightsStarted"] = _fightsStarted;
            o["fightsEnded"] = _fightsEnded;
            JsonArray incomplete = [];
            foreach (int f in Incomplete.Take(MaxIncomplete)) incomplete.Add(f);
            o["incompleteFights"] = incomplete;
            o["lastFloor"] = _lastFloor;
            JsonObject failures = [];
            foreach ((string hook, HookFailure f) in Failures)
            {
                failures[hook] = new JsonObject
                {
                    ["n"] = f.N, ["firstSeq"] = f.FirstSeq, ["lastSeq"] = f.LastSeq,
                    ["firstFloor"] = f.FirstFloor, ["first"] = f.First
                };
            }
            o["hookFailures"] = failures;
            JsonObject ignored = [];
            foreach ((string hook, int n) in Ignored) ignored[hook] = n;
            o["ignoredPreview"] = ignored;
            o["recorderFatal"] = _fatal;
            o["truncated"] = EventLog.Truncated;
            if (_skipped > 0) o["skippedWhilePaused"] = _skipped;
        }
        catch (Exception e)
        {
            o["error"] = Cut(e.GetType().Name, 60);
        }
        return o;
    }

    /// <summary>Takes back what an earlier session of the same run found. A block that doesn't parse is ignored.</summary>
    internal static void Restore(JsonObject? saved)
    {
        if (saved == null) return;
        try
        {
            if ((int?)saved["v"] != Version) return;
            _fightsStarted = (int?)saved["fightsStarted"] ?? 0;
            _fightsEnded = (int?)saved["fightsEnded"] ?? 0;
            _lastFloor = (int?)saved["lastFloor"] ?? 0;
            _skipped = (int?)saved["skippedWhilePaused"] ?? 0;
            _fatal = (string?)saved["recorderFatal"];
            if (saved["incompleteFights"] is JsonArray list)
                foreach (JsonNode? f in list) if ((int?)f is int i) Incomplete.Add(i);
            if (saved["hookFailures"] is JsonObject failures)
            {
                foreach ((string hook, JsonNode? node) in failures)
                {
                    if (node is not JsonObject n || Failures.Count >= MaxHooks) continue;
                    Failures[hook] = new HookFailure
                    {
                        N = (int?)n["n"] ?? 0, FirstSeq = (long?)n["firstSeq"] ?? 0, LastSeq = (long?)n["lastSeq"] ?? 0,
                        FirstFloor = (int?)n["firstFloor"] ?? 0, First = Cut((string?)n["first"] ?? "", FirstMax)
                    };
                }
            }
            if (saved["ignoredPreview"] is JsonObject ignored)
            {
                foreach ((string hook, JsonNode? n) in ignored)
                    if ((int?)n is int count && Ignored.Count < MaxHooks) Ignored[hook] = count;
            }
        }
        catch
        {
            // a damaged block is not worth losing the log over
        }
    }
}
