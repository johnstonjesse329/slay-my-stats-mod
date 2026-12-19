using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands.Builders;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The game's own event points, translated into the log.
///
/// Each hook passes its arguments through unchanged: no sums, no judgements, no
/// schema decisions. If an argument is a game object, the identifier needed to look
/// it up later is what gets recorded. Nothing here may disturb the game: a hook that throws is caught and
/// handled by <see cref="LogHealth"/> (it costs at most the fight it happened in, never the run).
///
/// A card that belongs to nobody is not gameplay. The game builds such cards for hover previews and the card
/// library, and runs the same upgrade and affliction code on them, so the card hooks skip them
/// (<see cref="Ownerless"/>) and count the skip instead of logging.
/// </summary>
public static class EventHooks
{
    private static bool _live;
    private static readonly Dictionary<Creature, int> DamageSlots = [];

    /// <summary>Names of the newer patches that installed at load (see <see cref="Capabilities"/>). Not cleared
    /// with a run: they describe the game build, not the run.</summary>
    internal static readonly SortedSet<string> Caps = [];

    public static void Reset()
    {
        _live = false;
        DamageSlots.Clear();
        LogHealth.Reset();      // a hook failure, a pause and the counts start over with the run
    }

    /// <summary>A fight is running right now: one the log saw start, still going, and not a card rebuilt
    /// from a save or touched at an event or rest site.</summary>
    internal static bool Live => _live && CombatManager.Instance.IsInProgress;

    /// <summary>Runs a hook that skips just its own event if it throws. The hook's name defaults to the calling
    /// method; a caller that is a patch's <c>Postfix</c> passes its own stable name.</summary>
    internal static void Safe(Action body, [CallerMemberName] string hook = "") => LogHealth.Run(body, hook, structural: false);

    /// <summary>Runs a hook that marks a boundary (fight, side, turn or action start or end). If it throws, recording
    /// stops until the next fight starts, because what follows can't be placed.</summary>
    internal static void Structural(Action body, [CallerMemberName] string hook = "") => LogHealth.Run(body, hook, structural: true);

    /// <summary>The card belongs to nobody (a preview or library copy): skip the hook and count the skip.</summary>
    private static bool Ownerless(CardModel? card, string hook)
    {
        if (card == null || OwnerOf(card) != null) return false;
        LogHealth.Preview(hook);
        return true;
    }

    /// <summary>A card's owner, or null for a canonical card (whose Owner getter throws) or a copy nobody owns.</summary>
    private static Player? OwnerOf(CardModel? card) => card is { IsMutable: true } ? card.Owner : null;

    private static Creature? CreatureOf(CardModel? card) => OwnerOf(card)?.Creature;

    /// <summary>A creature as the log names it: the player, or the enemy's slot.</summary>
    internal static string Name(Creature? c)
    {
        if (c == null) return "";
        if (c.IsPlayer) return "P";
        if (!string.IsNullOrEmpty(c.SlotName)) return c.SlotName;
        try
        {
            return c.Name ?? "";        // a monster's title is localized text, which can fail to format
        }
        catch (Exception e)
        {
            LogHealth.Soft("Name", e);
            return "";
        }
    }

    internal static JsonNode? Slot(Creature? creature) =>
        creature != null && DamageSlots.TryGetValue(creature, out int slot) ? JsonValue.Create(slot) : null;

    private static int Hp(ICombatState state)
    {
        int hp = 0;
        foreach (Player p in state.Players)
        {
            if (p.Creature != null) hp += p.Creature.CurrentHp;
        }
        return hp;
    }

    private static int Energy(ICombatState state)
    {
        int e = 0;
        foreach (Player p in state.Players) e += p.PlayerCombatState?.Energy ?? 0;
        return e;
    }

    private static int TurnOf(ICombatState state)
    {
        int turn = 0;
        foreach (Player p in state.Players)
        {
            int t = p.PlayerCombatState?.TurnNumber ?? 0;
            if (t > turn) turn = t;
        }
        EventLog.SetTurn(turn);
        return turn;
    }

    private static string CardId(CardModel? card) => card?.Id.ToString() ?? "";

    /// <summary>What the card would cost to play, as the game's GetAmountToSpend reckons it but without reading the
    /// player's energy: an X card has no fixed cost, so it is written -1 with x true.</summary>
    private static void PutCost(JsonObject row, CardModel card)
    {
        // GetWithModifiers runs every cost modifier in the fight (relics, powers), which is game code that can throw
        // for an unusual card; that costs this one number, not the event around it.
        try
        {
            if (card.EnergyCost.CostsX)
            {
                row["cost"] = -1;
                row["x"] = true;
            }
            else
            {
                row["cost"] = Math.Max(0, card.EnergyCost.GetWithModifiers(CostModifiers.All));
            }
        }
        catch (Exception e)
        {
            row["cost"] = null;
            LogHealth.Soft("PutCost", e);
        }
    }

