using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.InspectScreens;
using MegaCrit.Sts2.Core.Nodes.Screens.RelicCollection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Adds a tip with a card's or relic's win and pick rate, and how it connects to the player's deck and relics, to
/// the game's own tips, during a run, wherever one is chosen or looked through: rewards, shop, relic choices and
/// card grids such as the deck view, and on owned relics in the top bar and the relic inspect screen. Cards in
/// hand are left alone. With no run, the compendium's card library, relic collection and relic inspect screen
/// get the rates alone, solo and multiplayer both. Event options get how often they're taken and the win rate
/// after taking them.
/// </summary>
[HarmonyPatch(typeof(NHoverTipSet), "Init")]
public static class CardTipPatch
{
    private const int MaxNames = 3;

    [HarmonyPrefix]
    public static void Prefix(Control owner, ref IEnumerable<IHoverTip> hoverTips)
    {
        try
        {
            if (Collected(owner) is { } collected)
            {
                if (CompendiumWords(collected) is { } words)
                    hoverTips = hoverTips.Append(ModTip.Create("Slay My Stats", words)).ToList();
                return;
            }
            if (!RunManager.Instance.IsInProgress) return;
            AbstractModel? model = Offered(owner);
            NEventOptionButton? button = owner as NEventOptionButton;
            if (model == null && button == null) return;
            if (LiveRun.Settings is not { } settings || LiveRun.Pack is not { } pack) return;
            List<string> blocks = [];
            bool multiplayer = RunManager.Instance.DebugOnlyGetState()?.Players.Count > 1;
            // An event choice's own rates stand in for those of the relic it gives.
            if (settings.EventStats && button?.Option is { } option &&
                EventRates.Of(pack.Data, multiplayer, button.Event.Id.ToString(), option.HistoryName.LocEntryKey,
                    button.Event.CurrentOptions.Select(o => o.HistoryName.LocEntryKey))
                    is { } choice)
                blocks.Add(Words(choice));
            else if (model != null && settings.CardStats &&
                Rates.Of(pack.Data, multiplayer, model.Id.ToString(), model is RelicModel,
                    RunManager.Instance.DebugOnlyGetState()?.CurrentActIndex + 1) is { } rates)
                blocks.Add(Words(rates));
            if (model != null && settings.SynergyHints && pack.Synergy is { } table && LiveRun.Synergy(table, model) is { } synergy)
                blocks.Add(Words(synergy));
            if (blocks.Count == 0) return;
            hoverTips = hoverTips.Append(ModTip.Create("Slay My Stats", string.Join("\n\n", blocks))).ToList();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't add a stats tip: {e}");
        }
    }

    /// <summary>The card or relic a tip's owner is showing in the compendium. A relic not yet unlocked or seen
    /// stays a mystery; the game makes no tip for such a card.</summary>
    private static AbstractModel? Collected(Control owner) => owner switch
    {
        NGridCardHolder holder when InCardLibrary(holder) => holder.CardModel,
        NRelicCollectionEntry { ModelVisibility: ModelVisibility.Visible } entry => entry.relic,
        NInspectRelicScreen screen when !RunManager.Instance.IsInProgress => Inspected(screen),
        _ => null,
    };

    private static bool InCardLibrary(Node node)
    {
        for (Node? parent = node.GetParent(); parent != null; parent = parent.GetParent())
            if (parent is NCardLibraryGrid) return true;
        return false;
    }

    /// <summary>With no run to say which applies, both. Null when there is nothing to show.</summary>
    private static string? CompendiumWords(AbstractModel model)
    {
        if (LiveRun.Settings is not { CardStats: true } || LiveRun.LatestPack is not { } pack) return null;
        List<string> blocks = [];
        foreach ((string heading, bool multiplayer) in new[] { ("Solo", false), ("Multiplayer", true) })
        {
            if (Rates.Of(pack.Data, multiplayer, model.Id.ToString(), model is RelicModel) is { } rates)
                blocks.Add($"[gold]{heading}[/gold]\n{Words(rates)}");
        }
        return blocks.Count == 0 ? null : string.Join("\n\n", blocks);
    }

    /// <summary>The card or relic a tip's owner is showing, for the owners that get stats during a run.</summary>
    private static AbstractModel? Offered(Control owner) => owner switch
    {
        NGridCardHolder holder => holder.CardModel,
        NMerchantCard card => (card.Entry as MegaCrit.Sts2.Core.Entities.Merchant.MerchantCardEntry)?.CreationResult?.Card,
        NMerchantRelic relic => (relic.Entry as MegaCrit.Sts2.Core.Entities.Merchant.MerchantRelicEntry)?.Model,
        NRelicBasicHolder holder => holder.Relic?.Model,
        NRelicInventoryHolder holder => holder.Relic?.Model,
        NInspectRelicScreen screen => Inspected(screen),
        NTreasureRoomRelicHolder holder => holder.Relic?.Model,
        NRewardButton { Reward: RelicReward reward } => reward.Relic,
        NEventOptionButton button => button.Option?.Relic,
        _ => null,
    };

    /// <summary>The relic the inspect screen is on.</summary>
    private static AbstractModel? Inspected(NInspectRelicScreen screen)
    {
        var relics = Traverse.Create(screen).Field("_relics").GetValue<IReadOnlyList<RelicModel>>();
        int index = Traverse.Create(screen).Field("_index").GetValue<int>();
        return relics != null && index >= 0 && index < relics.Count ? relics[index] : null;
    }

    private static string Words(Rates rates)
    {
        List<string> lines = [];
        if (rates.Win is { } win) lines.Add($"Win rate: [blue]{win}%[/blue]");
        if (rates.Pick is { } pick) lines.Add($"Pick rate: [blue]{pick}%[/blue]");
        if (rates.ActPick is { } actPick) lines.Add($"Act {rates.Act} pick rate: [blue]{actPick}%[/blue]");
        return string.Join("\n", lines);
    }

    private static string Words(EventRates rates)
    {
        string win = $"Win rate: [blue]{rates.Win}%[/blue] ({rates.Taken} taken)";
        return rates.Pick is { } pick ? $"Pick rate: [blue]{pick}%[/blue]\n{win}" : win;
    }

    private static string Words(Synergy synergy)
    {
        List<string> lines =
        [
            .. synergy.Wants.Select(l => LinkWords("Wants", l)),
            .. synergy.Gives.Select(l => LinkWords("Gives", l)),
        ];
        lines.AddRange(synergy.Archetypes.Select(InDeck));
        return string.Join("\n", lines);
    }

    private static string LinkWords(string direction, SynergyLink link) =>
        $"{direction} [gold]{link.Key}[/gold]\n[indent]{Names(link.Names)}[/indent]";

    /// <summary>Show the archetype's card count, followed by its matching cards.</summary>
    private static string InDeck(SynergyLink archetype)
    {
        string heading = $"[gold]{archetype.Key}[/gold] in deck: [blue]{archetype.Names.Count}[/blue]";
        if (archetype.Names.Count == 0) return heading;
        List<string> names = archetype.Names.GroupBy(n => n)
            .Select(g => g.Count() == 1 ? g.Key : $"{g.Key} x{g.Count()}").ToList();
        return $"{heading}\n[indent]{Names(names)}[/indent]";
    }

    private static string Names(IReadOnlyList<string> names) => names.Count <= MaxNames
        ? string.Join(", ", names)
        : $"{string.Join(", ", names.Take(MaxNames))}, +{names.Count - MaxNames} more";
}
