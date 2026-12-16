using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// The game thread's half of the botnet log (config key "botnet_log", off by default): when a card reward screen opens or rerolls, or an
/// Ancient or Neow event shows its options, in a solo run of a character the manifest has a network for, it builds the screen the way the bot's driver does, encodes it to frame bytes
/// right there (the encoder reads live game objects), times that, and hands an immutable <see cref="BotSnapshot"/> to
/// <see cref="BotNetService"/>. Everything slow (tokenizing, the network, the file) happens on the service's worker. Logging only: nothing here
/// changes what the player sees or does.
/// </summary>
internal static class BotNetLive
{
    private static ObsEncoder? _encoder;
    private static string? _encoderCharacter;
    private static long _nextId;

    /// <summary>Screens skipped, by reason, since the game started (the first of each reason is also written to the game log).</summary>
    public static readonly Dictionary<string, long> Skipped = [];

    /// <summary>The last card reward screen captured and the facts a later click needs; game thread only.</summary>
    private sealed record CardOpen(NCardRewardSelectionScreen Screen, long Id, int Revision, IReadOnlyList<string> CardIds, IReadOnlyList<int> Upgrades,
        IReadOnlyList<string> AlternativeIds);

    private sealed record EventOpen(long Id, int Revision, EventModel Event, IReadOnlyList<EventOption> Options);

    private static CardOpen? _card;
    private static EventOpen? _event;

    private static bool _logOn;
    private static string? _logPath;

    private static string ModVersion => BotHealth.ModVersion;

    private static bool _audited;

    /// <summary>Once per launch, on the game thread with the encoder loaded: every name of this game the vocabulary lacks, one "BOT VOCAB MISSING category/name" line each
    /// in godot.log, and one line in botnet_log. Instrumentation only (upstream refuses to start on it; the mod does not).</summary>
    private static void AuditVocab()
    {
        if (_audited || _encoder == null) return;
        _audited = true;
        try
        {
            List<(string Category, string Name)> missing = VocabAudit.Missing(_encoder.Vocab, out bool text);
            BotHealth.Warn($"SlayMyStats BOT VOCAB MISSING count={missing.Count} (names this game uses that the bot's vocabulary lacks; each encodes as UNK and makes its screen fall back)"
                           + (text ? "" : "; text categories not checked") + $"; not enumerated: {string.Join(",", VocabAudit.NotEnumerated)}");
            foreach ((string c, string n) in missing) BotHealth.Warn($"SlayMyStats BOT VOCAB MISSING {c}/{n}");
            if (_logOn && _logPath != null) ModFiles.AppendAllText(_logPath, BotNetLog.VocabMissing(missing.Select(m => m.Category + "/" + m.Name).ToList(), ModVersion) + "\n");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot vocabulary audit failed: {e}");
        }
    }

    /// <summary>Encodes the frame, and names (as "CATEGORY/NAME,...") every id the vocabulary lacked while doing so; null when none.</summary>
    private static byte[] EncodeTracked(BotScreen bs, long id, out string? unknownIds, out string? unk)
    {
        AuditVocab();
        List<string> seen = [];
        _encoder!.Vocab.Capture = seen;
        try
        {
            long before = _encoder.Vocab.UnknownLookups;
            byte[] frame = Encode(bs, id);
            // A model (card, relic, ...) the vocabulary lacks makes the bot unreliable: the screen falls back. A label category (enum:*, var_name, prompt_key ...)
            // encodes as UNK and the bot runs; it is said once per launch per name and noted on the suggest line as "unk".
            BotPicks.ClassifyUnknown(seen, out unknownIds, out unk);
            return frame;
        }
        finally
        {
            _encoder.Vocab.Capture = null;
        }
    }