    // ---- combat ---------------------------------------------------------

    public static void FightStart(IRunState runState, ICombatState state) =>
        LogHealth.Run(() =>
        {
            string? fightKey = RunCheckpoint.FightStarted(runState, state.Encounter?.Id?.ToString() ?? "", out bool retry);
            LogHealth.FightStarted(FloorOf(runState));      // after the checkpoint load, which starts a run's counts over
            LogHealth.Starting(true);
            // Everything that reads the game is done before the log or the slot table changes.
            // Use the run roster order, which the save also uses for players and player_stats.
            // The event needs a seat number only, so it carries no online account identifier.
            Dictionary<Creature, int> slots = [];
            int seats = 0;
            foreach (Player player in runState.Players)
            {
                if (player.Creature != null) slots[player.Creature] = seats;
                seats++;
            }
            JsonObject start = new()
            {
                ["enc"] = state.Encounter?.Id?.ToString() ?? "",
                ["hp"] = Hp(state),
                ["round"] = state.RoundNumber,
                ["damageSlots"] = seats == slots.Count ? seats : 0,
                ["support"] = 1,
                ["deck"] = state.Players.Sum(p => p.PlayerCombatState?.AllCards?.Count() ?? 0)
            };
            // "restart" is not a patch that can fail to install, so it is added here rather than through Capabilities.
            start["caps"] = new JsonArray(Caps.Append("restart").Distinct().Order().Select(c => (JsonNode?)JsonValue.Create(c)).ToArray());
            if (RunHealth.Enabled && fightKey != null) start["key"] = fightKey;   // lets the self-check spot a fight recorded twice
            int attempt = EventLog.BeginFight(retry);
            LogHealth.Starting(false);
            if (attempt > 1) start["attempt"] = attempt;
            _live = true;
            DamageSlots.Clear();
            foreach ((Creature creature, int slot) in slots) DamageSlots[creature] = slot;
            EventLog.Add("fight0", start);
            Snapshot(state, "fight0");
            // The checkpoint file only learns of a fight at its end, so a quit before that would lose the attempt (and
            // the key that tells a replay from a new fight). Saving here and at each turn's end keeps it.
            RunCheckpoint.Save();
        }, nameof(FightStart), structural: true, resumes: true);

    /// <summary>The run's floor, or 0: only for the health block, so it must not throw.</summary>
    private static int FloorOf(IRunState runState)
    {
        try
        {
            return runState.TotalFloor;
        }
        catch
        {
            return 0;
        }
    }

    public static void FightVictory(ICombatState state) => Safe(() =>
        EventLog.Add("win", new JsonObject { ["hp"] = Hp(state), ["round"] = state.RoundNumber }));

    public static void FightEnd(ICombatState state)
    {
        LogHealth.FightEnded();     // counted even while recording is paused, so a fight that never closed shows up
        _live = false;
        Structural(() => EventLog.Add("fight1", new JsonObject { ["hp"] = Hp(state), ["round"] = state.RoundNumber }));
    }

    // ---- turn structure -------------------------------------------------

    public static void SideTurnStart(ICombatState state, CombatSide side) => Structural(() =>
        EventLog.Add("side0", new JsonObject
        {
            ["side"] = side.ToString(),
            ["round"] = state.RoundNumber,
            ["turn"] = TurnOf(state)
        }));

    /// <summary>The same boundary, after the game's own start-of-turn effects: logging
    /// both edges is what lets a transcript show what order things really happen in.</summary>
    public static void SideTurnStarted(ICombatState state, CombatSide side) => Structural(() =>
        EventLog.Add("side2", new JsonObject
        {
            ["side"] = side.ToString(),
            ["round"] = state.RoundNumber,
            ["turn"] = TurnOf(state)
        }));

    public static void PlayerTurnStart(ICombatState state, Player player) => Structural(() =>
    {
        EventLog.Add("turn0", new JsonObject
        {
            ["turn"] = player?.PlayerCombatState?.TurnNumber ?? 0,
            ["targetSlot"] = Slot(player?.Creature),
            ["energy"] = player?.PlayerCombatState?.Energy ?? 0,
            ["stars"] = player?.PlayerCombatState?.Stars ?? 0,
            ["round"] = state.RoundNumber
        });
        // After the hand is dealt, so the snapshot holds the hand being played.
        Snapshot(state, "turn0");
    });

    public static void ExtraTurn(Player player) => Structural(() =>
        EventLog.Add("extra", new JsonObject
        {
            ["turn"] = player?.PlayerCombatState?.TurnNumber ?? 0,
            ["energy"] = player?.PlayerCombatState?.Energy ?? 0,
            ["targetSlot"] = Slot(player?.Creature)
        }));

