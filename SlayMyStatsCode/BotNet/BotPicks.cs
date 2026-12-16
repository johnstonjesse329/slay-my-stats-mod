using System.Diagnostics;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>The bot's chosen legal action, by identity (never a raw network index). Kind: "card" | "skip" | "alt" | "event_option" | "map_node" |
/// "rest_option" | "reward" | "treasure" | "shop_entry" | "card_select" | "confirm". Id: the model id (CARD.X, RELIC.X, an option's text key, "x_y" for a
/// map node). Slot: which occurrence / index on screen; duplicates differ by slot.</summary>
public sealed record BotPickAction(string Kind, string Id, int Slot);

/// <summary>The worker's answer for one request (the screen's id): the pick, or why there is none ("failed", "skipped_&lt;reason&gt;").</summary>
public sealed record BotAnswer(long RequestId, int Revision, BotPickAction? Pick, string? Reason, string Net);

public enum BotPickState
{
    /// <summary>Waiting for the bot (at most <see cref="BotPicks.MaxWaitMs"/>).</summary>
    Pending,
    /// <summary>The bot's answer arrived in time on the same screen: it is the shown call.</summary>
    Bot,
    /// <summary>Ours is the shown call; <see cref="BotPickSlot.Reason"/> says why.</summary>
    Ours,
    /// <summary>The player chose before the answer came: ours is recorded, the bot's is never recorded.</summary>
    Closed,
    /// <summary>The screen was replaced (a reroll) before any answer: nothing is recorded for this one.</summary>
    Dropped,
}

/// <summary>One covered screen's wait for the bot. Game thread only.</summary>
public sealed class BotPickSlot
{
    private readonly List<Action<BotPickSlot>> _waiters = [];

    internal BotPickSlot(object screen, string kind, long id, int revision, double openedMs, Func<bool>? alive)
    {
        Screen = screen;
        Kind = kind;
        Id = id;
        Revision = revision;
        OpenedMs = openedMs;
        Alive = alive;
    }

    public object Screen { get; }
    public string Kind { get; }
    public long Id { get; }
    public int Revision { get; }
    public double OpenedMs { get; }
    internal Func<bool>? Alive { get; }
    public BotPickState State { get; internal set; } = BotPickState.Pending;
    public BotPickAction? Pick { get; internal set; }

    /// <summary>True when a request went (or was meant to go) to the bot for this prompt; false when the bot was never asked (<see cref="Reason"/> says why).</summary>
    public bool Asked { get; internal set; }

    /// <summary>When the bot is not the shown call: "late", "failed", "alt" or "skipped_&lt;reason&gt;"; null when it is.</summary>
    public string? Reason { get; internal set; }

    /// <summary>What caused <see cref="Reason"/>, when known (the unknown ids, the error); logged beside it, never counted.</summary>
    public string? Detail { get; internal set; }

    /// <summary>Label names (enum values, text keys) the vocabulary lacked on this screen; the bot ran anyway. Noted on the suggest line as "unk".</summary>
    public string? Unk { get; internal set; }

    public string Net { get; internal set; } = "";

    /// <summary>Open-to-answer milliseconds on the game thread's clock (the bot's "ms" in the help log).</summary>
    public double Ms { get; internal set; }

    public bool Final => State != BotPickState.Pending;
    internal bool Settled { get; set; }

    /// <summary>Runs <paramref name="then"/> now when the wait is over, else when it ends (an answer, the timeout or the player's choice). Never for a dropped screen.</summary>
    public void WhenResolved(Action<BotPickSlot> then)
    {
        if (State == BotPickState.Dropped) return;
        if (Final) then(this);
        else _waiters.Add(then);
    }

    internal void Fire()
    {
        List<Action<BotPickSlot>> run = [.. _waiters];
        _waiters.Clear();
        foreach (Action<BotPickSlot> w in run) w(this);
    }

    internal void Forget() => _waiters.Clear();
}

/// <summary>
/// The game-thread side of the bot's picks, with no game or Godot types so the probe runs it: a covered screen opens a slot; the worker's answer
/// arrives by <see cref="Deliver"/> and is shown only if the slot is still the screen's current one, unchosen and in time (same screen,
/// same revision, nothing chosen yet); after <see cref="MaxWaitMs"/>, a failure, a skip or a choice first, ours stands. Our call is never drawn first and
/// swapped. Also counts one outcome per covered screen (the upload's "bot_health").
/// </summary>
public static class BotPicks
{
    /// <summary>How long a covered screen waits for the bot before ours is shown.</summary>
    public const double MaxWaitMs = 1500;