    /// <summary>Starts the service when "bot_picks" or "botnet_log" is on; with both off, loads and creates nothing. "bot_picks" makes covered screens
    /// wait for the bot's answer; "botnet_log" only decides whether botnet_log.jsonl is written.</summary>
    public static void Start(bool picks, bool logFlag, string modVersion, Action<string> log)
    {
        BotPicks.Enabled = picks;
        _logOn = logFlag;
        if (!picks && !logFlag) return;
        // The data folder is the mod's shipped folder (read through the game's mod storage when ModFiles has a store).
        string dir = MainFile.ModDir().TrimEnd('/', '\\') + "/botnet";
        string logPath = ModFiles.UserRoot + "/botnet_log.jsonl";
        _logPath = logPath;
        BotNetService? s = BotNetService.Start(true, BotNetService.EngineFactory(dir),
            line =>
            {
                if (_logOn) ModFiles.AppendAllText(logPath, line + "\n");
            }, log, modVersion, loadShared: () =>
            {
                BotNetManifest m = BotNetManifest.Current;
                m.RequireShared(dir);
                VocabLoader.Loaded v = VocabLoader.Load(m.SharedPath(dir, "vocab"), m.SharedPath(dir, "catalog"));
                v.Vocab.Notice = message => BotHealth.Warn(message);
                _encoder = VocabLoader.NewEncoder(v); // last: the hooks read it only once the service says Ready
            });
        // The answer is handed to the game thread the way the mod already does for its own deferred work.
        if (s != null && picks) s.OnAnswer = answer => Godot.Callable.From(() => BotPicks.Deliver(answer)).CallDeferred();
        log(s == null ? "Bot picks and botnet log: off." : $"Bot picks {(picks ? "on" : "off")}, botnet log {(logFlag ? "on" : "off")}; looking for the network in {dir}.");
    }

    /// <summary>A run started or was loaded: the counts start over and the character's network loads now (not on the first screen).</summary>
    public static void OnRunStart()
    {
        BotPicks.Reset();
        _card = null;
        _event = null;
        _rooms.Clear();
        BotHealth.BeginRun();
        if (!BotPicks.Enabled)
        {
            BotHealth.Off();
            return;
        }
        if (RunManager.Instance.DebugOnlyGetState() is not { } run || LocalContext.GetMe(run) is not { } me) return;
        string character = me.Character.Id.Entry;
        if (Refuse(run, me) is { } reason)
        {
            // A run the bot never covers is a plain skip; any other refusal is the bot being down.
            if (BotHealth.IsLegitSkip(reason)) BotHealth.Skip($"{character} {reason}");
            else if (reason == "skipped_no_network" && BotNetManifest.Current.Find(character) == null && !VanillaCharacters.Contains(character))
                BotHealth.Skip($"{character} has no network in the manifest");
            else BotHealth.Down(character, Why(character, reason));
            return;
        }
        BotNetService.Current?.Preload(character, run.Players.Count);
    }

    private static readonly HashSet<string> VanillaCharacters = new(StringComparer.OrdinalIgnoreCase) { "IRONCLAD", "SILENT", "DEFECT", "NECROBINDER", "REGENT" };

    /// <summary>In words, why the bot is not answering for this character (the service's own refusal when it has one).</summary>
    private static string Why(string character, string reason)
    {
        if (BotNetService.Current is not { } svc) return "the bot service is not running (it failed to start; see the earlier BOT DOWN or error line)";
        if (svc.Refused is { } shared) return $"the bot's shared files were refused: {shared}";
        if (svc.RefusalOf(character) is { } why) return why;
        if (BotNetManifest.Current.Find(character) == null) return $"the manifest has no network for {character}";
        return reason;
    }

    private static void Skip(string reason)
    {
        lock (Skipped)
        {
            Skipped[reason] = Skipped.GetValueOrDefault(reason) + 1;
            if (Skipped[reason] == 1) MainFile.Logger.Info($"Botnet log: skipped a screen ({reason}).");
        }
    }

    private static bool Ready(out BotNetService service)
    {
        service = null!;
        if (BotNetService.Current is not { Ready: true } s || _encoder == null) return false;
        service = s;
        return true;
    }