    /// <summary>Before the hand exists: the earliest point at which a turn can be said
    /// to have started, and the one the hand draw follows.</summary>
    public static void BeforeHandDraw(ICombatState state, Player player) => Structural(() =>
        EventLog.Add("draw0", new JsonObject
        {
            ["turn"] = player?.PlayerCombatState?.TurnNumber ?? 0,
            ["energy"] = player?.PlayerCombatState?.Energy ?? 0,
            ["hand"] = player?.PlayerCombatState?.Hand?.Cards?.Count ?? 0,
            ["max"] = CardPile.MaxCardsInHand
        }));

    public static void EnergyReset(Player player) => Structural(() =>
    {
        int turn = player?.PlayerCombatState?.TurnNumber ?? 0;
        EventLog.SetTurn(turn);
        EventLog.Add("erese", new JsonObject
        {
            ["turn"] = turn,
            ["energy"] = player?.PlayerCombatState?.Energy ?? 0,
            ["targetSlot"] = Slot(player?.Creature),
            ["max"] = player?.PlayerCombatState?.MaxEnergy ?? 0
        });
    });

    public static void EnergySpent(CardModel? card, int amount) => Safe(() =>
    {
        if (Ownerless(card, nameof(EnergySpent))) return;
        EventLog.Add("eps", new JsonObject
        {
            ["n"] = amount, ["card"] = CardId(card), ["instance"] = SupportTrace.ObjectId(card),
            ["sourceSlot"] = Slot(CreatureOf(card)), ["energy"] = OwnerOf(card)?.PlayerCombatState?.Energy
        });
    });

    public static void SideTurnEnd(ICombatState state, CombatSide side) => Structural(() =>
    {
        EventLog.Add("side1", new JsonObject
        {
            ["side"] = side.ToString(),
            ["energy"] = Energy(state),
            ["round"] = state.RoundNumber
        });
        // The state the enemies attack into: block held, powers standing, intents.
        if (side == CombatSide.Player)
        {
            Snapshot(state, "side1");
            RunCheckpoint.Save();       // a restart reports the last turn saved
        }
    });

    // ---- cards ----------------------------------------------------------

    public static void CardDrawn(CardModel? card, bool fromHandDraw) => Safe(() =>
    {
        if (Ownerless(card, nameof(CardDrawn))) return;
        JsonObject row = new()
        {
            ["card"] = CardId(card), ["hand"] = fromHandDraw,
            ["targetSlot"] = Slot(CreatureOf(card)), ["instance"] = SupportTrace.ObjectId(card),
            ["playerTurn"] = OwnerOf(card)?.PlayerCombatState?.TurnNumber,
        };
        if (card != null) PutCost(row, card);
        EventLog.Add("draw1", row);
    });

    public static void CardPlayed(CardPlay? play) => Safe(() =>
        EventLog.Add("play1", new JsonObject
        {
            ["card"] = CardId(play?.Card),
            ["up"] = play?.Card?.CurrentUpgradeLevel ?? 0,
            ["auto"] = play?.IsAutoPlay ?? false,
            ["sourceSlot"] = Slot(play?.Player?.Creature),
            ["targetSlot"] = Slot(play?.Target),
            ["targetId"] = JsonValue.Create(play?.Target?.CombatId),
            ["instance"] = SupportTrace.ObjectId(play?.Card),
            ["playerTurn"] = play?.Player?.PlayerCombatState?.TurnNumber,
            ["energySpent"] = play?.Resources.EnergySpent,
            ["energyValue"] = play?.Resources.EnergyValue,
            ["starsSpent"] = play?.Resources.StarsSpent,
            ["playIndex"] = play?.PlayIndex,
            ["playCount"] = play?.PlayCount
        }));

    public static void CardDiscarded(CardModel? card) => Safe(() =>
        EventLog.Add("disc", new JsonObject { ["card"] = CardId(card) }));

    public static void CardExhausted(CardModel? card, bool ethereal) => Safe(() =>
    {
        if (Ownerless(card, nameof(CardExhausted))) return;
        EventLog.Add("exh", new JsonObject
        {
            ["card"] = CardId(card), ["eth"] = ethereal,
            ["instance"] = SupportTrace.ObjectId(card), ["targetSlot"] = Slot(CreatureOf(card))
        });
    });

    public static void CardGenerated(CardModel? card, Player? creator) => Safe(() =>
        EventLog.Add("gen", new JsonObject
        {
            ["card"] = CardId(card), ["instance"] = SupportTrace.ObjectId(card),
            ["sourceSlot"] = Slot(creator?.Creature), ["targetSlot"] = Slot(CreatureOf(card))
        }));

    // ---- damage, HP, block ----------------------------------------------

    /// <summary>The spine: HP changed for any reason, with the signed amount. Damage
    /// taken and healing are these numbers, so nothing has to be inferred from block
    /// arithmetic.</summary>
    public static void HpChanged(Creature? creature, decimal delta) => Safe(() =>
        EventLog.Add("hp", new JsonObject
        {
            ["c"] = Name(creature),
            ["d"] = (int)delta,
            ["targetSlot"] = Slot(creature),
            ["targetId"] = JsonValue.Create(creature?.CombatId),
            ["hp"] = creature?.CurrentHp ?? 0
        }));

