using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

// Records every player's shop (ShopLog), with or without the bot. Each hook is a one-off game event; the shelf is read only
// when a shop is created and after a purchase. A failure is logged, marks the entry as broken and never touches the game.

internal static class ShopHooks
{
    internal static void Broken(RunState? state, Player? player, string what, Exception e)
    {
        MainFile.Logger.Error($"Couldn't {what}: {e}");
        try
        {
            if (state != null && player != null && ShopLog.Gap(state.TotalFloor, state.GetPlayerSlotIndex(player))) RunCheckpoint.Save();
        }
        catch (Exception again)
        {
            MainFile.Logger.Error($"Couldn't mark the shop log: {again}");
        }
    }

    /// <summary>Gold changed by something other than a purchase's price; kept only inside a shop.</summary>
    internal static void GoldMoved(Player player)
    {
        RunState? state = null;
        try
        {
            state = RunManager.Instance.DebugOnlyGetState();
            if (state?.CurrentRoom is not (MerchantRoom or EventRoom { CanonicalEvent: FakeMerchant })) return;
            RunCheckpoint.EnsureLoaded();
            if (ShopLog.Moved(state.TotalFloor, state.GetPlayerSlotIndex(player), player.Gold)) RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            Broken(state, player, "note the gold change at the shop", e);
        }
    }

    /// <summary>On <see cref="RunManager.RoomEntered"/>: the gold each player has when they look at the shelf.</summary>
    internal static void RoomEntered()
    {
        RunState? state = null;
        try
        {
            state = RunManager.Instance.DebugOnlyGetState();
            // A Fake Merchant fight is the same floor; its gold is not the gold at the shelf.
            if (state?.CurrentRoom is not (MerchantRoom or EventRoom)) return;
            bool inEvent = state.CurrentRoom is EventRoom;
            bool changed = false;
            for (int seat = 0; seat < state.Players.Count; seat++) changed |= ShopLog.Gold(state.TotalFloor, seat, state.Players[seat].Gold, inEvent);
            if (changed) RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't note the gold at the shop: {e}");
            foreach (Player player in state?.Players ?? []) Broken(state, player, "note the gold at the shop", e);
        }
    }
}

/// <summary>A player's shop was created (the merchant room's for every player, or the Fake Merchant's).</summary>
[HarmonyPatch(typeof(MerchantSynchronizer), nameof(MerchantSynchronizer.SetMerchantInventory))]
public static class ShopOpenPatch
{
    [HarmonyPostfix]
    public static void Postfix(Player player, MerchantInventory inventory)
    {
        RunState? state = null;
        try
        {
            state = RunManager.Instance.DebugOnlyGetState();
            if (state == null) return;
            RunCheckpoint.EnsureLoaded();
            if (ShopLog.Open(state.TotalFloor, state.GetPlayerSlotIndex(player), player.Gold, state.CurrentRoom is EventRoom, () => ShopShelf.Read(inventory)))
                RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            ShopHooks.Broken(state, player, "record the shop", e);
        }
    }
}

/// <summary>A purchase is starting: the price, gold and item are read now, because the purchase changes all three.</summary>
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.OnTryPurchaseUnsynchronized))]
public static class ShopBuyingPatch
{
    [HarmonyPrefix]
    public static void Prefix(MerchantEntry __instance, bool ignoreCost)
    {
        RunState? state = null;
        try
        {
            state = RunManager.Instance.DebugOnlyGetState();
            if (state == null) return;
            ShopShelf.Begin(__instance, ignoreCost, state.TotalFloor, state.GetPlayerSlotIndex(__instance.Player));
        }
        catch (Exception e)
        {
            ShopLog.Cancel(__instance);
            ShopHooks.Broken(state, __instance.Player, "read the shop entry being bought", e);
        }
    }
}

/// <summary>A purchase went through and the shop has updated itself (restock, new prices). Only the buyer's shelf is read:
/// a purchase cannot reprice another player's.</summary>
[HarmonyPatch(typeof(MerchantInventory), "UpdateEntries")]
public static class ShopBoughtPatch
{
    [HarmonyPostfix]
    public static void Postfix(MerchantInventory __instance, MerchantEntry boughtEntry)
    {
        RunState? state = null;
        try
        {
            state = RunManager.Instance.DebugOnlyGetState();
            if (state == null) return;
            Player player = __instance.Player;
            RunCheckpoint.EnsureLoaded();
            if (ShopLog.Bought(state.TotalFloor, state.GetPlayerSlotIndex(player), boughtEntry, (int)boughtEntry.Id!.Value, player.Gold,
                    () => ShopShelf.Read(__instance)))
                RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            ShopHooks.Broken(state, __instance.Player, "record the shop purchase", e);
        }
    }
}

/// <summary>Gold gained: the player's gold is already updated when the game raises this.</summary>
[HarmonyPatch(typeof(Hook), nameof(Hook.AfterGoldGained))]
public static class ShopGoldGainedPatch
{
    [HarmonyPrefix]
    public static void Prefix(Player player) => ShopHooks.GoldMoved(player);
}

/// <summary>Gold lost other than spent: what is spent in a shop is the price, which the purchase records.</summary>
[HarmonyPatch(typeof(PlayerCmd), nameof(PlayerCmd.LoseGold))]
public static class ShopGoldLostPatch
{
    [HarmonyPostfix]
    public static void Postfix(Player player, GoldLossType goldLossType)
    {
        if (goldLossType != GoldLossType.Spent) ShopHooks.GoldMoved(player);
    }
}

/// <summary>Continuing after a Fake Merchant fight, the game rebuilds the event under it, with a full shelf again.</summary>
[HarmonyPatch(typeof(EventRoom), nameof(EventRoom.EnterInternal))]
public static class ShopRestorePatch
{
    [HarmonyPrefix]
    public static void Prefix(IRunState? runState, bool isRestoringRoomStackBase)
    {
        try
        {
            ShopLog.Restoring(isRestoringRoomStackBase && runState != null ? runState.TotalFloor : -1);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't tell whether the shop is being rebuilt: {e}");
        }
    }
}
