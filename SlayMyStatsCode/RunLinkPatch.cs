using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.addons.mega_text;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run-end screen's one extra line, "See this run on slay-my-stats.com": a click opens the player's own page
/// for the run (<see cref="RunLink"/>) through <c>ModHelper.OpenLink</c>, the only way the Workshop rules allow a
/// mod to open a browser. It shows only when uploads are on for the run's profile and the site has told the mod
/// the player's slug; otherwise nothing is added. The text borrows the screen's own font and colours, no art.
/// </summary>
[HarmonyPatch(typeof(NGameOverScreen), "AfterOverlayShown")]
public static class RunLinkPatch
{
    private const string LabelName = "SlayMyStatsRunLink";

    // The run that just ended, set by RunEndPatch (the screen's own history is preferred when it can be read).
    private static long _endedStart;
    private static string? _endedProfile;

    public static void RunEnded(long start, string? profile)
    {
        _endedStart = start;
        _endedProfile = profile;
    }

    [HarmonyPostfix]
    public static void Postfix(NGameOverScreen __instance)
    {
        try
        {
            if (__instance.GetNodeOrNull(LabelName) != null) return;
            Uploader? site = MainFile.Uploaders.FirstOrDefault(u => u.IsProd);
            if (site == null || !RunLink.ShouldShow(site.UploadsOn(_endedProfile), site.Slug)) return;

            Label label = new()
            {
                Name = LabelName,
                Text = RunLink.Text,
                MouseFilter = Control.MouseFilterEnum.Stop,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            // The screen's own text look: the death quote's font, the hint colour while idle, bright on hover.
            Color idle = new(0.85f, 0.8f, 0.65f), hover = new(1f, 0.95f, 0.75f);
            if (AccessTools.Field(typeof(NGameOverScreen), "_discoveryLabel")?.GetValue(__instance) is MegaLabel source
                && source.GetThemeFont("font") is { } font)
                label.AddThemeFontOverride("font", font);
            label.AddThemeFontSizeOverride("font_size", 24);
            label.AddThemeColorOverride("font_color", idle);
            label.MouseEntered += () => label.AddThemeColorOverride("font_color", hover);
            label.MouseExited += () => label.AddThemeColorOverride("font_color", idle);
            label.GuiInput += input =>
            {
                if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                {
                    label.AcceptEvent();
                    Open(__instance);
                }
            };
            label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomWide);
            label.OffsetTop = -56;
            label.OffsetBottom = -16;
            __instance.AddChild(label);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't add the run link: {e.Message}");
        }
    }

    private static void Open(NGameOverScreen screen)
    {
        try
        {
            long start = _endedStart;
            if (AccessTools.Field(typeof(NGameOverScreen), "_history")?.GetValue(screen) is MegaCrit.Sts2.Core.Runs.RunHistory h && h.StartTime > 0)
                start = h.StartTime;
            Uploader? site = MainFile.Uploaders.FirstOrDefault(u => u.IsProd);
            string? url = RunLink.Url(site?.Slug, start);
            if (url == null) return;
            if (!ModHelper.OpenLink(url)) MainFile.Logger.Info("The game didn't open the run link.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't open the run link: {e.Message}");
        }
    }
}