    public static void DamageReceived(Creature? target, DamageResult? result, Creature? dealer, CardModel? cardSource) => Safe(() =>
        EventLog.Add("recv", new JsonObject
        {
            ["t"] = Name(target),
            ["by"] = Name(dealer),
            ["sourceSlot"] = Slot(dealer),
            ["targetSlot"] = Slot(result?.Receiver),
            ["originalTargetSlot"] = Slot(result?.OriginalTarget),
            ["targetId"] = JsonValue.Create(result?.Receiver?.CombatId),
            ["originalTargetId"] = JsonValue.Create(result?.OriginalTarget?.CombatId),
            ["intendedHpLoss"] = result?.IntendedHpLoss,
            ["damageId"] = SupportTrace.ObjectId(result),
            ["card"] = CardId(cardSource),
            ["total"] = result?.TotalDamage ?? 0,
            ["blk"] = result?.BlockedDamage ?? 0,
            ["unb"] = result?.UnblockedDamage ?? 0,
            ["ovk"] = result?.OverkillDamage ?? 0,
            ["broke"] = result?.WasBlockBroken ?? false,
            ["full"] = result?.WasFullyBlocked ?? false,
            ["kill"] = result?.WasTargetKilled ?? false
        }));

    public static void DamageGiven(Creature? dealer, DamageResult? result, Creature? target, CardModel? cardSource) => Safe(() =>
        EventLog.Add("hit", new JsonObject
        {
            ["by"] = Name(dealer),
            ["t"] = Name(target),
            ["sourceSlot"] = Slot(dealer),
            ["petOwnerSlot"] = Slot(dealer?.PetOwner?.Creature),
            ["targetSlot"] = Slot(result?.Receiver),
            ["originalTargetSlot"] = Slot(result?.OriginalTarget),
            ["targetId"] = JsonValue.Create(result?.Receiver?.CombatId),
            ["originalTargetId"] = JsonValue.Create(result?.OriginalTarget?.CombatId),
            ["intendedHpLoss"] = result?.IntendedHpLoss,
            ["damageId"] = SupportTrace.ObjectId(result),
            ["card"] = CardId(cardSource),
            ["enemy"] = (result?.Receiver ?? target)?.Side == CombatSide.Enemy,
            ["total"] = result?.TotalDamage ?? 0,
            ["blk"] = result?.BlockedDamage ?? 0,
            ["unb"] = result?.UnblockedDamage ?? 0,
            ["ovk"] = result?.OverkillDamage ?? 0
        }));

    public static void BlockGained(Creature? creature, decimal amount, CardModel? cardSource) => Safe(() =>
        EventLog.Add("blk", new JsonObject
        {
            ["c"] = Name(creature), ["n"] = (int)amount, ["targetSlot"] = Slot(creature),
            ["sourceSlot"] = Slot(CreatureOf(cardSource)), ["card"] = CardId(cardSource),
            ["playerTurn"] = creature?.Player?.PlayerCombatState?.TurnNumber,
        }));

    public static void BlockBroken(Creature? target, Creature? breaker) => Safe(() =>
        EventLog.Add("blkb", new JsonObject { ["c"] = Name(target), ["by"] = Name(breaker) }));

    // ---- powers, orbs, stars, death -------------------------------------

    public static void PowerChanged(PowerModel? power, decimal amount, Creature? applier, CardModel? cardSource) => Safe(() =>
    {
        Creature? owner = power is { IsMutable: true } ? power.Owner : null;
        EventLog.Add("pow", new JsonObject
        {
            ["c"] = Name(owner),
            ["p"] = power?.Id.ToString() ?? "",
            ["n"] = power?.Amount ?? 0,
            ["d"] = (int)amount,
            ["by"] = Name(applier),
            ["sourceSlot"] = Slot(applier),
            ["targetSlot"] = Slot(owner),
            ["targetId"] = JsonValue.Create(owner?.CombatId),
            ["card"] = CardId(cardSource)
        });
    });

    public static void OrbChanneled(OrbModel? orb) => Safe(() =>
        EventLog.Add("orb", new JsonObject { ["o"] = orb?.Id.ToString() ?? "" }));

    public static void OrbEvoked(OrbModel? orb) => Safe(() =>
        EventLog.Add("evoke", new JsonObject { ["o"] = orb?.Id.ToString() ?? "" }));

    public static void StarsGained(int amount) => Safe(() =>
        EventLog.Add("star", new JsonObject { ["n"] = amount }));

    public static void StarsSpent(int amount) => Safe(() =>
        EventLog.Add("star", new JsonObject { ["n"] = -amount }));

