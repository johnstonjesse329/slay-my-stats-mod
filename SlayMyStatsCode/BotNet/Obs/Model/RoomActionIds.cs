using System;
using System.Text;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// What a legal action of the screens built by <see cref="BotScreen"/> (event, map, rest, reward, treasure, bundle) is, as the three strings
/// the bot-pick contract carries: Kind ("event_option", "map_node", "rest_option", "reward", "treasure", "skip", "confirm", "card_select",
/// "potion"), Id and Slot (the ordinal on screen). Every Id is limited to [A-Za-z0-9_.-], at most 80 characters (the site's upload check).
/// A map node is "x_y" with x = column and y = row. Kinds the contract does not list (potion actions, bundle, a rest or event PROCEED) are drafts.
/// </summary>
public static class RoomActionIds
{
    /// <summary>The upload-safe form of an id: every character outside [A-Za-z0-9_.-] becomes '_', cut to 80 characters.</summary>
    public static string Safe(string? id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        var sb = new StringBuilder(Math.Min(id.Length, 80));
        foreach (char c in id)
        {
            if (sb.Length == 80) break;
            sb.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '.' or '-' ? c : '_');
        }
        return sb.ToString();
    }

    public static (string Kind, string Id, int Slot) Decode(BotScreen screen, int actionIndex)
    {
        LegalAction a = screen.Actions[actionIndex];
        GameRef s = a.Source;
        switch (a.Verb)
        {
            case Verb.Travel:
                return ("map_node", s.MapPoint.coord.col + "_" + s.MapPoint.coord.row, s.Index);
            case Verb.Skip:
                return ("skip", "SKIP", 0);
            case Verb.UsePotion:
                return ("potion", Safe("USE.POTION." + s.PotionOwner.PotionSlots[s.Index]?.Id.Entry), s.Index);
            case Verb.DiscardPotion:
                return ("potion", Safe("DISCARD.POTION." + s.PotionOwner.PotionSlots[s.Index]?.Id.Entry), s.Index);
            case Verb.Proceed:
                // the reward screen's proceed button is its skip while rewards are left
                return screen.Kind == DecisionKind.Reward ? ("skip", "SKIP", 0) : ("confirm", "PROCEED", 0);
            case Verb.ChooseOption:
                switch (s.Kind)
                {
                    case RefKind.EventOption:
                        return ("event_option", Safe(s.EventOption.Relic?.Id.Entry ?? s.EventOption.TextKey), s.Index);
                    case RefKind.RestOption:
                        return ("rest_option", Safe(s.RestOption.OptionId), s.Index);
                    case RefKind.Reward:
                        return ("reward", Safe(RewardId(s.Reward)), s.Index);
                    case RefKind.TreasureRelic:
                        return ("treasure", Safe(((RelicModel)s.Object!).Id.Entry), s.Index);
                    case RefKind.Bundle:
                        return ("card_select", "BUNDLE_" + s.Index, s.Index);
                }
                break;
        }
        return (a.Verb.ToString(), s.Kind.ToString(), s.Index);
    }

    private static string RewardId(Reward r) => r switch
    {
        RelicReward { Relic: { } relic } => relic.Id.Entry,
        PotionReward { Potion: { } potion } => potion.Id.Entry,
        _ => ((MegaCrit.Sts2.Core.Rewards.RewardType)BotNetAccess.RewardType(r)).ToString().ToUpperInvariant(),
    };
}