    /// <summary>Why the bot does not answer in this run, as the counted skip reason; null when it may.</summary>
    private static string? Refuse(RunState run, Player me)
    {
        if (run.Players.Count < 1 || run.Players.Count > 4) return "skipped_coop";
        if (run.Modifiers.Count > 0 || run.RunModels.OfType<MegaCrit.Sts2.Core.Models.Blitz.BlitzRunModel>().Any()) return "skipped_modifiers";
        if (!string.Equals(run.GameMode.ToString(), "Standard", StringComparison.OrdinalIgnoreCase)) return "skipped_gamemode";
        string character = me.Character.Id.Entry;
        if (BotNetManifest.Current.Find(character) == null)
        {
            Skip($"no network for {character}");
            return "skipped_no_network";
        }
        if (BotNetService.Current is not { } svc || svc.IsRefused(character)) return "skipped_no_network";
        return null;
    }

    /// <summary>The local seat and run when the screen may be sent to the network; null otherwise, with the reason (counted by the caller) in <paramref name="why"/>.</summary>
    private static (RunState Run, Player Me, int Seat)? Eligible(out string? why)
    {
        why = null;
        if (RunManager.Instance.DebugOnlyGetState() is not { } run || LocalContext.GetMe(run) is not { } me) return null;
        if (Refuse(run, me) is { } reason)
        {
            why = reason;
            return null;
        }
        string character = me.Character.Id.Entry;
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Find(character)!;
        if (!string.Equals(_encoderCharacter, character, StringComparison.OrdinalIgnoreCase) && _encoder != null)
        {
            _encoder.Options = EncoderOptions.FromResetFlags(entry.ResetFlags, 0, -1);
            _encoderCharacter = character;
        }
        for (int i = 0; i < run.Players.Count; i++)
            if (ReferenceEquals(run.Players[i], me)) return (run, me, i);
        return null;
    }

    /// <summary>Opens the wait for a covered screen (after its snapshot was encoded) or, when the bot will not answer, records why ours shows. Schedules the
    /// 1.5 s timeout. Returns whether the snapshot should go to the worker.</summary>
    private static bool Cover(bool pick, object screen, string kind, long id, int revision, string? skipReason, string? unknownIds, string? unk, Func<bool> alive)
    {
        if (!pick) return true;
        if (skipReason != null)
        {
            BotPicks.Skip(screen, kind, skipReason, revision);
            return false;
        }
        if (BotPicks.OpenOrSkipUnknown(screen, kind, id, revision, unknownIds, unk, alive) is { } detail)
        {
            if (_logOn && _logPath != null) ModFiles.AppendAllText(_logPath, BotNetLog.Skip(id, kind, "skipped_unknown_id", detail, ModVersion) + "\n");
            return _logOn;
        }
        if (Godot.Engine.GetMainLoop() is Godot.SceneTree tree) tree.CreateTimer(BotPicks.MaxWaitMs / 1000.0 + 0.05).Timeout += BotPicks.Tick;
        return true;
    }

    // ---- card reward ----

    private static FieldInfo? _shown;

    private static CardReward? FindReward(RunManager rm, int seat, NCardRewardSelectionScreen screen, IReadOnlyList<CardCreationResult> options)
    {
        _shown ??= typeof(CardReward).GetField("_currentlyShownScreen", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(CardReward).FullName, "_currentlyShownScreen");
        CardReward? byCards = null;
        foreach (Reward r in BotNetAccess.ActiveRewards(rm, seat) ?? [])
        {
            if (r is not CardReward cr) continue;
            if (ReferenceEquals(_shown.GetValue(cr), screen)) return cr;
            if (byCards == null && cr.Cards.SequenceEqual(options.Select(o => o.Card), (IEqualityComparer<CardModel>)ReferenceEqualityComparer.Instance))
                byCards = cr;
        }
        return byCards;
    }