    public static void Died(Creature? creature, bool prevented) => Safe(() =>
        EventLog.Add("die", new JsonObject { ["c"] = Name(creature), ["stop"] = prevented }));

    public static void Shuffled() => Safe(() => EventLog.Add("shuffle"));

    // ---- potions, attacks, and the rest of the facts ---------------------

    public static void PotionUsed(PotionModel? potion, Creature? target) => Safe(() =>
        EventLog.Add("potion", new JsonObject
        {
            ["p"] = potion?.Id.ToString() ?? "",
            ["t"] = Name(target),
            ["sourceSlot"] = Slot(potion is { IsMutable: true } ? potion.Owner?.Creature : null),
            ["targetSlot"] = Slot(target),
            ["targetId"] = JsonValue.Create(target?.CombatId)
        }));

    public static void PotionProcured(PotionModel? potion) => Safe(() =>
        EventLog.Add("potion+", new JsonObject { ["p"] = potion?.Id.ToString() ?? "" }));

    public static void PotionDiscarded(PotionModel? potion) => Safe(() =>
        EventLog.Add("potion-", new JsonObject { ["p"] = potion?.Id.ToString() ?? "" }));

    /// <summary>One attack, with how many damage results it produced: a per-attack
    /// relic and a per-hit one are different things, and damage events alone cannot
    /// tell them apart.</summary>
    public static void Attacked(AttackCommand? command, bool done) => Safe(() =>
    {
        int hits = 0;
        if (done && command?.Results != null)
        {
            foreach (object _ in command.Results) hits++;
        }
        EventLog.Add("atk", new JsonObject
        {
            ["by"] = Name(command?.Attacker),
            ["src"] = command?.ModelSource?.Id?.ToString() ?? CardId(command?.CardPlay?.Card),
            ["side"] = command?.TargetSide.ToString() ?? "",
            ["done"] = done,
            ["hits"] = hits
        });
    });

    public static void BlockCleared(Creature? creature) => Safe(() =>
        EventLog.Add("blkc", new JsonObject { ["c"] = Name(creature) }));

    public static void CardChangedPiles(CardModel? card, string from) => Safe(() =>
    {
        if (Ownerless(card, nameof(CardChangedPiles))) return;
        EventLog.Add("pile", new JsonObject
        {
            ["card"] = CardId(card),
            ["instance"] = SupportTrace.ObjectId(card),
            ["targetSlot"] = Slot(CreatureOf(card)),
            ["from"] = from,
            // Where it went. A card can leave the draw pile straight into play
            // (Cascade and friends), so `to` is what says whether it ever reached
            // the hand -- and it is the only way to track the hand exactly.
            ["to"] = card?.Pile?.Type.ToString() ?? ""
        });
    });

    public static void CardEnteredCombat(CardModel? card) => Safe(() =>
        EventLog.Add("enter", new JsonObject { ["card"] = CardId(card) }));

    public static void DeathPrevented(Creature? creature, AbstractModel? by) => Safe(() =>
        EventLog.Add("death0", new JsonObject
        {
            ["c"] = Name(creature),
            ["by"] = by?.Id?.ToString() ?? ""
        }));

    public static void DiedToDoom(IReadOnlyList<Creature>? creatures) => Safe(() =>
    {
        JsonArray names = [];
        foreach (Creature c in creatures ?? []) names.Add(Name(c));
        EventLog.Add("doom", new JsonObject { ["c"] = names });
    });

    public static void Forged(decimal amount, Player? forger) => Safe(() =>
        EventLog.Add("forge", new JsonObject
        {
            ["n"] = (int)amount,
            ["by"] = Name(forger?.Creature)
        }));

    public static void Summoned(decimal amount, Player? summoner) => Safe(() =>
        EventLog.Add("summon", new JsonObject
        {
            ["n"] = (int)amount,
            ["by"] = Name(summoner?.Creature)
        }));

    // ---- newer events, from patches on game internals (see Capabilities) ----

    internal static void Afflicted(CardModel card) => Safe(() =>
    {
        if (Ownerless(card, nameof(Afflicted)) || !Live) return;
        EventLog.Add("aff", new JsonObject
        {
            ["card"] = CardId(card), ["instance"] = SupportTrace.ObjectId(card),
            ["targetSlot"] = Slot(CreatureOf(card)),
            ["aff"] = card.Affliction?.Id.ToString() ?? "", ["n"] = card.Affliction?.Amount ?? 0
        });
    });

    internal static void AfflictionCleared(CardModel card, AfflictionModel? was) => Safe(() =>
    {
        if (Ownerless(card, nameof(AfflictionCleared)) || !Live || was == null) return;
        EventLog.Add("aff0", new JsonObject
        {
            ["card"] = CardId(card), ["instance"] = SupportTrace.ObjectId(card),
            ["targetSlot"] = Slot(CreatureOf(card)), ["aff"] = was.Id.ToString()
        });
    });

