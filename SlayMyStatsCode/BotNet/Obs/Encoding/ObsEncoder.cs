// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;




namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// obs-schema-v1 encoder: <see cref="BotScreen"/> -> frame bytes.
///
/// Inputs: the Decision, its typed context (Decision.Context, filled completely by the module that built the
/// decision) and the white-listed public game API - nothing else of the builder (no side table, no reference to
/// another module; ruling D6). HOST-ONLY context members (CrystalContext.Minigame) are never read.
///
/// Fair-play boundary: only the white-listed public API of schema 2.2 is read (see the per-table comments);
/// the run seed, RNG state, draw-pile order, unrevealed rewards and the run signature are never touched. Monster state
/// machines are read only by the move forecast (RESET flag FORECAST, ObsEncoder.Forecast.cs; fixed move patterns may be an input, hidden state may not): it reads them, never writes them, and touches no RNG. The calc tables (RESET flag CALC, ObsEncoder.Calc.cs) are
/// computed from the staged rows plus the getters TargetType / HasTurnEndInHandEffect of hand cards. Every collection is emitted either in its public UI order (hand, relic bar, potion belt, power
/// icons, creature slots, option buttons) or in the canonical multiset order of schema 5.2.3.
///
/// Row order and the driver's canonical action order (DRIVER-API.md 6.4): CREATURES rows are emitted in
/// CombatState.Creatures order (allies, then enemies) so that a creature's row == its GameRef ordinal; HAND rows
/// in hand order; CHOICE / OFFER rows in candidate-ordinal order; POTIONS in (seat, slot) order; MAP_NODES in
/// (row, col) order with the boss nodes last; OPTIONS in option-index order. Hence the ACTIONS rows, written in
/// the driver's order, are also ascending in (verb, seat, src_table, src_row, tgt_row, aux) - checked per frame
/// (<see cref="EncoderStats.ActionOrderViolations"/>).
///
/// Side effects: the encoder calls three game methods that write state (schema 2.1-4, DECISIONS-H1 F.8):
/// CardModel.UpdateDynamicVarPreview (PreviewValue / EnchantedValue of the card's DynamicVars), the upgrade
/// preview clone (CardScope.CloneCard + UpgradeInternal, removed again with RemoveCard), and LocalContext.NetId
/// (per-seat views). All three are restored before the encoder returns: the DynamicVar values are saved and
/// written back, the clone is removed, NetId is reset. The --selftest "side effects" case checks this.
/// </summary>
public sealed partial class ObsEncoder
{
    private readonly VocabSet _v;

    private readonly Templates _tpl;

    private readonly FrameWriter _w = new FrameWriter();


    public ObsEncoder(VocabSet vocab, Templates templates)
    {
        _v = vocab;
        _tpl = templates;
    }

    public VocabSet Vocab => _v;

    public FrameWriter Writer => _w;

    /// <summary>The frame bytes of the last encode (valid until the next one).</summary>
    public ReadOnlySpan<byte> Payload => _w.Payload;

    public EncoderOptions Options = new EncoderOptions();

    public readonly EncoderStats Stats = new EncoderStats();


    /// <summary>Frames encoded by all encoders of this process (module counter obs.frames_encoded).</summary>
    public static long FramesEncodedTotal;

    public int CatalogHash;


    // ---- per-frame state ----
    private RunState _run = null!;

    private BotScreen? _d;


    private bool _inCombat;

    private int _nSeats;

    private bool _hasUpgradePreview;

    private bool _hasTargetPreview;


