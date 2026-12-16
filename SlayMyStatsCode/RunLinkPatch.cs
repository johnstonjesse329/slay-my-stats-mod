using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run-end screen's "View run online" button: a click opens the player's own page for the run that just ended
/// (<see cref="RunLink"/>) through <c>ModHelper.OpenLink</c>, the only way the Workshop rules allow a mod to open a
/// browser. It is greyed with a status word until the site's own runs list holds the run, and only then can be
/// clicked: the site's address for a run it doesn't have yet shows the wrong run. <see cref="RunLinkState"/> decides
/// what it says and when; this class feeds it and <see cref="RunLinkButton"/> draws it.
///
/// Flow: <see cref="RunEnded"/> (the run's history was just saved) starts a session for that run, subscribed to the
/// prod uploader's notes from then on, so nothing that happens before the screen shows is missed. When the
/// screen's active exit button (Main Menu, or Leaderboard for a Daily run) is shown and enabled, the button is added
/// beside it, and while the screen stays open the site's runs list is asked every ten seconds. Everything that
/// reaches the screen from another thread goes through the main thread and reads the state fresh, and is dropped if
/// the screen has gone. Nothing is added when uploads are off for the run's profile, there is no prod uploader (a
/// headless process has no uploaders at all), or the game's screen can't be read.
/// </summary>
[HarmonyPatch(typeof(NGameOverScreen), "AfterOverlayShown")]
public static class RunLinkPatch
{
    // The ended run's session: its state, and the uploader it listens to.
    private sealed class Session(RunLinkState state, Uploader uploader, Action<UploadNote> listener)
    {
        public RunLinkState State { get; } = state;
        public Uploader Uploader { get; } = uploader;
        public Action<UploadNote> Listener { get; } = listener;
        public CancellationTokenSource? Polling { get; set; }
    }

    private static Session? _session;
    // Bumped whenever a screen attaches or ends; a callback from an earlier one sees the number moved on and stops.
    private static int _generation;

    /// <summary>The run that just ended: start following it, if the button applies to it.</summary>
    public static void RunEnded(long start, string? profile)
    {
        try
        {
            End(_session);
            Uploader? site = MainFile.Uploaders.FirstOrDefault(u => u.IsProd);
            if (site == null || !site.UploadsOn(profile) || start <= 0) return;

            RunLinkState state = new(profile, null, start, log: m => MainFile.Logger.Info(m));
            // Subscribe first, read the slug second: a slug that arrives in between is then seen by one of the two.
            Action<UploadNote> listener = state.Apply;
            site.Noted += listener;
            _session = new Session(state, site, listener);
            state.Apply(new UploadNote(UploadNoteKind.Slug, [], site.Slug));
            state.Tick();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't start following the run for its button: {e.Message}");
        }
    }

    private static void End(Session? session)
    {
        if (session == null) return;
        session.Uploader.Noted -= session.Listener;
        session.Polling?.Cancel();
        if (_session == session) _session = null;
    }

    [HarmonyPostfix]
    public static void Postfix(NGameOverScreen __instance)
    {
        try
        {
            if (_session is not { } session) return;
            if (__instance.FindChild("SlayMyStatsRunLink", true, false) != null) return;
            RunHistory? history = AccessTools.Field(typeof(NGameOverScreen), "_history")?.GetValue(__instance) as RunHistory;
            // A screen for some other run than the one followed (or one that can't be told) gets no button.
            if (history == null || history.StartTime != session.State.Start)
            {
                MainFile.Logger.Info("Run link: the screen isn't for the run that was followed; no button.");
                return;
            }

            bool daily = history.GameMode == GameMode.Daily;
            if (AccessTools.Field(typeof(NGameOverScreen), daily ? "_leaderboardButton" : "_mainMenuButton")?.GetValue(__instance) is not NClickableControl exit)
            {
                MainFile.Logger.Info("Run link: the screen's exit button wasn't found; no button.");
                return;
            }

            int generation = ++_generation;
            RunLinkButton? button = null;
            // The screen leaving the tree ends everything started for it.
            __instance.TreeExiting += () =>
            {
                if (_generation == generation) _generation++;
                End(session);
            };

            RunLinkSnapshot Latest() => session.State.Snapshot();

            void Refresh()
            {
                if (_generation != generation || button is not { Alive: true }) return;
                RunLinkSnapshot now = Latest();
                button.Apply(now);
                button.SetShown(now.Show);
            }

            // The exit button turns on after it is shown, so look when its visibility changes (on the main thread, next
            // frame, when the enabling has happened too); and look now, in case it is already on.
            void Check()
            {
                try
                {
                    if (_generation != generation || !GodotObject.IsInstanceValid(__instance) || !GodotObject.IsInstanceValid(exit)) return;
                    if (!exit.Visible || !exit.IsEnabled) return;
                    button ??= RunLinkButton.Create(exit, Latest, Open);
                    if (button == null)
                    {
                        MainFile.Logger.Error("Run link: the game's button scene couldn't be loaded; no button.");
                        return;
                    }
                    Refresh();
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Run link: couldn't add the button: {e}");
                }
            }

            exit.VisibilityChanged += () => Callable.From(Check).CallDeferred();
            // Whatever thread changed the state, the button is updated on the main thread, from the state as it is by then.
            session.State.Changed += _ => Callable.From(() =>
            {
                try
                {
                    Refresh();
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Run link: couldn't update the button: {e.Message}");
                }
            }).CallDeferred();
            Check();

            CancellationTokenSource polling = new();
            session.Polling = polling;
            _ = Task.Run(() => PollAsync(session, polling.Token));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't set up the run button: {e}");
        }
    }

    /// <summary>
    /// While the screen is open: let the deadline pass, and when the state asks for it, ask the site for its runs list
    /// (never two at once; a failed ask is "unknown"). Stops when the run is listed, the deadline passes or the screen leaves.
    /// </summary>
    private static async Task PollAsync(Session session, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                session.State.Tick();
                if (session.State.Settled())
                {
                    session.State.Tick();   // the deadline may have passed between the two looks
                    return;
                }
                if (session.State.BeginLookup())
                {
                    (string? Slug, HashSet<long> Runs)? found = await session.Uploader.LookupRunsAsync();
                    if (stop.IsCancellationRequested) return;
                    session.State.LookupDone(found?.Slug, found?.Runs);
                }
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException)
        {
            // the screen left
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Run link: checking the site failed: {e.Message}");
        }
    }

    /// <summary>The click: one browser tab, nothing else.</summary>
    private static void Open(string url)
    {
        try
        {
            MainFile.Logger.Info("Run link: opened the run's page.");
            if (!ModHelper.OpenLink(url)) MainFile.Logger.Info("The game didn't open the run link.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't open the run link: {e.Message}");
        }
    }
}