    /// <summary>Also the downgrade's hook (<c>DowngradePatch</c>). The game upgrades ownerless copies all the time
    /// without any gameplay behind it: hovering an upgraded card's tip, the card library and its text filter.</summary>
    internal static void UpgradeChanged(CardModel card, int from) => Safe(() =>
    {
        if (Ownerless(card, nameof(UpgradeChanged)) || !Live || card.CurrentUpgradeLevel == from) return;
        EventLog.Add("upg", new JsonObject
        {
            ["card"] = CardId(card), ["instance"] = SupportTrace.ObjectId(card),
            ["targetSlot"] = Slot(CreatureOf(card)), ["from"] = from, ["to"] = card.CurrentUpgradeLevel
        });
    });

    internal static void MaxHpChanged(Creature creature, int from) => Safe(() =>
    {
        if (!Live || creature.MaxHp == from) return;
        EventLog.Add("maxhp", new JsonObject
        {
            ["c"] = Name(creature), ["targetSlot"] = Slot(creature),
            ["targetId"] = JsonValue.Create(creature.CombatId), ["from"] = from, ["to"] = creature.MaxHp
        });
    });

    /// <summary>Gold taken by an enemy (kind "stolen") or got back (kind "back"). Stolen is the real change
    /// (<c>n</c>, from the gold held before and after); back is logged at the call, as the amount asked for
    /// (<c>amount</c>) because the gain is async and hooks may still change it.</summary>
    internal static void GoldMoved(Player? player, string kind, decimal amount, int have, int? now) => Safe(() =>
    {
        JsonObject row = new()
        {
            ["targetSlot"] = Slot(player?.Creature), ["kind"] = kind, ["amount"] = (int)amount, ["have"] = have
        };
        if (now is int after) row["n"] = have - after;
        EventLog.Add("gold", row);
    });

    internal static void Fled(Creature? creature) => Safe(() =>
    {
        EventLog.Add("flee", new JsonObject { ["c"] = Name(creature), ["targetId"] = JsonValue.Create(creature?.CombatId) });
    });

    // ---- the per-turn snapshot ------------------------------------------

    /// <summary>
    /// Everything true at one moment in the fight, recorded because it is only true
    /// then: enemy HP and block, the powers standing on each side, what each enemy is
    /// about to do, the hand, the piles, the orbs, the relic counters and the potions
    /// in the bag. Deltas could be walked to reach some of this, but a snapshot cannot
    /// disagree with itself the way a chain can.
    /// </summary>
    public static void Snapshot(ICombatState state, string why) => Safe(() =>
    {
        JsonArray creatures = [];
        foreach (Creature c in state.Creatures)
        {
            JsonObject powers = [];
            foreach (PowerModel power in c.Powers)
            {
                if (power.Amount != 0) powers[power.Id.ToString()] = power.Amount;
            }
            JsonObject row = new()
            {
                ["c"] = Name(c),
                ["you"] = c.IsPlayer,
                ["slot"] = Slot(c),
                ["combatId"] = JsonValue.Create(c.CombatId),
                ["hp"] = c.CurrentHp,
                ["max"] = c.MaxHp,
                ["blk"] = c.Block,
                ["pow"] = powers
            };
            if (!c.IsPlayer && c.Monster != null)
            {
                row["move"] = c.Monster.NextMove?.Id ?? "";
                row["atk"] = c.Monster.IntendsToAttack;
            }
            creatures.Add(row);
        }

        JsonArray players = [];
        foreach (Player p in state.Players)
        {
            players.Add(new JsonObject
            {
                ["slot"] = Slot(p.Creature),
                ["en"] = p.PlayerCombatState?.Energy ?? 0,
                ["st"] = p.PlayerCombatState?.Stars ?? 0,
                ["gold"] = p.Gold,
                ["hand"] = Ids(p.PlayerCombatState?.Hand),
                ["handCost"] = HandCosts(p.PlayerCombatState?.Hand),
                ["draw"] = p.PlayerCombatState?.DrawPile?.Cards?.Count ?? 0,
                ["disc"] = p.PlayerCombatState?.DiscardPile?.Cards?.Count ?? 0,
                ["exh"] = p.PlayerCombatState?.ExhaustPile?.Cards?.Count ?? 0,
                ["orbs"] = Orbs(p),
                ["relics"] = RelicCounters(p),
                ["potions"] = PotionBag(p)
            });
        }

        EventLog.Add("snap", new JsonObject
        {
            ["why"] = why,
            ["round"] = state.RoundNumber,
            ["creatures"] = creatures,
            ["you"] = players
        });
    });

    private static JsonArray Ids(CardPile? pile)
    {
        JsonArray ids = [];
        foreach (CardModel card in pile?.Cards ?? []) ids.Add(card.Id.ToString());
        return ids;
    }