    /// <summary>The "bot_picks" switch: the service runs and covered screens wait for it. Off, nothing is covered and nothing is counted.</summary>
    public static bool Enabled { get; set; }

    /// <summary>The clock in ms; the probe swaps in a fake one.</summary>
    public static Func<double> Clock { get; set; } = () => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private static readonly Dictionary<object, BotPickSlot> Current = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<long, BotPickSlot> ById = [];
    private static readonly List<BotPickSlot> Pending = [];
    private static readonly object Gate = new();

    private static long _covered, _botShown, _none, _uncoveredOurs;
    private static readonly SortedDictionary<string, long> Ours = new(StringComparer.Ordinal);

    /// <summary>One screen kind's counts: every prompt that shows a suggestion has exactly one record here (covered: asked or never asked, and its outcome; or uncovered: ours shown, or nothing).</summary>
    private sealed class KindCount
    {
        public long Covered, Asked, BotShown, OursShown, None, NeverAsked, UncoveredOurs, UncoveredNone;
        public readonly SortedDictionary<string, long> Reasons = new(StringComparer.Ordinal);
    }

    private static readonly SortedDictionary<string, KindCount> Kinds = new(StringComparer.Ordinal);
    private static readonly SortedDictionary<string, long> NeverAsked = new(StringComparer.Ordinal);

    private static KindCount K(string kind)
    {
        string key = SafeKey(kind);
        if (!Kinds.TryGetValue(key, out KindCount? k)) Kinds[key] = k = new KindCount();
        return k;
    }

    public static void Reset()
    {
        lock (Gate)
        {
            Current.Clear();
            ById.Clear();
            Pending.Clear();
            _covered = _botShown = _none = _uncoveredOurs = 0;
            Ours.Clear();
            Kinds.Clear();
            NeverAsked.Clear();
        }
    }

    /// <summary>A covered screen opens (or rerolls: the same screen object with a new revision) and waits for the bot.</summary>
    public static BotPickSlot Open(object screen, string kind, long id, int revision, Func<bool>? alive = null)
    {
        lock (Gate)
        {
            Supersede(screen);
            var slot = new BotPickSlot(screen, kind, id, revision, Clock(), alive) { Asked = true };
            Current[screen] = slot;
            ById[id] = slot;
            Pending.Add(slot);
            _covered++;
            K(kind).Covered++;
            K(kind).Asked++;
            return slot;
        }
    }

    private static readonly HashSet<string> UnkTold = [];

    /// <summary>Splits the unknown names of a frame ("category/name"): a model's (card, relic ...) go to <paramref name="unknownIds"/> (the screen falls back); a label's
    /// (enum:*, var_name ...) to <paramref name="unk"/> (the bot runs; said once per launch per name).</summary>
    public static void ClassifyUnknown(IReadOnlyList<string> seen, out string? unknownIds, out string? unk)
    {
        List<string> models = seen.Where(x => SlayMyStats.BotNet.Obs.VocabAudit.IsModelCategory(x[..x.IndexOf('/')])).ToList();
        List<string> labels = seen.Except(models).ToList();
        unknownIds = models.Count > 0 ? string.Join(",", models) : null;
        unk = labels.Count > 0 ? string.Join(",", labels) : null;
        lock (Gate)
            foreach (string name in labels)
                if (UnkTold.Add(name)) BotHealth.Warn($"SlayMyStats BOT VOCAB UNK {name}");
    }

    /// <summary>Opens the wait for the bot, or (an unknown model) skips with skipped_unknown_id. Returns null when the bot was asked, else the skip's detail naming the ids and character.</summary>
    public static string? OpenOrSkipUnknown(object screen, string kind, long id, int revision, string? unknownIds, string? unk, Func<bool>? alive)
    {
        if (unknownIds != null)
        {
            string detail = $"unknown ids {unknownIds}; character {BotHealth.CharacterOf() ?? "?"}";
            Skip(screen, kind, "skipped_unknown_id", revision, detail);
            return detail;
        }
        Open(screen, kind, id, revision, alive).Unk = unk;
        return null;
    }

