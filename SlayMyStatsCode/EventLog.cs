using System.Text;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One player's damage and best single turns over a run.</summary>
public sealed record CombatRecords(
    int Damage, int BiggestHit, int MostCardsPlayed, int MostBonusEnergy, int MostBlockGained, int MostCardsDrawn,
    int MaxTurnDamage);

/// <summary>What one player gave the others over a run: damage their modifiers added to another seat's hits, Block, bonus energy, cards drawn for them, cards created for them.</summary>
public sealed record TeamHelp(int DamageEnabled, int Block, int Energy, int Draws, int CardsCreated)
{
    public bool IsEmpty => DamageEnabled == 0 && Block == 0 && Energy == 0 && Draws == 0 && CardsCreated == 0;
}

/// <summary>
/// Everything the game does, one line per event, recorded as it happens.
///
/// This is deliberately dumb: it stores events and nothing else. Every judgement
/// about what an event means (which turn a hit belongs to, what counts as damage
/// taken, how a Power's uptime is derived) happens later, outside the game, from
/// these lines. That way a wrong reading is a parser fix plus a re-derive of logs
/// already uploaded, never another played run.
///
/// No game types appear here: the hooks translate, this records. That keeps it
/// linkable by a plain console project and free of the game's assembly.
/// </summary>
public static class EventLog
{
    /// <summary>Schema of the upload's telemetry object. 3 = this event log; 1 and
    /// 2 were earlier per-turn summaries, kept readable but not written any more.</summary>
    public const int SchemaVersion = 3;

    /// <summary>A long run is a few thousand events. The cap is only a backstop
    /// against a pathological run filling the upload.</summary>
    private const int MaxEvents = 200_000;

    private sealed class Entry
    {
        public long Seq;
        public int Fight;
        public int Turn;
        public string Kind = "";
        public JsonObject Args = [];
    }

    private static readonly List<Entry> Entries = [];
    internal static readonly AsyncLocal<int?> CurrentAction = new();
    private static long _seq;
    private static int _fight = -1;
    private static int _turn;
    private static bool _truncated;
    private static bool _broken;
    /// <summary>How many entries, from the start, the checkpoint file already holds.</summary>
    private static int _saved;
    /// <summary>The file holds entries the log no longer has, so the next save writes it whole.</summary>
    private static bool _rewrite;

    public static bool HasEvents => Entries.Count > 0;

    public static int Count => Entries.Count;

    public static bool Truncated => _truncated;

    /// <summary>The recorder itself failed (see <see cref="Fail"/>): nothing more is recorded this run.</summary>
    internal static bool Broken => _broken;

    /// <summary>Sequence number of the last event recorded; 0 before the first.</summary>
    internal static long LastSeq => _seq;

    /// <summary>Index of the fight being recorded; -1 before the first.</summary>
    internal static int CurrentFight => _fight;

