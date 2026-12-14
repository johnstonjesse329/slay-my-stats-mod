using System.Diagnostics;
using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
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

    /// <summary>Starts the logger when the flag is on; with it off, loads and creates nothing.</summary>
    public static void Start(bool flag, string modVersion, Action<string> log)
    {
        if (!flag) return;
        string modFolder = Path.GetDirectoryName(typeof(BotNetLive).Assembly.Location) ?? AppContext.BaseDirectory;
        string dir = Path.Combine(modFolder, "botnet");
        string logPath = ModFiles.UserRoot + "/botnet_log.jsonl";
        BotNetNative.Install(modFolder);
        BotNetService? s = BotNetService.Start(true, BotNetService.EngineFactory(BotNetService.KindFromEnvironment(), dir),
            line => ModFiles.AppendAllText(logPath, line + "\n"), log, modVersion, loadShared: () =>
            {
                BotNetManifest m = BotNetManifest.Current;
                m.RequireShared(dir);
                VocabLoader.Loaded v = VocabLoader.Load(m.SharedPath(dir, "vocab"), m.SharedPath(dir, "catalog"));
                _encoder = VocabLoader.NewEncoder(v); // last: the hooks read it only once the service says Ready
            });
        log(s == null ? "Botnet log: off." : $"Botnet log: on; looking for the network in {dir}.");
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

    /// <summary>The local seat and run when the run is one the network may be logged for; null otherwise.</summary>
    private static (RunState Run, Player Me, int Seat)? Eligible()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } run || LocalContext.GetMe(run) is not { } me) return null;
        if (run.Players.Count != 1) return null;
        string character = me.Character.Id.Entry;
        BotNetManifest.CharacterEntry? entry = BotNetManifest.Current.Find(character);
        if (entry == null)
        {
            Skip($"no network for {character}");
            return null;
        }
        if (BotNetService.Current is not { } svc || svc.IsRefused(character)) return null;
        if (!string.Equals(_encoderCharacter, character, StringComparison.OrdinalIgnoreCase) && _encoder != null)
        {
            _encoder.Options = EncoderOptions.FromResetFlags(entry.ResetFlags, 0, -1);
            _encoderCharacter = character;
        }
        for (int i = 0; i < run.Players.Count; i++)
            if (ReferenceEquals(run.Players[i], me)) return (run, me, i);
        return null;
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
        if (!Ready(out BotNetService service)) return;
        if (Eligible() is not { } who) return;
        long t0 = Stopwatch.GetTimestamp();
        RunManager rm = RunManager.Instance;
        CardReward? reward = FindReward(rm, who.Seat, screen, options);
        if (reward == null)
        {
            Skip("card reward not in the active reward set");
            return;
        }
        BotScreen bs = BotScreen.ForCardReward(who.Run, who.Seat, reward, options, extra, Counters(who.Run));
        int revision = _card != null && ReferenceEquals(_card.Screen, screen) ? _card.Revision + 1 : 0;
        long id = ++_nextId;
        byte[] frame = Encode(bs, id);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        service.Submit(new BotSnapshot(id, "card_reward", revision, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
            who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, null, frame, Decode(bs), ms, DateTime.UtcNow));
        _card = new CardOpen(screen, id, revision, options.Select(o => o.Card.Id.Entry).ToList(), options.Select(o => o.Card.CurrentUpgradeLevel).ToList(),
            extra.Select(a => a.OptionId).ToList());
    }

    public static void OnCardChosen(NCardRewardSelectionScreen screen, CardModel card)
    {
        if (!Ready(out BotNetService service) || _card == null || !ReferenceEquals(_card.Screen, screen)) return;
        int i = _card.CardIds.ToList().IndexOf(card.Id.Entry);
        service.Submit(new BotChoice(_card.Id, _card.Revision, "card", card.Id.Entry, card.CurrentUpgradeLevel, i, DateTime.UtcNow));
    }

    public static void OnAlternativeChosen(NCardRewardSelectionScreen screen, int index)
    {
        if (!Ready(out BotNetService service) || _card == null || !ReferenceEquals(_card.Screen, screen)) return;
        string? alt = index >= 0 && index < _card.AlternativeIds.Count ? _card.AlternativeIds[index] : null;
        service.Submit(new BotChoice(_card.Id, _card.Revision, "alt", alt, 0, index, DateTime.UtcNow));
    }

    // ---- Ancient and Neow events ----

    public static void OnEventOptions(EventModel ev)
    {
        if (ev is not AncientEventModel || !Ready(out BotNetService service)) return;
        if (Eligible() is not { } who) return;
        long t0 = Stopwatch.GetTimestamp();
        BotScreen bs = BotScreen.ForEvent(who.Run, who.Seat, ev, Counters(who.Run));
        int revision = _event != null && ReferenceEquals(_event.Event, ev) ? _event.Revision + 1 : 0;
        long id = ++_nextId;
        byte[] frame = Encode(bs, id);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        service.Submit(new BotSnapshot(id, "event", revision, who.Run.Rng.StringSeed, who.Run.TotalFloor, who.Run.CurrentActIndex + 1,
            who.Run.AscensionLevel, who.Run.Players.Count, who.Me.Character.Id.Entry, ev.Id.Entry, frame, Decode(bs), ms, DateTime.UtcNow));
        _event = new EventOpen(id, revision, ev, ev.CurrentOptions.ToList());
    }

    public static void OnEventOptionChosen(EventOption option)
    {
        if (!Ready(out BotNetService service) || _event == null) return;
        int i = _event.Options.ToList().FindIndex(o => ReferenceEquals(o, option));
        if (i < 0) return;
        service.Submit(new BotChoice(_event.Id, _event.Revision, "event_option", option.Relic?.Id.Entry ?? option.TextKey, 0, i, DateTime.UtcNow));
    }

    /// <summary>The run ended (the game saved its history): the loaded network is disposed once the queue is written.</summary>
    public static void OnRunEnd()
    {
        _card = null;
        _event = null;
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

    private static List<BotAction> Decode(BotScreen screen)
    {
        var list = new List<BotAction>(screen.Actions.Count);
        foreach (LegalAction a in screen.Actions)
        {
            GameRef s = a.Source;
            list.Add(a.Verb switch
            {
                Verb.PickOfferCard => new BotAction("pick_card", "card", s.Card.Id.Entry, s.Card.CurrentUpgradeLevel, s.Index),
                Verb.ChooseOption when s.Kind == RefKind.CardRewardAlt => new BotAction("choose_option", "alt", s.CardRewardAlt.OptionId, 0, s.Index),
                Verb.ChooseOption when s.Kind == RefKind.EventOption => new BotAction("choose_option", "event_option",
                    s.EventOption.Relic?.Id.Entry ?? s.EventOption.TextKey, 0, s.Index),
                Verb.Proceed => new BotAction("proceed", "proceed", null, 0, s.Index),
                Verb.DiscardPotion or Verb.UsePotion => new BotAction(a.Verb == Verb.UsePotion ? "use_potion" : "discard_potion", "potion",
                    s.PotionOwner.PotionSlots[s.Index]?.Id.Entry, 0, s.Index),
                _ => new BotAction(a.Verb.ToString(), s.Kind.ToString(), null, 0, s.Index),
            });
        }
        return list;
    }
}