    /// <summary>A covered screen the bot will not answer (co-op, modifiers, no network, an id its vocabulary lacks...): ours shows, with the reason counted.</summary>
    public static BotPickSlot Skip(object screen, string kind, string reason, int revision = 0, string? detail = null)
    {
        lock (Gate)
        {
            Supersede(screen);
            var slot = new BotPickSlot(screen, kind, 0, revision, Clock(), null) { State = BotPickState.Ours, Reason = reason, Detail = detail, Settled = false, Asked = false };
            Current[screen] = slot;
            _covered++;
            K(kind).Covered++;
            return slot;
        }
    }

    private static void Supersede(object screen)
    {
        if (!Current.TryGetValue(screen, out BotPickSlot? old)) return;
        Current.Remove(screen);
        if (old.State != BotPickState.Pending) return;
        old.State = BotPickState.Dropped;
        old.Forget();
        Pending.Remove(old);
        ById.Remove(old.Id);
        Count(old, false);
    }

    /// <summary>The slot of the screen's latest open, or null when the screen is not covered (or the player chose on it already).</summary>
    public static BotPickSlot? For(object screen)
    {
        lock (Gate) return Current.TryGetValue(screen, out BotPickSlot? s) && s.State != BotPickState.Closed && s.State != BotPickState.Dropped ? s : null;
    }

    /// <summary>Whether a screen opened for travel (the map, opened from a shop, rest or treasure room that had enabled travel while it was hidden) asks the bot afresh:
    /// when it has no ask, or its last one ended without being shown and recorded; an ask still waiting, or already shown and recorded, stands.</summary>
    public static bool AskAgainOnOpen(BotPickSlot? last) => last == null || (last.State != BotPickState.Pending && !last.Settled);

    /// <summary>The slot is the screen's current one, was not chosen on, and its screen is still there: a call may be drawn for it.</summary>
    public static bool IsLive(BotPickSlot slot)
    {
        lock (Gate)
            return Current.TryGetValue(slot.Screen, out BotPickSlot? s) && ReferenceEquals(s, slot) && slot.State is BotPickState.Bot or BotPickState.Ours
                   && (slot.Alive?.Invoke() ?? true);
    }

    /// <summary>The worker's answer, on the game thread. Dropped unless it is for the screen's current slot, same revision, still waiting.</summary>
    public static void Deliver(BotAnswer answer)
    {
        BotPickSlot? slot;
        lock (Gate)
        {
            if (!ById.TryGetValue(answer.RequestId, out slot)) return;
            if (slot.State != BotPickState.Pending || slot.Revision != answer.Revision) return;
            if (!Current.TryGetValue(slot.Screen, out BotPickSlot? cur) || !ReferenceEquals(cur, slot)) return;
            if (!(slot.Alive?.Invoke() ?? true))
            {
                Finish(slot, BotPickState.Dropped, null);
                return;
            }
            slot.Ms = Clock() - slot.OpenedMs;
            slot.Net = answer.Net;
            if (slot.Ms > MaxWaitMs) Finish(slot, BotPickState.Ours, "late");
            else if (answer.Pick == null) Finish(slot, BotPickState.Ours, answer.Reason ?? "failed");
            else
            {
                slot.Pick = answer.Pick;
                Finish(slot, BotPickState.Bot, null);
            }
        }
        if (slot.State != BotPickState.Dropped) slot.Fire();
    }

    /// <summary>Ends the wait of every slot that has run out its time: ours stands, counted "late". Called by a timer on the game thread.</summary>
    public static void Tick()
    {
        List<BotPickSlot> fire = [];
        lock (Gate)
        {
            double now = Clock();
            foreach (BotPickSlot s in Pending.Where(s => now - s.OpenedMs >= MaxWaitMs).ToList())
            {
                s.Ms = now - s.OpenedMs;
                Finish(s, BotPickState.Ours, "late");
                fire.Add(s);
            }
        }
        foreach (BotPickSlot s in fire) s.Fire();
    }

    /// <summary>The player chose on this screen. A slot still waiting ends with ours (stale); an answer after this is never drawn or recorded.</summary>
    public static void Chosen(object screen)
    {
        BotPickSlot? s;
        lock (Gate)
        {
            if (!Current.TryGetValue(screen, out s)) return;
            Current.Remove(screen);
            if (s.State != BotPickState.Pending) return;
            Finish(s, BotPickState.Closed, "stale");
        }
        s.Fire();
    }

    private static void Finish(BotPickSlot slot, BotPickState state, string? reason)
    {
        slot.State = state;
        slot.Reason = reason;
        Pending.Remove(slot);
        ById.Remove(slot.Id);
        if (state is BotPickState.Dropped or BotPickState.Closed) Count(slot, false);
    }