    internal static string? LastPlayedCard(string encounter, int slot)
    {
        if (_broken || _truncated) return null;
        string? card = null;
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            Entry entry = Entries[i];
            if (entry.Kind == "fight0")
                return (string?)entry.Args["enc"] == encounter ? card : null;
            if (card == null && entry.Kind == "play1" && (int?)entry.Args["sourceSlot"] == slot)
                card = (string?)entry.Args["card"];
        }
        return null;
    }

    /// <summary>The game's own turn number, stamped on every event so an event that
    /// arrives outside any call that names a turn still says which one it was in.</summary>
    public static void SetTurn(int turn)
    {
        if (turn > 0) _turn = turn;
    }

    public static void NewFight()
    {
        _fight++;
        _turn = 0;
    }

    /// <summary>Starts the next fight's events. When <paramref name="retry"/> says this room's fight is starting
    /// again (the player quit mid-fight and continued, which replays it from its start with the same seed), the
    /// attempt before it stays in the log and is closed with a <c>restart</c> event that carries the turn and HP
    /// it reached, so a reader can skip it. Returns the attempt number the new fight0 should carry: 1 for a first
    /// try (written without the field), 2, 3... for a retry.</summary>
    internal static int BeginFight(bool retry)
    {
        int attempt = 1;
        int start = retry && _fight >= 0 ? Entries.FindLastIndex(e => e.Fight == _fight && e.Kind == "fight0") : -1;
        if (start >= 0)
        {
            int turn = 0, hp = (int?)Entries[start].Args["hp"] ?? 0;
            bool ended = false;
            Dictionary<int, int> playerHp = [];
            for (int i = start; i < Entries.Count; i++)
            {
                Entry e = Entries[i];
                if (e.Fight != _fight) continue;
                turn = Math.Max(turn, e.Turn);
                if (e.Kind == "fight1") ended = true;
                // the log has no per-player HP total, so the last hp event of each player seat is summed
                if (e.Kind == "hp" && (string?)e.Args["c"] == "P") playerHp[(int?)e.Args["targetSlot"] ?? 0] = (int?)e.Args["hp"] ?? 0;
            }
            if (playerHp.Count > 0) hp = playerHp.Values.Sum();
            int previous = (int?)Entries[start].Args["attempt"] ?? 1;
            attempt = previous + 1;
            RunHealth.Note("fight-restarted", $"fight {_fight} was started again (attempt {attempt}); the earlier attempt stays, marked abandoned");
            Add("restart", new JsonObject
            {
                ["attempt"] = previous,
                ["next"] = attempt,
                ["turn"] = turn,
                ["hp"] = hp,
                ["ended"] = ended,
                ["abandoned"] = true
            });
        }
        NewFight();
        return attempt;
    }

    /// <summary>The fights a <c>restart</c> event closed: attempts the player threw away by quitting.</summary>
    private static HashSet<int> AbandonedFights() =>
        Entries.Where(e => e.Kind == "restart").Select(e => e.Fight).ToHashSet();

    /// <param name="inFile">The checkpoint's log file already holds these entries; when false (a checkpoint
    /// from before the log had its own file) the next save writes it whole.</param>
    /// <param name="logHealth">The checkpoint's <see cref="LogHealth"/> block, if it has one.</param>
    internal static void Restore(JsonObject? telemetry, bool inFile = true, JsonObject? logHealth = null)
    {
        LogHealth.Restore(logHealth);
        if (telemetry?["log"] is not JsonArray log) return;
        foreach (JsonObject e in log.OfType<JsonObject>().Take(MaxEvents))
        {
            Entries.Add(new Entry
            {
                Seq = (long)e["q"]!,
                Fight = (int)e["f"]!,
                Turn = (int)e["t"]!,
                Kind = (string)e["k"]!,
                Args = (JsonObject)e["a"]!.DeepClone()
            });
        }
        RunHealth.Restore(telemetry["health"] as JsonObject);
        if (Entries.Count == 0) return;
        _saved = inFile ? Entries.Count : 0;
        RunHealth.Note("resumed", $"{Entries.Count} events restored from the checkpoint");
        _seq = Entries[^1].Seq;
        _fight = Entries.Any(e => e.Kind == "fight0") ? Entries[^1].Fight : -1;
        _truncated = (bool?)telemetry["truncated"] ?? false;
    }

    /// <summary>Records one event. A failure here is the recorder's own, not a hook's: the log is turned off
    /// for the rest of the run and the failure is reported in the upload's <see cref="LogHealth"/> block.</summary>
    public static void Add(string kind, JsonObject? args = null)
    {
        if (_broken || _truncated) return;
        try
        {
            if (Entries.Count >= MaxEvents)
            {
                _truncated = true;
                RunHealth.Note("truncated", $"stopped recording at {MaxEvents} events");
                return;
            }
            if (CurrentAction.Value is int action)
            {
                args ??= [];
                args["action"] = action;
            }
            Entries.Add(new Entry
            {
                Seq = _seq + 1,
                Fight = Math.Max(_fight, 0),
                Turn = _turn,
                Kind = kind,
                Args = args ?? []
            });
            _seq++;
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    /// <summary>Each logged fight's encounter and the HP that came off its enemies, in the order fought; an attempt
    /// the player quit is left out. Empty with an incomplete log. As on the site, an enemy set to exactly 1 HP with no
    /// hit to show for it (Fur Coat) removed nothing.</summary>
    public static List<(string Encounter, int Removed)> RemovedByFight()
    {
        if (_broken || _truncated || Entries.Count == 0) return [];
        if (_removed is { } done && done.Events == Entries.Count) return done.Fights;
        List<(string Encounter, int Removed)> fights = [];
        HashSet<int> abandoned = AbandonedFights();
        if (LogHealth.AnyIncompleteExcept(abandoned)) return fights;
        // A loss that left a creature on 1 HP, until a hit or a receipt shows it was damage. Its own comes right after
        // it, so its next HP change or the next fight drops it (creature IDs start over each fight).
        Dictionary<string, (int Size, int Fight)> onOne = [];
        foreach (Entry e in Entries)
        {
            if (abandoned.Contains(e.Fight)) continue;
            JsonObject a = e.Args;
            if (e.Kind == "fight0")
            {
                onOne.Clear();
                fights.Add(((string?)a["enc"] ?? "", 0));
            }
            else if (e.Kind == "hp" && fights.Count > 0 && (string?)a["c"] is not ("P" or "Osty" or "Byrdpip" or "Paels Legion") &&
                     (int?)a["d"] is < 0 and > -HpSentinel and var delta)
            {
                onOne.Remove(Target(a, "c"));
                if ((int?)a["hp"] != 1) Take(fights.Count - 1, -delta);
                else onOne[Target(a, "c")] = (-delta, fights.Count - 1);
            }
            else if (e.Kind is "hit" or "recv" && onOne.TryGetValue(Target(a, "t"), out (int Size, int Fight) loss) &&
                     (int?)a["unb"] == loss.Size)
            {
                Take(loss.Fight, loss.Size);
                onOne.Remove(Target(a, "t"));
            }
        }
        _removed = (Entries.Count, fights);
        return fights;

        void Take(int fight, int hp) => fights[fight] = (fights[fight].Encounter, fights[fight].Removed + hp);
        static string Target(JsonObject a, string name) => a["targetId"]?.ToString() ?? (string?)a[name] ?? "";
    }

    // The last reading of an unchanged log.
    private static (int Events, List<(string Encounter, int Removed)> Fights)? _removed;

    // A change this large is the game saying "infinite", not damage.
    private const int HpSentinel = 100_000_000;

    /// <summary>
    /// What the player in <paramref name="slot"/> has dealt to enemies this run.
    /// The total includes damage to Block and excludes overkill. The biggest card play includes overkill
    /// and sums its hits across targets. A pet's hits aren't the player's. Per-turn records count resolved plays,
    /// bonus energy, Block gained by the player, and draws including the opening hand. Null with an incomplete log.
    /// </summary>
    public static CombatRecords? RecordsFor(int slot, int fights)
    {
        if (_broken || _truncated || LogHealth.AnyIncompleteExcept(AbandonedFights())) return null;
        int damage = 0, biggest = 0, mostCards = 0, mostEnergy = 0, mostBlock = 0, mostDraws = 0;
        int fightCount = 0, playerTurn = 1;
        Dictionary<(int Fight, int Turn), (int Cards, int Energy, int Block, int Draws)> turns = [];
        Dictionary<(int Fight, int Turn), int> turnDamage = [];
        Dictionary<int, (string Card, int Damage)> cardActions = [];
        HashSet<int> abandoned = AbandonedFights();
        foreach (Entry e in Entries)
        {
            if (abandoned.Contains(e.Fight)) continue;      // an attempt the player quit and replayed
            JsonObject a = e.Args;
            switch (e.Kind)
            {
                case "fight0":
                    fightCount++;
                    playerTurn = 1;
                    // Action IDs can restart when a saved run is resumed.
                    cardActions.Clear();
                    break;
                case "action0" when (string?)a["kind"] == "card" && (int?)a["sourceSlot"] == slot &&
                                    (int?)a["id"] is int action && (string?)a["model"] is string model:
                    cardActions[action] = (model, 0);
                    break;
                case "erese" or "turn0" or "extra" when (int?)a["targetSlot"] == slot:
                    if ((int?)a["turn"] is > 0 and var turn) playerTurn = turn;
                    break;
                case "play1" when fightCount > 0 && (int?)a["sourceSlot"] == slot:
                case "energy+" when fightCount > 0 && (int?)a["targetSlot"] == slot:
                  case "draw1" when fightCount > 0 && (int?)a["targetSlot"] == slot:
                  case "blk" when fightCount > 0 && (int?)a["targetSlot"] == slot && (string?)a["c"] == "P":
                    // Older checkpoints can use the last per-player turn marker for unstamped events.
                    if ((int?)a["playerTurn"] is > 0 and var stampedTurn) playerTurn = stampedTurn;
                    var key = (e.Fight, playerTurn);
                    var (cards, energy, block, draws) = turns.GetValueOrDefault(key);
                    switch (e.Kind)
                    {
                        case "play1": cards++; break;
                        case "energy+": energy += (int?)a["n"] ?? 0; break;
                        case "blk": block += (int?)a["n"] ?? 0; break;
                        case "draw1": draws++; break;
                    }
                    turns[key] = (cards, energy, block, draws);
                    mostCards = Math.Max(mostCards, cards);
                    mostEnergy = Math.Max(mostEnergy, energy);
                    mostBlock = Math.Max(mostBlock, block);
                    mostDraws = Math.Max(mostDraws, draws);
                    break;
                case "hit" when (string?)a["by"] == "P" && (int?)a["sourceSlot"] == slot &&
                                (bool?)a["enemy"] != false && (string?)a["t"] is not ("P" or "Osty" or "Byrdpip"):
                    int dealt = (int?)a["total"] ?? 0;
                    damage += dealt;
                    var damageTurn = (e.Fight, playerTurn);
                    turnDamage[damageTurn] = turnDamage.GetValueOrDefault(damageTurn) + dealt;
                    if ((string?)a["card"] is { Length: > 0 } card)
                    {
                        int strike = dealt + ((int?)a["ovk"] ?? 0);
                        // Older logs can identify the card without identifying the play.
                        if ((int?)a["action"] is int hitAction &&
                            cardActions.TryGetValue(hitAction, out var play) && play.Card == card)
                        {
                            strike += play.Damage;
                            cardActions[hitAction] = (card, strike);
                        }
                        biggest = Math.Max(biggest, strike);
                    }
                    break;
            }
        }
        return fightCount == 0 || fightCount < fights
            ? null : new CombatRecords(damage, biggest, mostCards, mostEnergy, mostBlock, mostDraws,
                turnDamage.Values.DefaultIfEmpty().Max());
    }

    private static int? IntOf(JsonNode? n) => n is JsonValue v && v.TryGetValue(out int i) ? i : null;

    private static int CountOf(JsonNode? n) => IntOf(n) is int i and >= 0 ? i : 0;

    private static double? NumberOf(JsonNode? n) =>
        n is JsonValue v && !(v.TryGetValue(out bool _)) &&
        (v.TryGetValue(out double d) ? d : v.TryGetValue(out long l) ? l : v.TryGetValue(out int i) ? i : (double?)null) is double x && double.IsFinite(x) ? x : null;

    /// <summary>after - before for a damage calculation, truncated as the site does; 0 when either isn't a finite number.</summary>
    private static int DeltaOf(JsonObject a) =>
        NumberOf(a["before"]) is double x && NumberOf(a["after"]) is double y ? (int)y - (int)x : 0;

    private static string HitKey(JsonObject a) =>
        string.Join("|", new[] { "action", "sourceSlot", "targetId", "card" }.Select(k => a[k]?.ToJsonString() ?? "null"));

    /// <summary>
    /// What the player in <paramref name="slot"/> gave to the other players over the finished fights of the run: the same
    /// reading as the site's party_numbers (damage their modifier added to another seat's hit; Block by the given source
    /// seat or else the action's owner; bonus energy and cards drawn for another seat by the action's owner; created
    /// cards by their creator). A fight still in progress and attempts the player quit are left out; a missing giver
    /// credits nobody. <paramref name="junk"/> says which card ids are Status or Curse cards, which are never counted as
    /// created. Null with an incomplete log.
    /// </summary>
    public static TeamHelp? TeamHelpFor(int slot, Func<string, bool>? junk = null)
    {
        TeamHelp[]? all = TeamHelpAll(junk);
        return all != null && slot >= 0 && slot < all.Length ? all[slot] : null;
    }

    /// <summary>Everyone's <see cref="TeamHelp"/>, by seat. Null with an incomplete log.</summary>
    public static TeamHelp[]? TeamHelpAll(Func<string, bool>? junk = null)
    {
        HashSet<int> abandoned = AbandonedFights();
        if (_broken || _truncated || LogHealth.AnyIncompleteExcept(abandoned)) return null;
        // The party size is what the fight's start says; a start that doesn't say falls back to the most seats seen.
        int seen = 0;
        foreach (Entry e in Entries)
            foreach (string key in new[] { "sourceSlot", "targetSlot" })
                if (IntOf(e.Args[key]) is int s && s >= 0) seen = Math.Max(seen, s + 1);
        int[][] total = [];
        int[][] fight = [];
        Dictionary<int, int?> actions = [];
        Dictionary<int, (int? Helper, int? Dealer, int Hp)> resolved = [];
        int size = 0;
        bool open = false;
        string? previousKind = null;
        JsonObject previous = [];
        foreach (Entry e in Entries)
        {
            if (abandoned.Contains(e.Fight)) continue;
            JsonObject a = e.Args;
            if (e.Kind == "fight0")
            {
                int n = IntOf(a["damageSlots"]) is int d and > 0 ? d : seen;
                size = n;
                if (total.Length < n)
                {
                    int[][] grown = new int[n][];
                    for (int i = 0; i < n; i++) grown[i] = i < total.Length ? total[i] : new int[5];
                    total = grown;
                }
                fight = new int[Math.Max(n, 1)][];
                for (int i = 0; i < fight.Length; i++) fight[i] = new int[5];
                actions.Clear();          // IDs restart when a saved run is resumed
                resolved.Clear();
                open = true;
                previousKind = e.Kind;
                previous = a;
                continue;
            }
            if (!open) continue;
            if (e.Kind == "fight1")
            {
                for (int i = 0; i < size; i++)
                    for (int k = 0; k < 5; k++) total[i][k] += fight[i][k];
                open = false;
                continue;
            }
            int? Seat(JsonNode? v) => IntOf(v) is int s && s >= 0 && s < size ? s : null;
            void Give(int? giver, int? receiver, int kind, int amount)
            {
                if (giver is int g && receiver is int r && g != r && amount > 0) fight[g][kind] += amount;
            }
            int? source = Seat(a["sourceSlot"]), target = Seat(a["targetSlot"]);
            int action = CountOf(a["action"]);
            int? actor = actions.TryGetValue(action, out int? o) ? o : null;
            switch (e.Kind)
            {
                case "action0" when CountOf(a["id"]) is int id and > 0:
                    actions[id] = source;
                    break;
                case "blk":
                    Give(source ?? actor, target, 1, CountOf(a["n"]));
                    break;
                case "energy+":
                    Give(actor, target, 2, CountOf(a["n"]));
                    break;
                case "draw1" when target != null && a["hand"] is JsonValue h && h.TryGetValue(out bool inHand) && !inHand:
                    Give(actor, target, 3, 1);
                    break;
                case "gen" when !(a["card"] is JsonValue c && c.TryGetValue(out string? card) && card != null
                                  && junk != null && junk(card)):
                    Give(source, target, 4, 1);
                    break;
                case "damageResolved" when source == null && Seat(a["petOwnerSlot"]) == null && target != null:
                    break;      // an enemy's hit on a player: not damage to enemies
                case "damageResolved" when previousKind == "damageCalc" && action != 0
                                           && (source != null || Seat(a["petOwnerSlot"]) != null):
                    // Within one action the calculation just before must match the exact unredirected hit,
                    // with a single seat behind its modifiers; mixed or unknown modifiers can't be split.
                    int blocked = CountOf(a["blocked"]), intended = CountOf(a["intendedHpLoss"]), delta = DeltaOf(previous);
                    if (CountOf(a["damageId"]) != 0 && HitKey(previous) == HitKey(a) && a["targetId"] != null
                        && a["targetId"]!.ToJsonString() == (a["originalTargetId"]?.ToJsonString() ?? "null")
                        && delta > 0 && NumberOf(previous["after"]) is double after
                        && (int)after == blocked + intended)
                    {
                        HashSet<int?> helpers = previous["modifiers"] is JsonArray mods
                            ? mods.OfType<JsonObject>().Select(m => Seat(m["sourceSlot"])).ToHashSet() : [];
                        int? helper = helpers.Count == 1 ? helpers.First() : null;
                        int? dealer = source ?? Seat(a["petOwnerSlot"]);
                        resolved[CountOf(a["damageId"])] = (helper, dealer, Math.Max(0, CountOf(a["hpLost"]) - Math.Max(0, intended - delta)));
                    }
                    break;
                case "hit" when a["enemy"] is JsonValue en && en.TryGetValue(out bool isEnemy) && isEnemy:
                    if (resolved.Remove(CountOf(a["damageId"]), out var credit))
                        Give(credit.Helper, credit.Dealer, 0, credit.Hp);
                    break;
            }
            previousKind = e.Kind;
            previous = a;
        }
        return total.Select(t => new TeamHelp(t[0], t[1], t[2], t[3], t[4])).ToArray();
    }

    /// <summary>Called when the recorder itself fails (appending or serializing an event, not a hook reading the
    /// game): the log stops for this run rather than repeating the failure every event, and the game never sees it.</summary>
    internal static void Fail(Exception e)
    {
        _broken = true;
        LogHealth.Fatal(e);
        RunHealth.Note("recorder-failed", $"recording stopped after {Entries.Count} events");
    }

    /// <summary>Debug only: looks the log over for the faults a save and resume can leave (a fight recorded twice,
    /// a fight that never closed, events out of order) and hands each to <see cref="RunHealth"/>. Safe to run
    /// after every fight: a finding is reported once.</summary>
    public static void Verify(bool runEnded)
    {
        if (!RunHealth.Enabled || Entries.Count == 0) return;
        HashSet<string> keys = [];
        long previous = 0;
        bool open = false, started = false;
        int fight = -1;
        HashSet<int> abandoned = AbandonedFights();
        foreach (Entry e in Entries)
        {
            if (e.Seq <= previous) RunHealth.Note("seq-order", $"event {e.Seq} follows {previous}");
            previous = e.Seq;
            if (abandoned.Contains(e.Fight)) continue;      // closed by a restart: unfinished by design
            switch (e.Kind)
            {
                case "fight0":
                    if (open) RunHealth.Note("fight-unclosed", $"fight {fight} never ended before the next began");
                    if (e.Args["key"] is JsonValue k && !keys.Add(k.ToString()))
                        RunHealth.Note("duplicate-fight", $"fight {e.Fight} repeats {k}");
                    open = started = true;
                    fight = e.Fight;
                    break;
                case "fight1":
                    if (!open) RunHealth.Note("fight-end-orphan", $"fight {e.Fight} ended without a start");
                    open = false;
                    break;
                default:
                    if (!started) RunHealth.Note("event-before-fight", e.Kind);
                    break;
            }
        }
        if (runEnded && open) RunHealth.Note("fight-unclosed", $"fight {fight} never ended");
    }

    public static void Reset()
    {
        RunHealth.Reset();
        LogHealth.Reset();
        Entries.Clear();
        _removed = null;
        _seq = 0;
        _fight = -1;
        _turn = 0;
        _truncated = false;
        _broken = false;
        _saved = 0;
        _rewrite = false;
    }

    /// <summary>
    /// The entries the checkpoint file doesn't hold yet, as its lines, and whether they replace the file
    /// rather than go on its end: they do for a new file, after <see cref="DropLastFight"/> took back lines it
    /// holds, or when <paramref name="whole"/> says the last write failed. From then on they count as saved.
    /// </summary>
    public static (string Lines, bool Whole) TakeUnsaved(bool whole = false)
    {
        whole |= _rewrite || _saved > Entries.Count || (_saved == 0 && Entries.Count > 0);
        StringBuilder sb = new();
        for (int i = whole ? 0 : _saved; i < Entries.Count; i++) AppendLine(sb, Entries[i]);
        _saved = Entries.Count;
        _rewrite = false;
        return (sb.ToString(), whole);
    }

    private static void AppendLine(StringBuilder sb, Entry e) =>
        sb.Append("{\"q\":").Append(e.Seq)
          .Append(",\"f\":").Append(e.Fight)
          .Append(",\"t\":").Append(e.Turn)
          .Append(",\"k\":").Append(JsonValue.Create(e.Kind).ToJsonString())
          .Append(",\"a\":").Append(e.Args.ToJsonString())
          .Append("}\n");

    /// <summary>The whole run as one object, for the upload, or null when nothing
    /// was recorded.</summary>
    public static JsonObject? Take()
    {
        if (Entries.Count == 0) return null;
        try
        {
            JsonArray log = [];
            foreach (Entry e in Entries)
            {
                log.Add(new JsonObject
                {
                    ["q"] = e.Seq,
                    ["f"] = e.Fight,
                    ["t"] = e.Turn,
                    ["k"] = e.Kind,
                    ["a"] = e.Args.DeepClone()
                });
            }
            JsonObject run = new() { ["v"] = SchemaVersion, ["log"] = log, ["truncated"] = _truncated };
            if (RunHealth.Take(Entries.Count) is { } health) run["health"] = health;
            return run;
        }
        catch (Exception e)
        {
            // Serializing is the recorder's job: the run still uploads, without a log, and the health block says why.
            Fail(e);
            return null;
        }
    }
}
