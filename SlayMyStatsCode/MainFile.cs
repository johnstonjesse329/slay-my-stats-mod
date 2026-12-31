using System.Reflection;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

[ModInitializer(nameof(Initialize))]
public partial class MainFile : Node
{
    public const string ModId = "SlayMyStats";

    // Long enough for the game to have Steam up before the first ticket is asked for.
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    public static MegaCrit.Sts2.Core.Logging.Logger Logger { get; } = new(ModId, MegaCrit.Sts2.Core.Logging.LogType.Generic);

    /// <summary>One per endpoint in the config, each with its own queue. Empty when uploads are off.</summary>
    public static List<Uploader> Uploaders { get; } = [];

    public static void Initialize()
    {
        Harmony harmony = new(ModId);

        // Godot only calls _Ready and the like on this assembly's node classes once it has been told about them.
        try
        {
            Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(Assembly.GetExecutingAssembly());
        }
        catch (Exception e)
        {
            Logger.Error($"Couldn't register the mod's node classes: {e}");
        }

        // Patched one class at a time: a single patch that no longer fits the game's
        // assembly (a new build renaming a parameter) must not take the rest with it.
        foreach (Type type in Assembly.GetExecutingAssembly().GetTypes())
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
            try
            {
                harmony.CreateClassProcessor(type).Patch();
                Capabilities.Result(type, applied: true);
            }
            catch (Exception e)
            {
                Logger.Error($"Patch {type.Name} did not apply: {e}");
                Capabilities.Result(type, applied: false);
            }
        }
        if (MapEvents.Missing.Count > 0)
            Logger.Error($"Map events: the game no longer has {string.Join(", ", MapEvents.Missing)}; the reachable nodes are counted every frame.");

        List<string> sites = [];
        bool headless = false;
        try
        {
            Uploader.InstalledGameVersion = ModHelper.GetGameVersion();
        }
        catch (Exception e)
        {
            Logger.Error($"Couldn't read the installed game version: {e.Message}");
        }
        SteamBuild.Capture();

        // Where the mod keeps its own files: the game's per-mod storage. Anything the mod kept in the old
        // folder is copied in once (never moved or deleted).
        try
        {
            ModFiles.Use(GameStore.Open(ModId));
            ModFiles.MigrateFrom(Path.Combine(OS.GetUserDataDir(), ModId), message => Logger.Info(message));
        }
        catch (Exception e)
        {
            Logger.Error($"The mod's storage isn't available: {e}");
        }

        // Nothing below may stop the game from loading.
        try
        {
            string modDir = ModDir();
            string userDir = ModFiles.UserRoot;
            // Reads (and, if missing, creates) the player's upload settings now, so a mistake in them is reported at launch.
            UploadSettings.Read(userDir, message => Logger.Info(message));
            ModConfig? config = ModConfig.Load(userDir, modDir, message => Logger.Info(message));
            RunHealth.Enabled = ModConfig.DebugEnabled(userDir, modDir);
            CardAdvicePatch.MimicOn = ModConfig.MimicPicks(userDir, modDir);
            if (CardAdvicePatch.MimicOn) Logger.Info("Mimic picks are on (local test): the card reward suggestion copies the bot.");
            RunHealth.Log = message => Logger.Info(message);
            LogHealth.Log = message => Logger.Error(message);
            if (RunHealth.Enabled) Logger.Info("Debug is on: health checks run and their findings upload with each run.");
            // "bot_picks" (on by default) starts the network; "botnet_log" only decides whether botnet_log.jsonl is written. Both off: nothing is loaded or read.
            try
            {
                // Only an explicit false in a config file is an opt-out; a bot that isn't running for any other reason is an ERROR (BotHealth).
                BotSwitch botSwitch = ModConfig.BotPicksSwitch(userDir, modDir);
                BotHealth.Switch = botSwitch;
                BotHealth.ModVersion = Version(modDir);
                BotHealth.Info = message => Logger.Info(message);
                BotHealth.Warn = message => Logger.Warn(message);
                BotHealth.Error = message => Logger.Error(message);
                BotHealth.CharacterOf = () => MegaCrit.Sts2.Core.Runs.RunManager.Instance.DebugOnlyGetState() is { } r && MegaCrit.Sts2.Core.Context.LocalContext.GetMe(r) is { } me ? me.Character.Id.Entry : null;
                BotHealth.RunContext = () => MegaCrit.Sts2.Core.Runs.RunManager.Instance.DebugOnlyGetState() is { } run ? (run.Rng.StringSeed, run.TotalFloor) : null;
                Logger.Info($"SlayMyStats BOT CONFIG {botSwitch.Key}={(botSwitch.Enabled ? "on" : "off")} ({botSwitch.Kind}) v={BotHealth.ModVersion}");
                if (botSwitch.Problem != null) Logger.Error($"SlayMyStats BOT CONFIG PROBLEM {botSwitch.Key}: {botSwitch.Problem}");
                if (botSwitch.Kind == BotSwitchKind.Off) BotHealth.Off();
                BotNetLive.Start(botSwitch.Enabled, ModConfig.BotnetLogEnabled(userDir, modDir), Version(modDir), message => Logger.Info(message));
            }
            catch (Exception e)
            {
                BotHealth.Down("ALL", $"the bot failed to start: {e}");
            }
            // A Couch Co-op player runs as a headless second game on the host's profile: its runs must not upload.
            headless = !RunLink.UploadsAllowedFor(OS.GetCmdlineArgs().Concat(System.Environment.GetCommandLineArgs()));
            foreach ((string name, string url) in config?.Endpoints.Where(_ => !headless) ?? [])
            {
                // Separate queues, so a site that is down or says no never holds runs back from the others.
                string queueDir = Path.Combine(userDir, "queue", name);
                Uploaders.Add(new Uploader(new Uri(url), queueDir, SteamTicket.GetAsync,
                    message => Logger.Info($"[{name}] {message}"), Version(modDir),
                    () => UploadSettings.Read(userDir, message => Logger.Info(message)),
                    RunCheckpoint.Root, (path, profile, start) =>
                    {
                        if (Uploaders.Where(u => u.Wants(profile)).All(u => u.HasQueuedOrSent(start)))
                            CheckpointFile.Delete(path);
                    },
                    SiteFor(name, config!, ModConfig.StatsUrl(userDir, modDir))) { IsProd = name == "prod" });
                sites.Add(name);
            }

            // Runs a previous session couldn't send go out now, with any the site is missing from the history.
            string steamDir = Path.Combine(OS.GetUserDataDir(), "steam");
            if (!headless) _ = Task.Delay(StartupDelay).ContinueWith(_ => Uploaders.ForEach(u =>
            {
                u.Backfill(steamDir);
                u.Kick();
            }));
        }
        catch (Exception e)
        {
            Logger.Error($"Uploads are off: {e}");
        }