    /// <summary>The bot's pick can't be shown on this screen (its identity names no option on it, or it is a button the screen does not mark): ours stands.</summary>
    public static void Demote(BotPickSlot slot, string reason)
    {
        lock (Gate)
        {
            if (slot.State != BotPickState.Bot || slot.Settled) return;
            slot.State = BotPickState.Ours;
            slot.Reason = reason;
            slot.Pick = null;
        }
    }

    /// <summary>A screen the bot does not cover showed (or could show) ours: counted when ours had a call.</summary>
    public static void Uncovered(bool oursHasCall, string kind = "?", string? oursPick = null, string? why = null)
    {
        lock (Gate)
        {
            if (oursHasCall) K(kind).UncoveredOurs++;
            else K(kind).UncoveredNone++;
        }
        if (!oursHasCall)
        {
            // Nothing shown, and a reason (co-op without a table of ours, a screen skipped): never silent.
            if (why != null) BotHealth.Suggest(kind, "none", why, null);
            return;
        }
        // Not covered: the player turned the bot off ("opt_out"), or this kind is not switched on yet.
        BotHealth.Suggest(kind, "rules", Enabled ? "kind_not_enabled" : "opt_out", oursPick);
        if (!Enabled) return;
        lock (Gate) _uncoveredOurs++;
    }

    /// <summary>The covered screen's one outcome: the bot's pick shown, or ours with its reason, or none (neither had a call). Counted once per slot.</summary>
    /// <param name="record">False for a screen with no real choice (see <see cref="PickMarks.SoleOption"/>): it is counted, but no suggest_log line is written.</param>
    public static void Settle(BotPickSlot slot, bool oursHasCall, string? oursPick = null, string? oursWhy = null, bool shown = true, bool record = true)
    {
        lock (Gate) Count(slot, oursHasCall, oursPick, oursWhy, shown, record);
    }

    private static void Count(BotPickSlot slot, bool oursHasCall, string? oursPick = null, string? oursWhy = null, bool shown = true, bool record = true)
    {
        if (slot.Settled) return;
        slot.Settled = true;
        if (record) Record(slot, oursHasCall, oursPick, oursWhy, shown);
        KindCount kc = K(slot.Kind);
        string why = slot.State is BotPickState.Dropped or BotPickState.Closed ? "stale" : slot.Reason ?? "failed";
        if (slot.State == BotPickState.Bot) { _botShown++; kc.BotShown++; }
        else if (slot.State is BotPickState.Dropped or BotPickState.Closed) { Ours["stale"] = Ours.GetValueOrDefault("stale") + 1; kc.OursShown++; kc.Reasons[why] = kc.Reasons.GetValueOrDefault(why) + 1; }
        else if (oursHasCall) { Ours[why] = Ours.GetValueOrDefault(why) + 1; kc.OursShown++; kc.Reasons[why] = kc.Reasons.GetValueOrDefault(why) + 1; }
        else { _none++; kc.None++; kc.Reasons[why] = kc.Reasons.GetValueOrDefault(why) + 1; }
        // The bot was never asked: its own tally by reason (an unknown id's skip, co-op, an unsupported prompt...), apart from "asked, no usable pick" (late, failed...).
        if (!slot.Asked && slot.State != BotPickState.Dropped)
        {
            kc.NeverAsked++;
            NeverAsked[why] = NeverAsked.GetValueOrDefault(why) + 1;
        }
    }

    /// <summary>The covered screen's outcome as a suggest_log.jsonl line: where the shown call came from. A screen replaced before any answer shows nothing and is not recorded.</summary>
    private static void Record(BotPickSlot slot, bool oursHasCall, string? oursPick, string? oursWhy, bool shown = true)
    {
        switch (slot.State)
        {
            case BotPickState.Bot:
                BotHealth.Suggest(slot.Kind, "bot", null, slot.Pick?.Id, shown, null, slot.Unk);
                break;
            case BotPickState.Closed:
                BotHealth.Suggest(slot.Kind, "none", "stale", null);
                break;
            case BotPickState.Ours:
                // "rules" only when a pick of ours is shown (card select counts a missing bot answer with oursHasCall but has no call of its own).
                if (oursHasCall && oursPick != null) BotHealth.Suggest(slot.Kind, "rules", slot.Reason ?? "failed", oursPick, shown, slot.Detail, slot.Unk);
                else BotHealth.Suggest(slot.Kind, "none", (slot.Reason ?? "failed") + (oursWhy != null && oursWhy != slot.Reason ? "+" + oursWhy : ""), null, detail: slot.Detail, unk: slot.Unk);
                break;
        }
    }

