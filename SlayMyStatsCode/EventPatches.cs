using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Models;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which of the newer log fields and events this game build can still give. Their patches sit on game
/// internals (no Hook exists for them), so an update can remove one; <c>caps</c> on the fight's start event
/// lets a reader tell "did not happen" from "not recorded". The older patches are not listed here.
/// </summary>
internal static class Capabilities
{
    /// <summary>The patch classes behind each capability. One failing takes its capability off the list.</summary>
    private static readonly Dictionary<Type, string[]> Owners = new()
    {
        // pile (instance, targetSlot) and rem: RemoveFromCombat reports its cards through AfterCardChangedPiles
        // (CardPileCmd.cs:204, `to` empty), so this one patch carries both.
        [typeof(EventCardPiles)] = ["pileInst", "rem"],
        [typeof(EventPlayerTurnStart)] = ["handCost"],
        [typeof(AffInternalPatch)] = ["aff"],
        [typeof(AffClearPatch)] = ["aff"],
        [typeof(UpgradePatch)] = ["upg"],
        [typeof(DowngradePatch)] = ["upg"],
        [typeof(MaxHpPatch)] = ["maxhp"],
        [typeof(GoldLostPatch)] = ["gold"],
        [typeof(GoldGainedPatch)] = ["gold"],
        [typeof(FleePatch)] = ["flee"],
    };

    private static readonly HashSet<string> Failed = [];
    private static readonly HashSet<string> Seen = [];

    /// <summary>Called by the loader after each patch class: true applied, false did not (and the loader logged it).</summary>
    internal static void Result(Type patch, bool applied)
    {
        if (!Owners.TryGetValue(patch, out string[]? names)) return;
        foreach (string name in names)
        {
            Seen.Add(name);
            if (!applied) Failed.Add(name);
        }
        EventHooks.Caps.Clear();
        foreach (string name in Seen)
        {
            if (!Failed.Contains(name)) EventHooks.Caps.Add(name);
        }
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.AfflictInternal))]
internal static class AffInternalPatch
{
    static void Postfix(CardModel __instance) => EventHooks.Afflicted(__instance);
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.ClearAfflictionInternal))]
internal static class AffClearPatch
{
    static void Prefix(CardModel __instance, out AfflictionModel? __state) => __state = __instance.Affliction;

    static void Postfix(CardModel __instance, AfflictionModel? __state) => EventHooks.AfflictionCleared(__instance, __state);
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.UpgradeInternal))]
internal static class UpgradePatch
{
    static void Prefix(CardModel __instance, out int __state) => __state = __instance.CurrentUpgradeLevel;

    // The silent form is only DowngradeInternal re-applying levels; the downgrade logs the whole change once.
    static void Postfix(CardModel __instance, bool silent, int __state)
    {
        if (!silent) EventHooks.UpgradeChanged(__instance, __state);
    }
}

[HarmonyPatch(typeof(CardModel), nameof(CardModel.DowngradeInternal))]
internal static class DowngradePatch
{
    static void Prefix(CardModel __instance, out int __state) => __state = __instance.CurrentUpgradeLevel;

    static void Postfix(CardModel __instance, int __state) => EventHooks.UpgradeChanged(__instance, __state);
}

/// <summary>The synchronous point every max HP change ends in (CreatureCmd.LoseMaxHp and SetMaxHp are async).</summary>
[HarmonyPatch(typeof(Creature), nameof(Creature.SetMaxHpInternal))]
internal static class MaxHpPatch
{
    static void Prefix(Creature __instance, out int __state) => __state = __instance.MaxHp;

    static void Postfix(Creature __instance, int __state) => EventHooks.MaxHpChanged(__instance, __state);
}

/// <summary>LoseGold is synchronous, so the real change can be read after it.</summary>
[HarmonyPatch(typeof(PlayerCmd), nameof(PlayerCmd.LoseGold))]
internal static class GoldLostPatch
{
    static void Prefix(Player player, GoldLossType goldLossType, out int __state) =>
        __state = goldLossType == GoldLossType.Stolen ? player?.Gold ?? 0 : -1;

    static void Postfix(decimal amount, Player player, GoldLossType goldLossType, int __state)
    {
        if (goldLossType == GoldLossType.Stolen) EventHooks.GoldMoved(player, "stolen", amount, __state, player?.Gold);
    }
}

/// <summary>GainGold is async: a prefix sees the request, not the final amount.</summary>
[HarmonyPatch(typeof(PlayerCmd), nameof(PlayerCmd.GainGold))]
internal static class GoldGainedPatch
{
    static void Prefix(decimal amount, Player player, bool wasStolenBack)
    {
        if (wasStolenBack) EventHooks.GoldMoved(player, "back", amount, player?.Gold ?? 0, null);
    }
}

[HarmonyPatch(typeof(CombatState), nameof(CombatState.CreatureEscaped))]
internal static class FleePatch
{
    static void Postfix(Creature creature) => EventHooks.Fled(creature);
}
