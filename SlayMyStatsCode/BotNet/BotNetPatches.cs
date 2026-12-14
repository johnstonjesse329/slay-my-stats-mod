using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

// The botnet log's hooks (see BotNetLive). Each does nothing at all unless the service is running and ready (config key "botnet_log"), and none
// of them changes what the game does: they read, snapshot and return.

/// <summary>A card reward screen showed its cards: when it opens, and again after each Reroll.</summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
[HarmonyPriority(Priority.High)]
public static class BotNetCardScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NCardRewardSelectionScreen __instance, IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> extraOptions)
    {
        if (BotNetService.Current == null) return;
        try
        {
            BotNetLive.OnCardScreen(__instance, options, extraOptions);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Botnet log: couldn't capture the card reward screen: {e}");
        }
    }
}

/// <summary>The player took a card.</summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), "SelectCard")]
[HarmonyPriority(Priority.High)]
public static class BotNetCardChosenPatch
{
    [HarmonyPrefix]
    public static void Prefix(NCardRewardSelectionScreen __instance, NCardHolder cardHolder)
    {
        if (BotNetService.Current == null) return;
        try
        {
            if (cardHolder?.CardModel is { } card) BotNetLive.OnCardChosen(__instance, card);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Botnet log: couldn't note the card taken: {e}");
        }
    }
}

/// <summary>The player pressed one of the screen's buttons (Skip, Reroll).</summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), "OnAlternateRewardSelected")]
[HarmonyPriority(Priority.High)]
public static class BotNetAlternativeChosenPatch
{
    [HarmonyPrefix]
    public static void Prefix(NCardRewardSelectionScreen __instance, int index)
    {
        if (BotNetService.Current == null) return;
        try
        {
            BotNetLive.OnAlternativeChosen(__instance, index);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Botnet log: couldn't note the button pressed: {e}");
        }
    }
}

/// <summary>An event layout got its option buttons (every page of the event, Neow and the Ancients included).</summary>
[HarmonyPatch(typeof(NEventLayout), nameof(NEventLayout.AddOptions))]
[HarmonyPriority(Priority.High)]
public static class BotNetEventScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NEventLayout __instance)
    {
        if (BotNetService.Current == null) return;
        try
        {
            if (Traverse.Create(__instance).Field("_event").GetValue<EventModel>() is { } ev) BotNetLive.OnEventOptions(ev);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Botnet log: couldn't capture the event screen: {e}");
        }
    }
}

/// <summary>The game ran an event option.</summary>
[HarmonyPatch(typeof(EventOption), nameof(EventOption.Chosen))]
[HarmonyPriority(Priority.High)]
public static class BotNetEventChosenPatch
{
    [HarmonyPrefix]
    public static void Prefix(EventOption __instance)
    {
        if (BotNetService.Current == null) return;
        try
        {
            BotNetLive.OnEventOptionChosen(__instance);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Botnet log: couldn't note the option taken: {e}");
        }
    }
}

/// <summary>The merchant's inventory screen was set up (once per shop visit): the bot is asked about the shop before the screen's own suggestions are offered (this runs first).</summary>
[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
[HarmonyPriority(Priority.High)]
public static class BotNetShopScreenPatch
{
    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantInventory inventory)
    {
        if (BotNetService.Current == null) return;
        try
        {
            BotNetLive.OnShop(__instance, inventory);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't capture the shop screen: {e}");
        }
    }
}

/// <summary>The player starts buying a shelf entry: what it is (a card or relic or potion id, or the card removal) is read now, because a bought card is taken off the entry afterwards.</summary>
[HarmonyPatch(typeof(MerchantEntry), nameof(MerchantEntry.OnTryPurchaseUnsynchronized))]
public static class BotNetShopBuyPatch
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MerchantEntry, string> Ids = new();

    internal static string? IdOf(MerchantEntry entry) => Ids.TryGetValue(entry, out string? id) ? id : null;

    [HarmonyPrefix]
    public static void Prefix(MerchantEntry __instance)
    {
        try
        {
            string? id = __instance switch
            {
                MerchantCardEntry c when c.CreationResult != null => c.CreationResult.Card.Id.Category + "." + c.CreationResult.Card.Id.Entry,
                MerchantRelicEntry r when r.Model != null => r.Model.Id.Category + "." + r.Model.Id.Entry,
                MerchantPotionEntry p when p.Model != null => p.Model.Id.Category + "." + p.Model.Id.Entry,
                MerchantCardRemovalEntry => "CARD_REMOVAL",
                _ => null,
            };
            if (id != null) Ids.AddOrUpdate(__instance, id);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't read the shop entry being bought: {e}");
        }
    }
}

/// <summary>A purchase went through: it is "taken" in the shop's help entry for this floor.</summary>
[HarmonyPatch(typeof(NMerchantInventory), "OnPurchaseCompleted")]
public static class BotNetShopBoughtPatch
{
    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantEntry entry)
    {
        try
        {
            if (BotNetShopBuyPatch.IdOf(entry) is not { } id || MegaCrit.Sts2.Core.Runs.RunManager.Instance.DebugOnlyGetState() is not { } state) return;
            RunCheckpoint.EnsureLoaded();
            if (HelpLog.ShopBought(state.TotalFloor, id)) RunCheckpoint.Save();
            ShopAdvicePatch.Reask(__instance);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the shop purchase: {e}");
        }
    }
}