    /// <summary>Beside <c>hand</c> (ids only, kept as it was for existing readers): each card's instance and cost.</summary>
    private static JsonArray HandCosts(CardPile? pile)
    {
        JsonArray rows = [];
        foreach (CardModel card in pile?.Cards ?? [])
        {
            JsonObject row = new() { ["instance"] = SupportTrace.ObjectId(card), ["card"] = CardId(card) };
            PutCost(row, card);
            rows.Add(row);
        }
        return rows;
    }

    private static JsonArray Orbs(Player p)
    {
        JsonArray orbs = [];
        IReadOnlyList<OrbModel>? held = p.PlayerCombatState?.OrbQueue?.Orbs;
        foreach (OrbModel orb in held ?? []) orbs.Add(orb.Id.ToString());
        return orbs;
    }

    /// <summary>A relic's counter is live-only state: Pen Nib's tally, Nunchaku's
    /// count, whether a Fairy has been spent. Nothing after the fight can recover it.</summary>
    private static JsonArray RelicCounters(Player p)
    {
        JsonArray relics = [];
        foreach (RelicModel relic in p.Relics ?? [])
        {
            // DisplayAmount and IsUsedUp are each relic's own code; one that throws costs its counter, not the snapshot.
            try
            {
                relics.Add(new JsonObject
                {
                    ["id"] = relic.Id.ToString(),
                    ["n"] = relic.DisplayAmount,
                    ["used"] = relic.IsUsedUp,
                    ["state"] = relic.Status.ToString()
                });
            }
            catch (Exception e)
            {
                LogHealth.Soft("RelicCounters", e);
                relics.Add(new JsonObject { ["id"] = relic.Id.ToString(), ["n"] = null, ["used"] = null, ["state"] = null });
            }
        }
        return relics;
    }

    private static JsonArray PotionBag(Player p)
    {
        JsonArray potions = [];
        foreach (PotionModel potion in p.Potions ?? []) potions.Add(potion.Id.ToString());
        return potions;
    }
}

// ---- one patch per event point ------------------------------------------
// Parameter names must match the target's exactly: Harmony binds by name.

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
public static class EventCombatStart
{
    [HarmonyPostfix]
    public static void Postfix(IRunState runState, ICombatState combatState)
    {
        EventHooks.FightStart(runState, combatState);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCombatVictory))]
public static class EventCombatVictory
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState)
    {
        EventHooks.FightVictory(combatState);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCombatEnd))]
public static class EventCombatEnd
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState)
    {
        EventHooks.FightEnd(combatState);
        try
        {
            EventLog.Verify(runEnded: false);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Event log self-check failed: {e.Message}");     // debug only; never the game's problem
        }
        RunCheckpoint.Save();
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeSideTurnStart))]
public static class EventSideTurnStart
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState, CombatSide side)
    {
        EventHooks.SideTurnStart(combatState, side);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnStart))]
public static class EventSideTurnStarted
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState, CombatSide side)
    {
        EventHooks.SideTurnStarted(combatState, side);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPlayerTurnStart))]
public static class EventPlayerTurnStart
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState, Player player)
    {
        EventHooks.PlayerTurnStart(combatState, player);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterTakingExtraTurn))]
public static class EventExtraTurn
{
    [HarmonyPostfix]
    public static void Postfix(Player player)
    {
        EventHooks.ExtraTurn(player);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeHandDraw))]
public static class EventBeforeHandDraw
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState, Player player)
    {
        EventHooks.BeforeHandDraw(combatState, player);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterEnergyReset))]
public static class EventEnergyReset
{
    [HarmonyPostfix]
    public static void Postfix(Player player)
    {
        EventHooks.EnergyReset(player);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterEnergySpent))]
public static class EventEnergySpent
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card, int amount)
    {
        EventHooks.EnergySpent(card, amount);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterSideTurnEnd))]
public static class EventSideTurnEnd
{
    [HarmonyPostfix]
    public static void Postfix(ICombatState combatState, CombatSide side)
    {
        EventHooks.SideTurnEnd(combatState, side);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardDrawn))]
public static class EventCardDrawn
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card, bool fromHandDraw)
    {
        EventHooks.CardDrawn(card, fromHandDraw);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardPlayed))]
public static class EventCardPlayed
{
    [HarmonyPostfix]
    public static void Postfix(CardPlay cardPlay)
    {
        EventHooks.CardPlayed(cardPlay);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardDiscarded))]
public static class EventCardDiscarded
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card)
    {
        EventHooks.CardDiscarded(card);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardExhausted))]
public static class EventCardExhausted
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card, bool causedByEthereal)
    {
        EventHooks.CardExhausted(card, causedByEthereal);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardGeneratedForCombat))]
public static class EventCardGenerated
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card, Player? creator)
    {
        EventHooks.CardGenerated(card, creator);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCurrentHpChanged))]
public static class EventHpChanged
{
    [HarmonyPostfix]
    public static void Postfix(Creature creature, decimal delta)
    {
        EventHooks.HpChanged(creature, delta);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterDamageReceived))]
