using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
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