    /// <summary>Covered screens that have no outcome yet (open and waiting, or never settled). Zero once every screen of a finished run has been settled.</summary>
    public static long Unreconciled
    {
        get
        {
            lock (Gate) return _covered - _botShown - _none - Ours.Values.Sum();
        }
    }

    /// <summary>The run's counts, as "bot_health": { covered, bot_shown, ours: { late, failed, skipped_&lt;reason&gt;, stale }, none, uncovered_ours,
    /// never_asked: { reason: n } (prompts the bot was never asked about), by_kind: { screen kind: { covered, asked, never_asked, bot_shown, ours_shown, none, uncovered_ours, uncovered_none, reasons } } };
    /// null when there is nothing to say.</summary>
    public static JsonObject? HealthJson()
    {
        lock (Gate)
        {
            if (!Enabled && _covered == 0 && _uncoveredOurs == 0) return null;
            if (_covered == 0 && _uncoveredOurs == 0) return null;
            JsonObject ours = [];
            foreach ((string k, long v) in Ours) ours[SafeKey(k)] = ours[SafeKey(k)] is { } had ? (long)had + v : v; // the site rejects a run with any string outside [A-Za-z0-9_.-]{0,80}
            return new JsonObject
            {
                ["covered"] = _covered, ["bot_shown"] = _botShown, ["ours"] = ours, ["none"] = _none, ["uncovered_ours"] = _uncoveredOurs,
                ["never_asked"] = new JsonObject(NeverAsked.Select(kv => KeyValuePair.Create(SafeKey(kv.Key), (JsonNode?)kv.Value))),
                ["by_kind"] = new JsonObject(Kinds.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
                {
                    ["covered"] = kv.Value.Covered, ["asked"] = kv.Value.Asked, ["never_asked"] = kv.Value.NeverAsked, ["bot_shown"] = kv.Value.BotShown,
                    ["ours_shown"] = kv.Value.OursShown, ["none"] = kv.Value.None, ["uncovered_ours"] = kv.Value.UncoveredOurs, ["uncovered_none"] = kv.Value.UncoveredNone,
                    ["reasons"] = new JsonObject(kv.Value.Reasons.Select(r => KeyValuePair.Create(SafeKey(r.Key), (JsonNode?)r.Value))),
                }))),
            };
        }
    }

    private static string SafeKey(string key)
    {
        string safe = new(key.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' ? c : '_').ToArray());
        return safe.Length > 80 ? safe[..80] : safe;
    }

    /// <summary>The first 12 hex characters of a manifest hash, the "net" of a bot entry.</summary>
    public static string NetOf(string manifestHash) => manifestHash.Length <= 12 ? manifestHash : manifestHash[..12];

    /// <summary>The legal action the network chose, as an identity. Null when it is not an action a screen can show (a potion, "proceed").</summary>
    public static BotPickAction? Identify(BotAction a) => a.Kind switch
    {
        "card" when a.Id != null => new BotPickAction("card", a.Id, a.Ordinal),
        "alt" when string.Equals(a.Id, "Skip", StringComparison.OrdinalIgnoreCase) => new BotPickAction("skip", "SKIP", 0),
        "alt" when a.Id != null => new BotPickAction("alt", a.Id, a.Ordinal),
        "event_option" when a.Id != null => new BotPickAction("event_option", a.Id, a.Ordinal),
        // Shop and card-select screens (BotNetLive.Decode hands the decoded identity): a shelf entry, a candidate class, confirm, skip/leave/cancel, or a potion action.
        // Room screens: a map node, a rest option, a reward or a treasure; skip and "proceed" confirm carry their fixed ids.
        "shop_entry" or "card_select" or "map_node" or "rest_option" or "reward" or "treasure" when a.Id != null => new BotPickAction(a.Kind, a.Id, a.Ordinal),
        "confirm" => new BotPickAction("confirm", a.Id == "CONFIRM" ? "CONFIRM" : "PROCEED", 0),
        "skip" when a.Id != null => new BotPickAction("skip", a.Id, 0),
        "skip" => new BotPickAction("skip", "SKIP", 0),
        "potion" when a.Id != null && a.Verb is "shop" or "card_select" => new BotPickAction("potion", a.Id, a.Ordinal),
        _ => null,
    };
}