        // On its own, so trouble here leaves uploads alone, and the other way round.
        try
        {
            StartStats();
        }
        catch (Exception e)
        {
            Logger.Error($"In-game stats are off: {e}");
        }

        if (headless) Logger.Info("Slay My Stats loaded. Uploads are off in a headless game (a Couch Co-op player).");
        else Logger.Info($"Slay My Stats loaded. Uploads are {(Uploaders.Count == 0 ? "off" : $"on, to {string.Join(" and ", sites)}")}.");
    }

    /// <summary>Where a site's upload results are read from: its "sites" entry, else for "prod" the address of
    /// "statsUrl"; null for a site with neither.</summary>
    private static Uri? SiteFor(string name, ModConfig config, Uri? statsUrl)
    {
        if (config.Sites.TryGetValue(name, out string? text) && Uri.TryCreate(text, UriKind.Absolute, out Uri? site) &&
            site.Scheme is "https" or "http")
            return site;
        return name == "prod" && statsUrl != null ? new Uri(statsUrl.GetLeftPart(UriPartial.Authority)) : null;
    }

    /// <summary>Load the snapshot on this computer and, if any stats are switched on, ask the site for a newer
    /// one in the background.</summary>
    private static void StartStats()
    {
        string modDir = ModDir();
        string userDir = ModFiles.UserRoot;
        Action<string> log = message => Logger.Info(message);
        DisplaySettings Settings() => DisplaySettings.Read(userDir, log);

        PackStore store = new(Path.Combine(userDir, "cache"), Bundled, log, message => Logger.Error(message));
        Uri? statsUrl = ModConfig.StatsUrl(userDir, modDir);
        // A test address left in the player's config once kept the snapshot a week stale: say so, host only.
        if (statsUrl != null && !SnapshotHealth.IsDefault(statsUrl))
        {
            store.OverrideHost = statsUrl.Host;
            Logger.Error($"Stats: the snapshot address is not the built-in one; using host {statsUrl.Host}.");
        }
        store.RetryUrl = statsUrl;
        store.Load();
        // store.Load picked the advice file (downloaded or built in); CardAdvicePatch.Solves reads it from there.
        if (CardAdvicePatch.Solves == null) log("Advice: no usable solves in the advice file; card suggestions only show synergy.");
        PickStore picks = new(Path.Combine(userDir, "cache"), Bundled, log);
        picks.Load();
        CardAdvicePatch.Picks = picks;
        LiveRun.Watch(store, Settings);
        // In the background: compiles the advice code before the first screen asks for it.
        Warmup.Start(LiveRun.Settings?.CardSuggestions, picks.Current, message => Logger.Error(message));
        if (LiveRun.Settings?.Any == true && statsUrl is { } url)
        {
            _ = Task.Run(() => store.Refresh(url, new System.Net.Http.HttpClient()));
            _ = Task.Run(() => picks.Refresh(new Uri(url, PickStore.PicksFile), new System.Net.Http.HttpClient()));
        }
    }

    /// <summary>A file built into the .dll (the stats snapshot from workshop/stage.ps1, the mod's own art), or null.</summary>
    internal static byte[]? Bundled(string name)
    {
        using Stream? from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (from == null) return null;
        MemoryStream into = new();
        from.CopyTo(into);
        return into.ToArray();
    }

    /// <summary>The folder this mod was installed to: where its .dll, manifest and config sit. In the game this is
    /// the stand-in <see cref="ModFiles.ShippedRoot"/>, read through the game's mod storage.</summary>
    internal static string ModDir()
    {
        if (ModFiles.Store != null) return ModFiles.ShippedRoot;
        string? dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        if (!string.IsNullOrEmpty(dir)) return dir;

        // An assembly loaded from memory has no location; mods live in mods/<id> beside the game.
        return Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "mods", ModId);
    }

    /// <summary>The version in the manifest, so it is written down in one place.</summary>
    internal static string Version(string modDir)
    {
        try
        {
            return JsonNode.Parse(ModFiles.ReadAllText(Path.Combine(modDir, $"{ModId}.json")))?["version"]?.ToString() ?? "unknown";
        }
        catch (Exception)
        {
            return "unknown";
        }
    }
}