    private readonly Dictionary<CardModel, int> _cardRow = new Dictionary<CardModel, int>(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<MapPoint, int> _mapRow = new Dictionary<MapPoint, int>(ReferenceEqualityComparer.Instance);


    private readonly int[] _potionRow = new int[4 * 16];

    private int[] _optRow = new int[64];

    private int _optRefKind;


    private int[] _offerCardRow = new int[64];



    private readonly HookCache _hooks = new HookCache();


    // =====================================================================================================
    //  Entry points
    // =====================================================================================================

    /// <summary>Encodes an OBS frame for a decision point (engine thread; the engine is quiescent).</summary>
    public void EncodeDecision(BotScreen d, int episodeId, int stepId, int autoSteps)
    {
        Begin(d);
        EncodeBody(d.Kind, d.SubKind, d.ActingSeat);
        EncodeActions(d);
        Finish(MsgType.Obs, episodeId, stepId, autoSteps, Result.InProgress);
    }


    private void SetHeader(int msg, int episodeId, int stepId, int autoSteps, int result)
    {
        _w.Header[Hd.MsgType] = msg;
        _w.Header[Hd.VocabHash] = _v.Hash;
        _w.Header[Hd.CatalogHash] = CatalogHash;
        _w.Header[Hd.EpisodeId] = episodeId;
        _w.Header[Hd.StepId] = stepId;
        _w.Header[Hd.Result] = result;
        _w.Header[Hd.AutoSteps] = autoSteps;
    }


    private void Begin(BotScreen? d)
    {
        _w.Clear();
        _run = d!.Run;
        _d = d;
        _nSeats = _run.Players.Count;
        _inCombat = false; // out-of-combat subset: card reward / event only
        _hasUpgradePreview = false;
        _hasTargetPreview = false;
        _cardRow.Clear();
        _mapRow.Clear();
        Array.Fill(_potionRow, -1);
        _optRefKind = -1;
    }


    private void Finish(int msg, int episodeId, int stepId, int autoSteps, int result)
    {
        if (Options.Calc)
        {
            // after every v1 table (ACTIONS included) and the forecast are staged (notes/calc/contract.md 2.4)
            EncodeCalc();
        }
        if (Options.PublicInputsV2)
        {
            EncodePublicInputsV2();
        }
        SetHeader(msg, episodeId, stepId, autoSteps, result);
        int flags = 0;
        if (msg == MsgType.Terminal)
        {
            flags |= FrameFlag.Terminal;
        }
        if (_w.Count(T.MapNodes) > 0)
        {
            flags |= FrameFlag.HasMap;
        }
        if (Options.ViewMode == 0)
        {
            flags |= FrameFlag.TeamView;
        }
        if (_hasUpgradePreview)
        {
            flags |= FrameFlag.UpgradePreview;
        }
        if (_hasTargetPreview)
        {
            flags |= FrameFlag.TargetPreview;
        }
        _w.Header[Hd.Flags] = flags;
        _w.Build(Options.Forecast, Options.Calc, Options.StructuredRefs, Options.PublicInputsV2, Options.Calc5Truth, Options.Calc6Truth);
        if (Options.StructuredRefs)
        {
            Stats.StructRefRows += _w.StructRefCount;
        }
        if (_w.Overflowed)
        {
            Stats.Overflows++;
        }
        Stats.Frames++;
        FramesEncodedTotal++;
        _run = null!;
        _d = null;
    }


    // =====================================================================================================
    //  Body: every table except ACTIONS
    // =====================================================================================================

    private void EncodeBody(DecisionKind kind, int subKind, int actingSeat)
    {
        EncodeGlobal(kind, subKind, actingSeat);
        EncodeSeats();
        EncodeCards(kind);
        EncodeOwnedRelicsAndPotions();
        EncodeMap(kind); // MapInCombat is on in every shipped checkpoint; out of combat the map is always written
        EncodeKindSpecific(kind);
    }


    private int SeatOf(Player? p)
    {
        if (p == null)
        {
            return -1;
        }
        IReadOnlyList<Player> players = _run.Players;
        for (int i = 0; i < players.Count; i++)
        {
            if (ReferenceEquals(players[i], p))
            {
                return i;
            }
        }
        return -1;
    }


    private void EncodeGlobal(DecisionKind kind, int subKind, int actingSeat)
    {
        int[] g = _w.Global;
        RunState run = _run;
        g[Gl.Kind] = (int)kind;
        g[Gl.KindSub] = kind == DecisionKind.CardSelect || kind == DecisionKind.Treasure ? subKind : 0;
        g[Gl.NSeats] = _nSeats;
        g[Gl.ViewMode] = Options.ViewMode;
        g[Gl.ViewSeat] = Options.ViewSeat;
        g[Gl.ActingSeat] = actingSeat;
        g[Gl.Ascension] = run.AscensionLevel;
        g[Gl.GameMode] = Enum(Ev.GameMode, (int)run.GameMode);
        g[Gl.ActIndex] = run.CurrentActIndex;
        ActModel act = run.Act;
        g[Gl.ActId] = _v.Model("act", act);
        g[Gl.ActFloor] = run.ActFloor;
        g[Gl.TotalFloor] = run.TotalFloor;
        ActMap map = run.Map;
        g[Gl.MapRows] = MapRows(map);
        MapCoord? cur = run.CurrentMapCoord;
        g[Gl.CurRow] = cur.HasValue ? cur.Value.row : -1;
        g[Gl.CurCol] = cur.HasValue ? cur.Value.col : -1;
        AbstractRoom? room = run.CurrentRoom;
        g[Gl.RoomType] = room == null ? 0 : Enum(Ev.RoomType, (int)room.RoomType);
        g[Gl.BossEncounter] = _v.Model("encounter", act.BossEncounter);
        g[Gl.SecondBossEncounter] = _v.Model("encounter", act.SecondBossEncounter);
        // The Ancient is shown on the map's starting node only when that node is an Ancient (NMapScreen.cs:527-529).
        g[Gl.AncientEvent] = map.StartingMapPoint != null && map.StartingMapPoint.PointType == MapPointType.Ancient ? _v.Model("event", act.Ancient) : 0;
        g[Gl.InCombat] = 0;
        int alive = 0;
        for (int s = 0; s < _nSeats; s++)
        {
            if (run.Players[s].Creature.IsAlive)
            {
                alive++;
            }
        }
        g[Gl.PlayersAlive] = alive;
        // Public history (errata E-23, GLOBAL 44-48): maintained by the driver core from CombatManager.CombatWon (obs request O3).
        EpisodeCounters h = _d!.Counters;
        g[Gl.CombatsWon] = (int)h.CombatsWon;
        g[Gl.ElitesWon] = h.ElitesWon;
        g[Gl.BossesWon] = h.BossesWon;
        g[Gl.LastWonRoomType] = h.LastWonRoomType < 0 ? 0 : Enum(Ev.RoomType, h.LastWonRoomType);
        g[Gl.LastWonTotalFloor] = h.LastWonTotalFloor;
        if (_nSeats > 1)
        {
            // Erratum H5: what every player sees of the teammates' progress (the screen type shown on the teammate panel,
            // the votes). The seat whose own screen is being asked has the frame's kind. Single-seat frames keep 0 here.
            for (int s = 0; s < _nSeats; s++)
            {
                g[Gl.SeatScreen0 + s] = _d != null && s == actingSeat ? (int)kind : _d!.SeatScreens[s];
                g[Gl.SeatStatus0 + s] = _d!.SeatStatuses[s];
            }
        }
        // Only Dread runs have a Dominion (else both slots stay 0), and older game versions lack its classes.
        if (Options.Calc5Truth && _run.GameMode == GameMode.Dread)
        {
            EncodeActDominion(g);
        }
    }


    private static int MapRows(ActMap map)
    {
        int max = -1;
        foreach (MapPoint p in map.GetAllMapPoints())
        {
            if (p.coord.row > max)
            {
                max = p.coord.row;
            }
        }
        if (map.BossMapPoint != null && map.BossMapPoint.coord.row > max)
        {
            max = map.BossMapPoint.coord.row;
        }
        if (map.SecondBossMapPoint != null && map.SecondBossMapPoint.coord.row > max)
        {
            max = map.SecondBossMapPoint.coord.row;
        }
        return max + 1;
    }


    // =====================================================================================================
    //  SEATS (schema 5.1)
    // =====================================================================================================

    private void EncodeSeats()
    {
        for (int s = 0; s < _nSeats; s++)
        {
            Player p = _run.Players[s];
            Creature c = p.Creature;
            int r = _w.AddRow(T.Seats);
            Span<int> row = _w.Row(T.Seats, r);
            bool priv = Options.SeesPrivate(s);
            row[SeatC.Seat] = s;
            row[SeatC.CharacterId] = _v.Model("character", p.Character);
            row[SeatC.CreatureRow] = -1;
            row[SeatC.PrivateVisible] = priv ? 1 : 0;
            row[SeatC.Alive] = c.IsAlive ? 1 : 0;
            row[SeatC.Hp] = c.CurrentHp;
            row[SeatC.MaxHp] = c.MaxHp;
            row[SeatC.Gold] = p.Gold;
            row[SeatC.PotionSlots] = p.MaxPotionCount;
            row[SeatC.DeckCount] = p.Deck.Cards.Count;
            row[SeatC.Energy] = -1;
            row[SeatC.MaxEnergy] = p.MaxEnergy;
        }
    }

}