    public static void OnCardScreen(NCardRewardSelectionScreen screen, IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> extra)
    {
        bool pick = BotPicks.Enabled && BotKinds.IsOn("card_reward");
        int revision = _card != null && ReferenceEquals(_card.Screen, screen) ? _card.Revision + 1 : 0;
        string? why = null;
        (RunState Run, Player Me, int Seat)? who = null;
        if (!Ready(out BotNetService service))
        {
            if (pick) BotPicks.Skip(screen, "card_reward", "failed", revision, "the bot service is not ready");
            return;
        }
        who = Eligible(out why);
        if (who is not { } w)
        {
            if (pick && why != null) BotPicks.Skip(screen, "card_reward", why, revision);
            return;
        }
        long t0 = Stopwatch.GetTimestamp();
        RunManager rm = RunManager.Instance;
        CardReward? reward = FindReward(rm, w.Seat, screen, options);
        if (reward == null)
        {
            Skip("card reward not in the active reward set");
            if (pick) BotPicks.Skip(screen, "card_reward", "failed", revision, "card reward not in the active reward set");
            return;
        }
        BotScreen bs = BotScreen.ForCardReward(w.Run, w.Seat, reward, options, extra, Counters(w.Run));
        long id = ++_nextId;
        byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        bool send = Cover(pick, screen, "card_reward", id, revision, null, unknown, unk, () => Godot.GodotObject.IsInstanceValid(screen));
        if (send)
            service.Submit(new BotSnapshot(id, "card_reward", revision, w.Run.Rng.StringSeed, w.Run.TotalFloor, w.Run.CurrentActIndex + 1,
                w.Run.AscensionLevel, w.Run.Players.Count, w.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        _card = new CardOpen(screen, id, revision, options.Select(o => o.Card.Id.Entry).ToList(), options.Select(o => o.Card.CurrentUpgradeLevel).ToList(),
            extra.Select(a => a.OptionId).ToList());
    }

    public static void OnCardChosen(NCardRewardSelectionScreen screen, CardModel card)
    {
        BotPicks.Chosen(screen);
        if (!Ready(out BotNetService service) || _card == null || !ReferenceEquals(_card.Screen, screen)) return;
        int i = _card.CardIds.ToList().IndexOf(card.Id.Entry);
        service.Submit(new BotChoice(_card.Id, _card.Revision, "card", card.Id.Entry, card.CurrentUpgradeLevel, i, DateTime.UtcNow));
    }

    public static void OnAlternativeChosen(NCardRewardSelectionScreen screen, int index)
    {
        BotPicks.Chosen(screen);
        if (!Ready(out BotNetService service) || _card == null || !ReferenceEquals(_card.Screen, screen)) return;
        string? alt = index >= 0 && index < _card.AlternativeIds.Count ? _card.AlternativeIds[index] : null;
        service.Submit(new BotChoice(_card.Id, _card.Revision, "alt", alt, 0, index, DateTime.UtcNow));
    }

    // ---- Ancient and Neow events ----

    public static void OnEventOptions(EventModel ev)
    {
        string kind = ev is AncientEventModel ? "ancient" : "event";
        bool pick = BotPicks.Enabled && BotKinds.IsOn(kind);
        // An Ancient page is covered only when every option is a relic (the dialogue pages are not choices).
        if (ev is AncientEventModel && ev.CurrentOptions.Any(o => o.Relic == null)) pick = false;
        if (ev is not AncientEventModel && !pick) return;
        // Not a choice page: the unstarted FakeMerchant event is a shop screen, and a finished event only has Proceed.
        if (ev is not AncientEventModel && (ev.IsFinished || ev is MegaCrit.Sts2.Core.Models.Events.FakeMerchant { StartedFight: false }))
        {
            return;
        }
        int revision = _event != null && ReferenceEquals(_event.Event, ev) ? _event.Revision + 1 : 0;
        if (!Ready(out BotNetService service))
        {
            if (pick) BotPicks.Skip(ev, kind, "failed", revision, "the bot service is not ready");
            return;
        }
        if (Eligible(out string? why) is not { } who)
        {
            if (pick && why != null) BotPicks.Skip(ev, kind, why, revision);
            return;
        }
        long t0 = Stopwatch.GetTimestamp();
        BotScreen bs;
        try
        {
            bs = BotScreen.ForEvent(who.Run, who.Seat, ev, Counters(who.Run));
        }
        catch (InvalidOperationException)
        {
            return; // co-op: this seat has already voted on the shared page, so there is no decision to ask
        }
        long id = ++_nextId;
        byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        bool send = Cover(pick, ev, kind, id, revision, null, unknown, unk, () => !ev.IsFinished);
        if (send)
            service.Submit(new BotSnapshot(id, "event", revision, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
                who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, ev.Id.Entry, frame, Decode(bs), ms, DateTime.UtcNow));
        _event = new EventOpen(id, revision, ev, ev.CurrentOptions.ToList());
    }

    public static void OnEventOptionChosen(EventOption option)
    {
        if (_event == null) return;
        int i = _event.Options.ToList().FindIndex(o => ReferenceEquals(o, option));
        if (i < 0) return;
        BotPicks.Chosen(_event.Event);
        if (!Ready(out BotNetService service)) return;
        service.Submit(new BotChoice(_event.Id, _event.Revision, "event_option", option.Relic?.Id.Entry ?? option.TextKey, 0, i, DateTime.UtcNow));
    }

    // ---- shop ----

    /// <summary>The merchant screen opened (its inventory was handed over): the bot is asked what to buy, or to leave. Covered only when the shop has a card or the removal
    /// (the screens' suggestions are about those); asked again after each purchase (ShopAdvicePatch.Reask), the latest answer being the one shown.</summary>
    public static void OnShop(Godot.Control screen, MerchantInventory inventory)
    {
        bool pick = BotPicks.Enabled && BotKinds.IsOn("shop");
        if (!pick) return;
        if (!inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries).Any() && inventory.CardRemovalEntry == null) return;
        if (!Ready(out BotNetService service))
        {
            BotPicks.Skip(screen, "shop", "failed", 0, "the bot service is not ready");
            return;
        }
        if (Eligible(out string? why) is not { } who)
        {
            if (why != null) BotPicks.Skip(screen, "shop", why);
            return;
        }
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            BotScreen bs = BotScreen.ForShop(who.Run, who.Seat, inventory, Counters(who.Run));
            long id = ++_nextId;
            byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            bool send = Cover(pick, screen, "shop", id, 0, null, unknown, unk, () => Godot.GodotObject.IsInstanceValid(screen));
            if (send)
                service.Submit(new BotSnapshot(id, "shop", 0, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
                    who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't ask about the shop: {e}");
            BotPicks.Skip(screen, "shop", "failed", 0, $"{e.GetType().Name}: {e.Message}");
        }
    }

    // ---- card selection ----

    /// <summary>What a card-selection screen shows, as the bot's screen laid it out: its candidate classes (a class stands for identical deck cards) and their instances.</summary>
    /// <param name="SkipLegal">The prompt takes zero cards, so Skip was one of the bot's actions (a grid only).</param>
    internal sealed record SelectInfo(IReadOnlyList<CardModel> Options, IReadOnlyList<IReadOnlyList<CardModel>>? Members, bool SkipLegal = false);

    private static readonly ConditionalWeakTable<object, SelectInfo> SelectInfos = new();

    internal static SelectInfo? SelectInfoOf(object screen) => SelectInfos.TryGetValue(screen, out SelectInfo? info) ? info : null;

    /// <summary>An out-of-combat card-selection screen opened (<see cref="BotNetCardSelect"/>): the bot is asked for the first pick (a multi-pick is asked pick by pick; only the first is shown).</summary>
    public static void OnCardSelect(object screen, CardSelectPrompt prompt)
    {
        bool pick = BotPicks.Enabled && BotKinds.IsOn("card_select");
        if (!pick) return;
        if (!Ready(out BotNetService service))
        {
            BotPicks.Skip(screen, "card_select", "failed", 0, "the bot service is not ready");
            return;
        }
        if (Eligible(out string? why) is not { } who)
        {
            if (why != null) BotPicks.Skip(screen, "card_select", why);
            return;
        }
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            BotScreen bs = BotScreen.ForCardSelect(who.Run, who.Seat, prompt, [], Counters(who.Run), _encoder!);
            if (bs.Context is CardSelectContext ctx)
                SelectInfos.AddOrUpdate(screen, new SelectInfo(ctx.Options, ctx.Members));
            long id = ++_nextId;
            byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            bool send = Cover(pick, screen, "card_select", id, 0, null, unknown, unk, () => screen is Godot.GodotObject g && Godot.GodotObject.IsInstanceValid(g));
            if (send)
                service.Submit(new BotSnapshot(id, "card_select", 0, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
                    who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't ask about the card selection: {e}");
            BotPicks.Skip(screen, "card_select", "failed", 0, $"{e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// An "add cards" grid opened (<see cref="BotNetCardSelect.OnGridScreen"/>; an event or relic offering generated cards, the host's SimpleGridRewards prompt): the bot is asked
    /// like for any card selection, as screen kind "grid". Only a choose-1 is asked and shown; a bigger pick records why the bot was never asked (<see cref="GridBotPick.NotAsked"/>).
    /// The frame is the one the bot's own driver builds for the prompt (BotScreen.ForCardSelect, same candidate order, Skip only when zero cards are legal).
    /// </summary>
    public static void OnGrid(object screen, CardSelectPrompt prompt)
    {
        bool pick = BotPicks.Enabled && BotKinds.IsOn("grid");
        if (!pick) return;
        if (!Ready(out BotNetService service))
        {
            BotPicks.Skip(screen, "grid", "failed", 0, "the bot service is not ready");
            return;
        }
        if (Eligible(out string? why) is not { } who)
        {
            if (why != null) BotPicks.Skip(screen, "grid", why);
            return;
        }
        try
        {
            SelectionRules rules = SelectionRules.Compute(prompt, prompt.RawOptions.Count);
            if (GridBotPick.NotAsked(rules.EffMax) is { } notAsked)
            {
                BotPicks.Skip(screen, "grid", notAsked, 0, $"takes {rules.EffMax} cards");
                return;
            }
            long t0 = Stopwatch.GetTimestamp();
            BotScreen bs = BotScreen.ForCardSelect(who.Run, who.Seat, prompt, [], Counters(who.Run), _encoder!);
            if (bs.Context is CardSelectContext ctx)
                SelectInfos.AddOrUpdate(screen, new SelectInfo(ctx.Options, ctx.Members, rules.ZeroAllowed));
            long id = ++_nextId;
            byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            bool send = Cover(pick, screen, "grid", id, 0, null, unknown, unk, () => screen is Godot.GodotObject g && Godot.GodotObject.IsInstanceValid(g));
            if (send)
                service.Submit(new BotSnapshot(id, "card_select", 0, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
                    who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't ask about the card grid: {e}");
            BotPicks.Skip(screen, "grid", "failed", 0, $"{e.GetType().Name}: {e.Message}");
        }
    }

    // ---- map, rest, reward and treasure screens ----

    /// <summary>The last open of each room kind ("map", "rest", "reward", "treasure"): the screen object, its id and revision, for the choice that leaves it.</summary>
    private sealed record RoomOpen(object Screen, long Id, int Revision);

    private static readonly Dictionary<string, RoomOpen> _rooms = [];

    /// <summary>The screen kinds of <see cref="BotKinds"/> this section covers.</summary>
    public static bool IsRoomKind(string kind) => kind is "map" or "rest" or "reward" or "treasure";

    /// <summary>
    /// A map, rest, reward or treasure frame: builds it the way the bot's driver does, encodes it and hands it to the worker. Opens the wait for the bot
    /// when the kind is on (the caller then shows the answer once <see cref="BotPickSlot.WhenResolved"/> fires). Returns the slot, or null when nothing
    /// is covered (kind off, no network, not eligible; a skip reason is counted when the kind is on). <paramref name="screen"/> is the object the choice
    /// will be reported against; the same object opening again is the next revision of the same screen.
    /// </summary>
    internal static BotPickSlot? OnRoomScreen(string kind, object screen, Func<RunState, Player, int, EpisodeCounters, BotScreen> build, Func<bool> alive, bool cover = true)
    {
        bool pick = cover && BotPicks.Enabled && BotKinds.IsOn(kind);
        int revision = _rooms.TryGetValue(kind, out RoomOpen? last) && ReferenceEquals(last.Screen, screen) ? last.Revision + 1 : 0;
        if (!Ready(out BotNetService service))
        {
            if (pick) BotPicks.Skip(screen, kind, "failed", revision, "the bot service is not ready");
            return pick ? BotPicks.For(screen) : null;
        }
        if (Eligible(out string? why) is not { } w)
        {
            if (pick && why != null) BotPicks.Skip(screen, kind, why, revision);
            return pick && why != null ? BotPicks.For(screen) : null;
        }
        long t0 = Stopwatch.GetTimestamp();
        BotScreen bs;
        try
        {
            bs = build(w.Run, w.Me, w.Seat, Counters(w.Run));
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException) // unsupported screen, or a co-op seat that already voted (no decision to ask)
        {
            if (pick) BotPicks.Skip(screen, kind, "skipped_unsupported", revision, $"{e.GetType().Name}: {e.Message}");
            return pick ? BotPicks.For(screen) : null;
        }
        long id = ++_nextId;
        byte[] frame = EncodeTracked(bs, id, out string? unknown, out string? unk);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        bool send = Cover(pick, screen, kind, id, revision, null, unknown, unk, alive);
        if (send)
            service.Submit(new BotSnapshot(id, kind, revision, w.Run.Rng.StringSeed, w.Run.TotalFloor, w.Run.CurrentActIndex + 1,
                w.Run.AscensionLevel, w.Run.Players.Count, w.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        _rooms[kind] = new RoomOpen(screen, id, revision);
        return pick ? BotPicks.For(screen) : null;
    }

    /// <summary>The player took something on a room screen (or left it): ends the wait and tells the engine's loop-ban memory which row left the frame.</summary>
    internal static void OnRoomChosen(string kind, object screen, string actionKind, string id, int ordinal)
    {
        BotPicks.Chosen(screen);
        if (!_rooms.TryGetValue(kind, out RoomOpen? open) || !ReferenceEquals(open.Screen, screen)) return;
        if (!Ready(out BotNetService service)) return;
        service.Submit(new BotChoice(open.Id, open.Revision, actionKind, id, 0, ordinal, DateTime.UtcNow));
    }

    /// <summary>The run ended (the game saved its history): the loaded network is disposed once the queue is written.</summary>
    public static void OnRunEnd()
    {
        _card = null;
        _event = null;
        _rooms.Clear();
        BotNetService.Current?.Release();
    }

    // ---- shared ----

    private static byte[] Encode(BotScreen screen, long id)
    {
        _encoder!.EncodeDecision(screen, 0, (int)(id & 0x7fffffff), 0);
        return _encoder.Payload.ToArray();
    }

    /// <summary>The five public-history numbers the host keeps per episode, read from the run's map history the way the host does when it joins a run in progress.</summary>
    private static EpisodeCounters Counters(RunState run)
    {
        var c = new EpisodeCounters();
        bool inProgress = CombatManager.Instance.IsInProgress;
        int floor = 0;
        var won = new List<(RoomType Type, int Floor)>();
        foreach (var act in run.MapPointHistory)
        {
            foreach (var e in act)
            {
                floor++;
                foreach (var r in e.Rooms)
                    if (r.RoomType is RoomType.Monster or RoomType.Elite or RoomType.Boss) won.Add((r.RoomType, floor));
            }
        }
        if (inProgress && won.Count > 0) won.RemoveAt(won.Count - 1);
        foreach ((RoomType type, int f) in won)
        {
            c.CombatsWon++;
            if (type == RoomType.Elite) c.ElitesWon++;
            else if (type == RoomType.Boss) c.BossesWon++;
            c.LastWonRoomType = (int)type;
            c.LastWonTotalFloor = f;
        }
        return c;
    }

    /// <summary>Whether the action behind <paramref name="s"/> needs a multiplayer-only thing: the game's own facts go to <see cref="CoopOnlyRule"/>.
    /// A card already in one of the player's piles (remove / upgrade / transform, hand picks) is not acquired, so it never counts.</summary>
    private static bool CoopOnly(GameRef s)
    {
        static bool Mp(CardModel? c) => c != null && c.MultiplayerConstraint == CardMultiplayerConstraint.MultiplayerOnly;
        bool mend = false, mp = false, owned = false;
        string? relic = null;
        switch (s.Kind)
        {
            case RefKind.RestOption: mend = s.RestOption is MendRestSiteOption; break;
            case RefKind.Card: mp = Mp(s.Card); owned = s.Card.Pile != null; break;
            case RefKind.Bundle: mp = ((IReadOnlyList<CardModel>)s.Object!).Any(Mp); break;
            case RefKind.TreasureRelic: relic = s.Relic.Id.Entry; break;
            case RefKind.EventOption: relic = s.EventOption.Relic?.Id.Entry; break;
            case RefKind.Reward: relic = (s.Reward as RelicReward)?.Relic?.Id.Entry; break;
            case RefKind.ShopEntry:
                switch (s.ShopEntry)
                {
                    case MerchantCardEntry ce: mp = Mp(ce.CreationResult?.Card); break;
                    case MerchantRelicEntry re: relic = re.Model?.Id.Entry; break;
                }
                break;
        }
        return CoopOnlyRule.IsCoopOnly(mend, mp, owned, relic);
    }

    private static List<BotAction> Decode(BotScreen screen)
    {
        var list = new List<BotAction>(screen.Actions.Count);
        if (screen.Kind is DecisionKind.Shop or DecisionKind.CardSelect)
        {
            // The shop and card-select screens carry their identity as the encoder decodes it: ("shop_entry" | "card_select" | "confirm" | "skip" | "potion", id, slot).
            for (int i = 0; i < screen.Actions.Count; i++)
            {
                (string kind, string id, int slot) = screen.DecodeSelectAndShop(i);
                list.Add(new BotAction(screen.Kind == DecisionKind.Shop ? "shop" : "card_select", kind, id, 0, slot, CoopOnly(screen.Actions[i].Source)));
            }

            return list;
        }

        if (screen.Kind is DecisionKind.Map or DecisionKind.Rest or DecisionKind.Reward or DecisionKind.Treasure)
        {
            for (int i = 0; i < screen.Actions.Count; i++)
            {
                (string kind, string id, int slot) = RoomActionIds.Decode(screen, i);
                list.Add(new BotAction(screen.Actions[i].Verb.ToString(), kind, id, 0, slot, CoopOnly(screen.Actions[i].Source)));
            }
            return list;
        }
        foreach (LegalAction a in screen.Actions)
        {
            GameRef s = a.Source;
            list.Add(a.Verb switch
            {
                Verb.PickOfferCard => new BotAction("pick_card", "card", s.Card.Id.Entry, s.Card.CurrentUpgradeLevel, s.Index, CoopOnly(s)),
                Verb.ChooseOption when s.Kind == RefKind.CardRewardAlt => new BotAction("choose_option", "alt", s.CardRewardAlt.OptionId, 0, s.Index),
                Verb.ChooseOption when s.Kind == RefKind.EventOption => new BotAction("choose_option", "event_option",
                    s.EventOption.Relic?.Id.Entry ?? s.EventOption.TextKey, 0, s.Index, CoopOnly(s)),
                Verb.Proceed => new BotAction("proceed", "proceed", null, 0, s.Index),
                Verb.DiscardPotion or Verb.UsePotion => new BotAction(a.Verb == Verb.UsePotion ? "use_potion" : "discard_potion", "potion",
                    s.PotionOwner.PotionSlots[s.Index]?.Id.Entry, 0, s.Index),
                _ => new BotAction(a.Verb.ToString(), s.Kind.ToString(), null, 0, s.Index),
            });
        }
        return list;
    }
}