public static class EventDamageReceived
{
    [HarmonyPostfix]
    public static void Postfix(Creature target, DamageResult result, Creature? dealer, CardModel? cardSource)
    {
        EventHooks.DamageReceived(target, result, dealer, cardSource);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterDamageGiven))]
public static class EventDamageGiven
{
    [HarmonyPostfix]
    public static void Postfix(Creature? dealer, DamageResult results, Creature target, CardModel? cardSource)
    {
        EventHooks.DamageGiven(dealer, results, target, cardSource);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockGained))]
public static class EventBlockGained
{
    [HarmonyPostfix]
    public static void Postfix(Creature creature, decimal amount, CardModel? cardSource)
    {
        EventHooks.BlockGained(creature, amount, cardSource);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockBroken))]
public static class EventBlockBroken
{
    [HarmonyPostfix]
    public static void Postfix(Creature target, Creature breaker)
    {
        EventHooks.BlockBroken(target, breaker);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPowerAmountChanged))]
public static class EventPowerChanged
{
    [HarmonyPostfix]
    public static void Postfix(PowerModel power, decimal amount, Creature? applier, CardModel? cardSource)
    {
        EventHooks.PowerChanged(power, amount, applier, cardSource);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterOrbChanneled))]
public static class EventOrbChanneled
{
    [HarmonyPostfix]
    public static void Postfix(OrbModel orb)
    {
        EventHooks.OrbChanneled(orb);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterOrbEvoked))]
public static class EventOrbEvoked
{
    [HarmonyPostfix]
    public static void Postfix(OrbModel orb)
    {
        EventHooks.OrbEvoked(orb);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterStarsGained))]
public static class EventStarsGained
{
    [HarmonyPostfix]
    public static void Postfix(int amount)
    {
        EventHooks.StarsGained(amount);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterStarsSpent))]
public static class EventStarsSpent
{
    [HarmonyPostfix]
    public static void Postfix(int amount)
    {
        EventHooks.StarsSpent(amount);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterDeath))]
public static class EventDeath
{
    [HarmonyPostfix]
    public static void Postfix(Creature creature, bool wasRemovalPrevented)
    {
        EventHooks.Died(creature, wasRemovalPrevented);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterShuffle))]
public static class EventShuffle
{
    [HarmonyPostfix]
    public static void Postfix()
    {
        EventHooks.Shuffled();
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPotionUsed))]
public static class EventPotionUsed
{
    [HarmonyPostfix]
    public static void Postfix(PotionModel potion, Creature target)
    {
        EventHooks.PotionUsed(potion, target);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPotionProcured))]
public static class EventPotionProcured
{
    [HarmonyPostfix]
    public static void Postfix(PotionModel potion)
    {
        EventHooks.PotionProcured(potion);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPotionDiscarded))]
public static class EventPotionDiscarded
{
    [HarmonyPostfix]
    public static void Postfix(PotionModel potion)
    {
        EventHooks.PotionDiscarded(potion);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeAttack))]
public static class EventAttackStart
{
    [HarmonyPostfix]
    public static void Postfix(AttackCommand command)
    {
        EventHooks.Attacked(command, done: false);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterAttack))]
public static class EventAttackDone
{
    [HarmonyPostfix]
    public static void Postfix(AttackCommand command)
    {
        EventHooks.Attacked(command, done: true);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterBlockCleared))]
public static class EventBlockCleared
{
    [HarmonyPostfix]
    public static void Postfix(Creature creature)
    {
        EventHooks.BlockCleared(creature);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardChangedPiles))]
public static class EventCardPiles
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card, PileType oldPile)
    {
        EventHooks.CardChangedPiles(card, oldPile.ToString());
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterCardEnteredCombat))]
public static class EventCardEnteredCombat
{
    [HarmonyPostfix]
    public static void Postfix(CardModel card)
    {
        EventHooks.CardEnteredCombat(card);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterPreventingDeath))]
public static class EventDeathPrevented
{
    [HarmonyPostfix]
    public static void Postfix(AbstractModel preventer, Creature creature)
    {
        EventHooks.DeathPrevented(creature, preventer);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterDiedToDoom))]
public static class EventDiedToDoom
{
    [HarmonyPostfix]
    public static void Postfix(IReadOnlyList<Creature> creatures)
    {
        EventHooks.DiedToDoom(creatures);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterForge))]
public static class EventForge
{
    [HarmonyPostfix]
    public static void Postfix(decimal amount, Player forger)
    {
        EventHooks.Forged(amount, forger);
    }
}

[HarmonyPatch(typeof(Hook), nameof(Hook.AfterSummon))]
public static class EventSummon
{
    [HarmonyPostfix]
    public static void Postfix(decimal amount, Player summoner)
    {
        EventHooks.Summoned(amount, summoner);
    }
}
