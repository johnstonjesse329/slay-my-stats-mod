using HarmonyLib;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The game's hover tip with the mod's own words in it.</summary>
public static class ModTip
{
    // Looked up on the first tip and kept: a tip is made on every hover.
    private static System.Reflection.MethodInfo? _setTitle;

    public static IHoverTip Create(string title, string description)
    {
        // A tip's title can only come from the game's text tables, so it is replaced on a tip made from one of them.
        object tip = new HoverTip(new LocString("settings_ui", "FASTMODE"), description);
        (_setTitle ??= AccessTools.PropertySetter(typeof(HoverTip), nameof(HoverTip.Title))).Invoke(tip, [title]);
        return (IHoverTip)tip;
    }

    /// <summary>Puts <paramref name="gap"/> pixels between the columns of every table in a tip's text. RichTextLabel sizes
    /// the table to the label's width and then adds one more gap, so the label gives that much back on the right.</summary>
    public static void Spread(Godot.RichTextLabel text, int gap)
    {
        text.AddThemeConstantOverride("table_h_separation", gap);
        Godot.StyleBox style = (Godot.StyleBox)text.GetThemeStylebox("normal").Duplicate();
        style.ContentMarginRight = style.GetMargin(Godot.Side.Right) + gap;
        text.AddThemeStyleboxOverride("normal", style);
    }
}
