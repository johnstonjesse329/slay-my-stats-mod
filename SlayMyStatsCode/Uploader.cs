using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Sends finished runs to slay-my-stats. Nothing here touches the game: a run is handed over as its JSON text,
/// parked in a queue folder on disk, and sent from a background task, so a slow or failed upload can never
/// stall the game or lose the run. Whatever is still queued goes with the next run, or the next launch.
///
/// One upload is the same two steps the site's upload page takes: ask the ingest endpoint for an upload URL
/// (proving who is playing with a Steam ticket instead of a browser sign-in), then POST the gzip'd runs, one
/// JSON object per line, straight to that URL.
///
/// Runs played unmodded before the mod was installed are backfilled: once per launch the uploader asks the site
/// which runs it already has, and queues the rest from the game's normal history, until the site has them all.
/// </summary>
public sealed class Uploader
{
    /// <summary>A Steam Web API ticket for the account that is playing. Release it once the server has answered.</summary>
    public sealed record Ticket(string SteamId, string Hex, Action Release);

    /// <summary>Steam had no ticket to give just now. Worth another try later.</summary>
    public sealed class TicketException(string message) : Exception(message);

    // The server has its own limits. These are here so that this mod, if it ever goes wrong, stops by itself
    // rather than being stopped: it gives up on a batch after a few tries, and asks at most this often.
    private const int MaxRequestsPerHour = 30;
    private const int MaxQueuedRuns = 500;
    // The size cap comes from the server with each upload URL; a batch is halved until it fits.
    private const int MaxRunsPerUpload = 500;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    // The site's upload page asks every 2 s for up to 6 min (the processing function's own limit plus a minute). A
    // game in the background asks less often and gives up sooner: the result is only a log line.
    private static readonly TimeSpan ResultPoll = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResultGiveUp = TimeSpan.FromMinutes(2);

    private enum Outcome { Sent, Retry, Stop, Hold }

    // The steam folder again when the last backfill found more missing runs than the queue had room for.
    private string? _backfillMore;

    // Every run this uploader has sent, one start time per line, kept beside the queue. A run the site took but
    // didn't keep (one its parser rejects) is never backfilled again because of it.
    private const string SentFile = "sent.txt";
    private const string ProfileKey = "slay_my_stats_profile";

    /// <summary>The game's version as installed on this computer (<c>ModHelper.GetGameVersion()</c>), sent with each run as
    /// "installed_game_version". The run's own build_id stays what the game wrote; null (the probe) sends none.</summary>
    public static string? InstalledGameVersion { get; set; }

    /// <summary>The game build this session is running, as Steam reports it, captured once per session beside
    /// <see cref="InstalledGameVersion"/>. A run is stamped with it when it is queued (or saved to its checkpoint),
    /// never when it is sent, because the player may switch branch between playing and uploading.</summary>
    public sealed record SteamBuildInfo(string Version, int BuildId, string Branch)
    {
        public JsonObject ToJson() => new() { ["version"] = Version, ["build_id"] = BuildId, ["branch"] = Branch };

        public static SteamBuildInfo? FromJson(JsonNode? node) =>
            node is JsonObject o && (string?)o["version"] is { Length: > 0 } version && (string?)o["branch"] is { } branch
            && o["build_id"] is JsonValue id && id.TryGetValue(out int buildId)
                ? new SteamBuildInfo(version, buildId, branch)
                : null;
    }

    /// <summary>This session's build, or null when Steam couldn't say (the probe sets it to fake one).</summary>
    public static SteamBuildInfo? SessionSteamBuild { get; set; }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    // The site's own address (not the ingest function's), where each upload's result file is read from; null reads none.
    private readonly Uri? _site;
    private readonly Uri _endpoint;
    private readonly string _queueDir;
    private readonly string? _checkpointRoot;
    private readonly Action<string, string, long>? _checkpointQueued;
    private readonly Func<Task<Ticket>> _getTicket;
    private readonly Action<string> _log;
    private readonly string _modVersion;
    private readonly Func<UploadSettings> _settings;
    private readonly List<DateTime> _requests = [];
    private int _running;
    private int _kickRequested;
    private bool _stopped;
    private string? _backfillFrom;

    public Uploader(Uri endpoint, string queueDir, Func<Task<Ticket>> getTicket, Action<string> log, string modVersion,
        Func<UploadSettings>? settings = null, string? checkpointRoot = null,
        Action<string, string, long>? checkpointQueued = null, Uri? site = null)
    {
        _site = site;
        _settings = settings ?? (() => new UploadSettings(true, null, true, null));
        _endpoint = endpoint;
        _queueDir = queueDir;
        _checkpointRoot = checkpointRoot;
        _checkpointQueued = checkpointQueued;
        _getTicket = getTicket;
        _log = log;
        _modVersion = modVersion;
        ModFiles.CreateDirectory(_queueDir);
    }

    private const string SlugFile = "slug.txt";
    private string? _slug;

    /// <summary>The player's slug on the site as the site last told this uploader (kept beside the queue), or null
    /// when it never has. Only ever a value <see cref="RunLink.IsSlug"/> accepts.</summary>
    public string? Slug
    {
        get
        {
            if (_slug != null) return _slug;
            try
            {
                string path = Path.Combine(_queueDir, SlugFile);
                if (ModFiles.Exists(path) && ModFiles.ReadAllText(path).Trim() is { } text && RunLink.IsSlug(text)) _slug = text;
            }
            catch (Exception e)
            {
                _log($"Couldn't read the saved site name ({e.GetType().Name}).");
            }
            return _slug;
        }
    }

    /// <summary>Whether this is the site at slay-my-stats.com (the endpoint named "prod"), the only one the run link points at.</summary>
    public bool IsProd { get; init; }

    /// <summary>Raised on whatever thread is doing the work, once per step of sending (see <see cref="UploadNote"/>), so the
    /// run-end button can follow its run. A listener that throws never disturbs the upload.</summary>
    public event Action<UploadNote>? Noted;

    private void Note(UploadNote note)
    {
        try
        {
            Noted?.Invoke(note);
        }
        catch (Exception e)
        {
            _log($"A watcher of the upload failed ({e.GetType().Name}).");
        }
    }

    /// <summary>The start times of queued runs, from their file names (a run without one is named by a random id and has none).</summary>
    private static long[] StartsOf(IEnumerable<string> paths) =>
        paths.Select(p => long.TryParse(Path.GetFileNameWithoutExtension(p), out long start) ? start : 0).Where(s => s > 0).ToArray();

    /// <summary>Whether a run played on <paramref name="profile"/> goes to the site: the config allows uploads and lists the profile.</summary>
    public bool UploadsOn(string? profile) => _settings().Allows(profile);

    private void RememberSlug(string? slug)
    {
        if (!RunLink.IsSlug(slug) || slug == _slug) return;
        _slug = slug;
        Note(new UploadNote(UploadNoteKind.Slug, [], slug));
        try
        {
            ModFiles.WriteAllText(Path.Combine(_queueDir, SlugFile), slug!);
        }
        catch (Exception e)
        {
            _log($"Couldn't save the site name ({e.GetType().Name}).");
        }
    }

    /// <summary>
    /// Park one run (the text of its .run file) in the queue. The run is rewritten onto a single line, which
    /// is what the server reads, with a note that it came from this mod and which mods were loaded: the game's
    /// own file doesn't say.
    /// </summary>
    /// <param name="mods">The loaded mods, or null for a run from history, which went unwatched: it is sent like a
    /// run uploaded from files, saying nothing about mods.</param>
    /// <param name="help">The times the player asked the question mark for help (<see cref="HelpLog"/>).</param>
    /// <param name="botHealth">The run's bot pick counts (<c>BotPicks.HealthJson</c>), or null.</param>
    /// <param name="logHealth">The event log's health block (<see cref="LogHealth.Take"/>), taken when the run ended, or the
    /// one saved in a recovered run's checkpoint. Null (a run from history, or an older checkpoint) sends none, never a guess.</param>
    /// <param name="steamBuild">The build the run was played on, for a run this session watched: this session's
    /// <see cref="SessionSteamBuild"/> for a run that just ended, or the one saved in its checkpoint for a run
    /// recovered after a restart. Null (a run from history, or an old checkpoint) sends none, never a guess.</param>
    public void Enqueue(string runJson, JsonArray? mods, JsonObject? telemetry = null, JsonArray? maps = null, string? profile = null,
        JsonArray? help = null, SteamBuildInfo? steamBuild = null, JsonObject? botHealth = null, JsonObject? logHealth = null,
        JsonArray? chests = null, JsonArray? shops = null)
    {
        JsonObject run = JsonNode.Parse(runJson)?.AsObject() ?? throw new JsonException("not a run");
        // Which profile played it, for the config's profile list when the run is sent; removed before then.
        if (profile != null) run[ProfileKey] = profile;
        if (mods != null)
        {
            JsonObject note = new() { ["version"] = _modVersion, ["mods"] = mods.DeepClone() };
            if (maps != null) note["maps"] = maps.DeepClone();
            if (HelpLog.ForUpload(help) is { } asked) note["help"] = asked;
            // Who voted for what at each multiplayer chest, and the rock paper scissors rolls (ChestLog).
            if (ChestLog.ForUpload(chests) is { } opened) note["chests"] = opened;
            // What every player's shops showed and what was bought there (ShopLog).
            if (ShopLog.ForUpload(shops) is { } shopped) note["shops"] = shopped;
            // How the bot's picks went this run (docs: BotPicks.HealthJson); counts only.
            if (botHealth != null) note["bot_health"] = botHealth.DeepClone();
            // Which stats snapshot the run was rated with, and whether it could be trusted (docs/snapshot-health.md).
            if (SnapshotHealth.RunJson() is { } health) note["health"] = health;
            // How the event log fared this run, with the debug flag on or off and whether or not a log exists (docs/log-health.md).
            if (logHealth != null) note["logHealth"] = logHealth.DeepClone();
            run["slay_my_stats_mod"] = note;
        }
        // What the deck actually did, when this session watched the run. Runs
        // from history have none: they went unwatched.
        if (telemetry != null)
        {
            run["telemetry"] = telemetry.DeepClone();
        }

        // Next to build_id, never in place of it: the version the player has installed now, which for a run
        // played before an update is not the one it was played on.
        if (!string.IsNullOrEmpty(InstalledGameVersion)) run["installed_game_version"] = InstalledGameVersion;

        // Written into the queued file now, so a later send (or a later session) can't change it.
        if (steamBuild != null && mods != null) run["steam_build"] = steamBuild.ToJson();

        string name = run["start_time"]?.ToString() ?? Guid.NewGuid().ToString("N");

        // Written whole or not at all (ModFiles does that), so a crash mid-write can't leave half a run to be sent.
        ModFiles.WriteAllText(Path.Combine(_queueDir, $"{name}.json"), run.ToJsonString());
    }

    /// <summary>
    /// Whether a run from <paramref name="profile"/> is worth queueing: not when the config's profile list leaves it
    /// out. (A broken config can't say, so the run is kept and checked again when it is sent.) A skipped run is
    /// not marked as sent, so the backfill picks it up if the list later includes it.
    /// </summary>
    public bool Wants(string? profile)
    {
        UploadSettings settings = _settings();
        return settings.Error != null || settings.Profiles == null || (profile != null && settings.Profiles.Contains(profile));
    }

    /// <summary>
    /// Queue the runs under <paramref name="steamDir"/> (the game's "steam" folder, one folder per account) that
    /// the site doesn't have. Done at the start of the next pass through the queue, ahead of sending it.
    /// </summary>
    public void Backfill(string steamDir)
    {
        _backfillFrom = steamDir;
    }

    /// <summary>Start sending the queue, if it isn't being sent already. Returns at once.</summary>
    public void Kick()
    {
        _ = Task.Run(DrainAsync);
    }

    /// <summary>Send whatever is queued, and come back when there is nothing left to try.</summary>
    public async Task DrainAsync()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            // A run that ends while an earlier one is being sent gets its own pass afterwards.
            Interlocked.Exchange(ref _kickRequested, 1);
            return;
        }

        try
        {
            async Task Backfill(string steamDir)
            {
                try
                {
                    _backfillMore = await BackfillAsync(steamDir) ? steamDir : null;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TicketException or IOException or JsonException)
                {
                    // Only the backfill waits for the next launch; the queue still goes now.
                    _backfillMore = null;
                    _log($"Couldn't check the site for missing runs ({e.GetType().Name}: {e.Message}). Trying again next launch.");
                }
            }

            // While uploads are paused the backfill waits, so it still happens once they are turned back on.
            if (!_settings().Paused && Interlocked.Exchange(ref _backfillFrom, null) is { } steamDir) await Backfill(steamDir);

            int attempt = 0;
            while (!_stopped)
            {
                List<string> batch = NextBatch();
                if (batch.Count == 0)
                {
                    // The queue is empty: if the history had more than it could hold, queue the next lot.
                    if (_backfillMore is not { } more) return;
                    await Backfill(more);
                    if (NextBatch().Count == 0) return;
                    continue;
                }

                // Taken before SendAsync trims the list: every run this pass may touch is told how it went.
                long[] tried = StartsOf(batch);
                Note(new UploadNote(UploadNoteKind.Sending, tried));
                Outcome outcome;
                try
                {
                    outcome = await SendAsync(batch);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TicketException or IOException)
                {
                    _log($"Upload didn't go through ({e.GetType().Name}: {e.Message}).");
                    outcome = Outcome.Retry;
                }

                if (outcome == Outcome.Retry) Note(new UploadNote(UploadNoteKind.Retry, tried));
                if (outcome == Outcome.Sent)
                {
                    attempt = 0;
                }
                else if (outcome == Outcome.Hold)
                {
                    Note(new UploadNote(UploadNoteKind.Held, tried));
                    return;
                }
                else if (outcome == Outcome.Stop)
                {
                    _stopped = true;
                    Note(new UploadNote(UploadNoteKind.Stopped, tried));
                    _log("Not trying again until the game is restarted. Queued runs are kept.");
                }
                else if (attempt >= RetryDelays.Length)
                {
                    _log($"Giving up for now. {batch.Count} run(s) stay queued for the next run or launch.");
                    return;
                }
                else
                {
                    await Task.Delay(RetryDelays[attempt++]);
                }
            }
        }
        catch (Exception e)
        {
            _log($"Uploader failed: {e}");
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            if (Interlocked.Exchange(ref _kickRequested, 0) == 1 && !_stopped) Kick();
        }
    }

    /// <summary>
    /// The runs in the playing account's normal profiles that the site doesn't have and this uploader hasn't sent
    /// or queued, up to what the queue has room for. Says whether any were left over for the next lot. The
    /// "modded" profiles are skipped: the game doesn't record which mods a run was played with, and runs this mod
    /// watched were sent as they ended. A history file is named by the run's start time, which is also how the
    /// site tells runs apart.
    /// </summary>
    private async Task<bool> BackfillAsync(string steamDir)
    {
        (string steamId, HashSet<long> have, _) = await SiteRunsAsync();

        string sentPath = Path.Combine(_queueDir, SentFile);
        HashSet<string> skip = ModFiles.Exists(sentPath) ? ModFiles.ReadAllLines(sentPath).ToHashSet() : [];
        string[] queued = ModFiles.GetFiles(_queueDir, "*.json");
        skip.UnionWith(queued.Select(f => Path.GetFileNameWithoutExtension(f)));

        string accountDir = Path.Combine(steamDir, steamId);
        RecoverCheckpoints(accountDir, have, skip);
        List<(long Start, string Path)> missing = (Directory.Exists(accountDir)
                ? Directory.GetFiles(accountDir, "*.run", SearchOption.AllDirectories)
                : [])
            .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "history")
            .Where(f => Path.GetRelativePath(accountDir, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0] != "modded")
            .Select(f => (Ok: long.TryParse(Path.GetFileNameWithoutExtension(f), out long start), Start: start, Path: f))
            .Where(r => r.Ok && !have.Contains(r.Start) && !skip.Contains(r.Start.ToString()))
            .Where(r => Wants(ProfileOf(accountDir, r.Path)))
            .DistinctBy(r => r.Start)
            .OrderBy(r => r.Start)
            .Select(r => (r.Start, r.Path))
            .ToList();

        int room = Math.Max(0, MaxQueuedRuns - queued.Length);
        int added = 0;
        foreach ((long _, string path) in missing.Take(room))
        {
            try
            {
                Enqueue(File.ReadAllText(path), mods: null, profile: ProfileOf(accountDir, path));
                added++;
            }
            catch (JsonException)
            {
                _log($"Skipping {Path.GetFileName(path)}: it isn't a readable run.");
            }
        }

        _log(missing.Count == 0
            ? $"The site has all {have.Count} run(s) it should; nothing to backfill."
            : $"The site is missing {missing.Count} run(s) from the game's history; queued {added}" +
              (missing.Count > room ? ", the rest once those are sent." : "."));
        return missing.Count > room;
    }

    private void RecoverCheckpoints(string accountDir, HashSet<long> have, HashSet<string> skip)
    {
        if (_checkpointRoot == null || !Directory.Exists(accountDir)) return;
        string root = Path.Combine(_checkpointRoot, Path.GetFileName(accountDir));
        if (!ModFiles.DirectoryExists(root)) return;
        foreach (string path in ModFiles.GetFiles(root, "*.json", recursive: true))
        {
            if (!long.TryParse(Path.GetFileNameWithoutExtension(path), out long start)) continue;
            string profile = Path.GetFileName(Path.GetDirectoryName(path))!;
            if (!Wants(profile)) continue;
            try
            {
                if (have.Contains(start) || skip.Contains(start.ToString()))
                {
                    _checkpointQueued?.Invoke(path, profile, start);
                    continue;
                }
                if (ModFiles.GetFiles(_queueDir, "*.json").Length >= MaxQueuedRuns) break;
                CheckpointFile.Saved checkpoint = CheckpointFile.Read(path);
                if (checkpoint.Mods is not JsonArray mods) continue;
                string? history = Directory.EnumerateFiles(accountDir, $"{start}.run", SearchOption.AllDirectories)
                    .FirstOrDefault(file => ProfileOf(accountDir, file) == profile
                        && Path.GetFileName(Path.GetDirectoryName(file)) == "history");
                if (history == null) continue;
                Enqueue(File.ReadAllText(history), mods, checkpoint.Telemetry, checkpoint.Maps, profile, checkpoint.Help, SteamBuildInfo.FromJson(checkpoint.SteamBuild), logHealth: checkpoint.LogHealth, chests: checkpoint.Chests, shops: checkpoint.Shops);
                skip.Add(start.ToString());
                _checkpointQueued?.Invoke(path, profile, start);
            }
            catch (Exception e)
            {
                _log($"Could not recover checkpoint for run {start}: {e.Message}");
            }
        }
    }

    internal bool HasQueuedOrSent(long start)
    {
        string name = start.ToString();
        string sentPath = Path.Combine(_queueDir, SentFile);
        return ModFiles.Exists(Path.Combine(_queueDir, $"{name}.json"))
            || (ModFiles.Exists(sentPath) && ModFiles.ReadAllLines(sentPath).Contains(name));
    }

    /// <summary>The profile folder a history file sits in ("profile1"), or null for one the mod can't place.</summary>
    private static string? ProfileOf(string accountDir, string file)
    {
        string first = Path.GetRelativePath(accountDir, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first.StartsWith("profile", StringComparison.OrdinalIgnoreCase) ? first : null;
    }

    /// <summary>Who is playing, and the start time of every run the site already has for them.</summary>
    private async Task<(string SteamId, HashSet<long> Runs, string? Slug)> SiteRunsAsync()
    {
        await RequestSlotAsync();
        return await FetchSiteRunsAsync();
    }

    // Lookups for the run-end button keep this many of the hour's requests free for uploads.
    private const int LookupReserve = 6;

    /// <summary>
    /// The site's slug for the player and the start time of every run it lists, for the run-end button's check that a
    /// run is really there. Never waits for a request slot (a lookup that can't go now is simply skipped) and
    /// leaves some of the hourly budget for uploads. Null means it couldn't be asked or answered: unknown, not "absent".
    /// </summary>
    public async Task<(string? Slug, HashSet<long> Runs)?> LookupRunsAsync()
    {
        try
        {
            lock (_requests)
            {
                DateTime now = DateTime.UtcNow;
                _requests.RemoveAll(t => now - t > TimeSpan.FromHours(1));
                if (_requests.Count >= MaxRequestsPerHour - LookupReserve) return null;
            }
            (_, HashSet<long> runs, string? slug) = await FetchSiteRunsAsync();
            return (slug, runs);
        }
        catch (Exception e)
        {
            _log($"Couldn't ask the site which runs it has ({e.GetType().Name}).");
            return null;
        }
    }

    private async Task<(string SteamId, HashSet<long> Runs, string? Slug)> FetchSiteRunsAsync()
    {
        Ticket ticket = await _getTicket();
        try
        {
            lock (_requests) _requests.Add(DateTime.UtcNow);
            string ask = new JsonObject { ["steamId"] = ticket.SteamId, ["ticket"] = ticket.Hex }.ToJsonString();
            Uri runsEndpoint = new(_endpoint.AbsoluteUri.TrimEnd('/') + "/runs");
            using HttpResponseMessage answer = await Http.PostAsync(runsEndpoint, new StringContent(ask, Encoding.UTF8, "application/json"));
            string text = await answer.Content.ReadAsStringAsync();
            if (!answer.IsSuccessStatusCode) throw new HttpRequestException($"{(int)answer.StatusCode} {Truncate(text)}");

            string? slug = RunLink.SlugOf(JsonNode.Parse(text));
            RememberSlug(slug);
            HashSet<long> runs = JsonNode.Parse(text)!["runs"]!.AsArray().Select(n => n!.GetValue<long>()).ToHashSet();
            return (ticket.SteamId, runs, slug);
        }
        finally
        {
            ticket.Release();
        }
    }

    /// <summary>The oldest queued runs, after dropping any beyond what the queue is allowed to hold.</summary>
    private List<string> NextBatch()
    {
        // Oldest first: a run's file is named by its start time (or, if it has none, a random id, which goes last).
        List<string> queued = ModFiles.GetFiles(_queueDir, "*.json")
            .OrderBy(f => long.TryParse(Path.GetFileNameWithoutExtension(f), out long start) ? start : long.MaxValue)
            .ThenBy(f => f, StringComparer.Ordinal).ToList();
        while (queued.Count > MaxQueuedRuns)
        {
            _log($"Queue is full; dropping {Path.GetFileName(queued[0])}. Its .run file is still in the game's history.");
            ModFiles.Delete(queued[0]);
            queued.RemoveAt(0);
        }

        return queued.Take(MaxRunsPerUpload).ToList();
    }

    /// <summary>
    /// Wait, if need be, until fewer than MaxRequestsPerHour requests were made in the last hour. A big
    /// history takes a while this way; a mod gone wrong can't ask more often than that however long it runs.
    /// </summary>
    private async Task RequestSlotAsync()
    {
        DateTime now = DateTime.UtcNow;
        TimeSpan wait;
        lock (_requests)
        {
            _requests.RemoveAll(t => now - t > TimeSpan.FromHours(1));
            if (_requests.Count < MaxRequestsPerHour) return;
            wait = _requests.Min() + TimeSpan.FromHours(1) - now + TimeSpan.FromSeconds(1);
        }
        _log($"Already asked {MaxRequestsPerHour} times in the last hour. Waiting {wait.TotalMinutes:0} min.");
        await Task.Delay(wait);
    }

    private async Task<Outcome> SendAsync(List<string> batch)
    {
        // The config is read again for every batch, so a change applies without a restart.
        UploadSettings settings = _settings();
        if (settings.Paused)
        {
            _log(settings.Error != null
                ? "The config has an error; holding the queue until it is fixed."
                : "Uploads are turned off in the config; holding the queue.");
            return Outcome.Hold;
        }

        await RequestSlotAsync();
        Ticket ticket = await _getTicket();
        try
        {
            // Each run as it will be sent: left out if its profile isn't on the list (its .run file stays in the
            // game's history and isn't marked as sent), and with partners' Steam IDs stripped if asked.
            List<(string Path, string Line)> runs = [];
            foreach (string path in batch)
            {
                string? line = Prepare(path, settings, ticket.SteamId);
                if (line == null) ModFiles.Delete(path);
                else runs.Add((path, line));
            }
            batch.Clear();
            batch.AddRange(runs.Select(r => r.Path));
            if (batch.Count == 0) return Outcome.Sent;

            lock (_requests) _requests.Add(DateTime.UtcNow);
            string ask = new JsonObject { ["steamId"] = ticket.SteamId, ["ticket"] = ticket.Hex }.ToJsonString();
            using HttpResponseMessage answer = await Http.PostAsync(_endpoint, new StringContent(ask, Encoding.UTF8, "application/json"));
            string text = await answer.Content.ReadAsStringAsync();
            if (!answer.IsSuccessStatusCode)
            {
                _log($"Server said no: {(int)answer.StatusCode} {Truncate(text)}");
                return IsWorthRetrying(answer.StatusCode) ? Outcome.Retry : Outcome.Stop;
            }

            // As many runs as fit under the server's cap: halve the batch until it compresses under it.
            JsonObject auth = JsonNode.Parse(text)!.AsObject();
            RememberSlug(RunLink.SlugOf(auth));
            long maxBytes = auth["maxBytes"]!.GetValue<long>();
            byte[] body = Gzip(string.Join('\n', runs.Select(r => r.Line)));
            while (body.Length > maxBytes && batch.Count > 1)
            {
                batch.RemoveRange(batch.Count / 2, batch.Count - batch.Count / 2);
                runs.RemoveRange(runs.Count / 2, runs.Count - runs.Count / 2);
                body = Gzip(string.Join('\n', runs.Select(r => r.Line)));
            }
            // The chest and shop logs are the newest parts of a run and must never be why a run is lost.
            // The shop log goes first, being the larger; the chest log only if the run is still too big.
            if (body.Length > maxBytes)
            {
                string line = runs[0].Line;
                List<string> left = [];
                foreach ((string key, string name) in new[] { ("shops", "shop"), ("chests", "chest") })
                {
                    if (Without(line, key) is not { } less) continue;
                    line = less;
                    left.Add(name);
                    byte[] smaller = Gzip(line);
                    if (smaller.Length > maxBytes) continue;
                    _log($"{Path.GetFileName(batch[0])} is over the size limit with its {string.Join(" and ", left)} log{(left.Count > 1 ? "s" : "")}. Sending it without.");
                    body = smaller;
                    break;
                }
            }
            if (body.Length > maxBytes)
            {
                _log($"{Path.GetFileName(batch[0])} is {body.Length} bytes compressed, over the limit. Dropping it.");
                ModFiles.Delete(batch[0]);
                return Outcome.Sent;
            }

            Uri uploadUrl = new(_endpoint, auth["url"]!.GetValue<string>());
            using HttpResponseMessage stored = await Http.PostAsync(uploadUrl, UploadForm(auth["fields"]!.AsObject(), body));
            if (!stored.IsSuccessStatusCode)
            {
                _log($"Storing the upload failed: {(int)stored.StatusCode} {Truncate(await stored.Content.ReadAsStringAsync())}");
                return Outcome.Retry;
            }

            ModFiles.AppendAllLines(Path.Combine(_queueDir, SentFile), batch.Select(p => Path.GetFileNameWithoutExtension(p)));
            long[] storedRuns = StartsOf(batch);
            foreach (string path in batch) ModFiles.Delete(path);
            string uploadId = auth["uploadId"]!.GetValue<string>();
            _log($"Uploaded {batch.Count} run(s), {body.Length} bytes, as upload {uploadId}.");
            Note(new UploadNote(UploadNoteKind.Stored, storedRuns));
            // In the background: the next upload never waits for the site to finish with this one.
            _ = Task.Run(() => ReportResultAsync(uploadId, storedRuns));
            return Outcome.Sent;
        }
        finally
        {
            ticket.Release();
        }
    }

    /// <summary>
    /// Waits for the site's result file for an upload (the one its own upload page polls) and logs what it says: how
    /// many runs were added, and which were rejected and why. Only reads and logs: nothing here changes whether the
    /// upload counts as sent, and a site with no address to read from, or no answer in time, only gets a log line.
    /// The counts are also passed on as a note, for the run-end button to hurry its next lookup.
    /// </summary>
    private async Task ReportResultAsync(string uploadId, IReadOnlyList<long> starts)
    {
        if (_site == null) return;
        try
        {
            Uri url = new(_site, $"/users/_uploads/{Uri.EscapeDataString(uploadId)}.json.gz");
            DateTime giveUp = DateTime.UtcNow + ResultGiveUp;
            while (DateTime.UtcNow < giveUp && !_stopped)
            {
                await Task.Delay(ResultPoll);
                try
                {
                    using HttpRequestMessage ask = new(HttpMethod.Get, url);
                    ask.Headers.CacheControl = new() { NoCache = true, NoStore = true };
                    using HttpResponseMessage answer = await Http.SendAsync(ask);
                    if (!answer.IsSuccessStatusCode) continue;  // 403/404 until the site has written it
                    string result = Decode(await answer.Content.ReadAsByteArrayAsync());
                    RememberSlug(UploadResult.SlugOf(result));
                    _log(UploadResult.Describe(result, uploadId));
                    if (UploadResult.Note(result, starts) is { } note) Note(note);
                    return;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException)
                {
                    // not there yet, or a blip: keep waiting
                }
            }
            _log(UploadResult.NoResult(uploadId));
        }
        catch (Exception e)
        {
            _log($"Couldn't read the site's result for upload {uploadId} ({e.GetType().Name}).");
        }
    }

    /// <summary>The result file's text: gzip'd, unless the web layer already unpacked it on the way.</summary>
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length < 2 || bytes[0] != 0x1f || bytes[1] != 0x8b) return Encoding.UTF8.GetString(bytes);
        using GZipStream gzip = new(new MemoryStream(bytes), CompressionMode.Decompress);
        using StreamReader reader = new(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// One queued run as the line to send: null if the config leaves its profile out. For a co-op run it carries
    /// whether the partners' IDs were left in; when they are stripped, every partner ID anywhere in the run (the
    /// players list, and per-floor stats such as map_point_history's player_id) becomes 0. The uploader's stays.
    /// </summary>
    private static string? Prepare(string path, UploadSettings settings, string steamId)
    {
        JsonObject run = JsonNode.Parse(ModFiles.ReadAllText(path))!.AsObject();
        string? profile = run[ProfileKey]?.GetValue<string>();
        run.Remove(ProfileKey);
        if (!settings.Allows(profile)) return null;

        if (run["players"] is JsonArray { Count: > 1 } players)
        {
            if (!settings.ShareMultiplayerIds)
            {
                HashSet<string> partners = players.OfType<JsonObject>()
                    .Select(p => p["id"]?.ToString())
                    .Where(id => !string.IsNullOrEmpty(id) && id != steamId && id != "0")
                    .ToHashSet()!;
                BlankIds(run, partners);
            }
            run["multiplayerIdsShared"] = settings.ShareMultiplayerIds;
        }
        return run.ToJsonString();
    }

    /// <summary>Replace every value in the tree equal to one of <paramref name="ids"/> (number or text) with 0.</summary>
    private static void BlankIds(JsonNode? node, HashSet<string> ids)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string key in obj.Select(kv => kv.Key).ToList())
                {
                    if (obj[key] is JsonValue v && ids.Contains(v.ToString())) obj[key] = 0;
                    else BlankIds(obj[key], ids);
                }
                break;
            case JsonArray list:
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is JsonValue v && ids.Contains(v.ToString())) list[i] = 0;
                    else BlankIds(list[i], ids);
                }
                break;
        }
    }

    /// <summary>The line without the mod's <paramref name="key"/> ("shops" or "chests"), or null when it has none.</summary>
    private static string? Without(string line, string key)
    {
        JsonObject run = JsonNode.Parse(line)!.AsObject();
        if (run["slay_my_stats_mod"] is not JsonObject note) return null;
        return note.Remove(key) ? run.ToJsonString() : null;
    }

    /// <summary>
    /// Too soon, a clash with another upload, or the server's own trouble: all worth another try. Anything else
    /// (a ticket Steam won't confirm) will get the same answer however often it's asked.
    /// </summary>
    private static bool IsWorthRetrying(HttpStatusCode status)
    {
        return status is HttpStatusCode.TooManyRequests or HttpStatusCode.Conflict || (int)status >= 500;
    }

    private static byte[] Gzip(string text)
    {
        using MemoryStream buffer = new();
        using (GZipStream gzip = new(buffer, CompressionLevel.Optimal))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// The form S3 expects for a presigned POST: every field the server handed back, exactly as given, and the
    /// file last. Built by hand because S3 is strict about a form's shape (unquoted boundary, quoted names).
    /// </summary>
    private static ByteArrayContent UploadForm(JsonObject fields, byte[] file)
    {
        string boundary = "----slaymystats" + Guid.NewGuid().ToString("N");
        using MemoryStream form = new();

        void Write(string text) => form.Write(Encoding.UTF8.GetBytes(text));

        foreach ((string name, JsonNode? value) in fields)
        {
            Write($"--{boundary}\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value!.GetValue<string>()}\r\n");
        }

        Write($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"runs.ndjson.gz\"\r\n" +
              "Content-Type: application/gzip\r\n\r\n");
        form.Write(file);
        Write($"\r\n--{boundary}--\r\n");

        ByteArrayContent content = new(form.ToArray());
        content.Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");
        return content;
    }

    private static string Truncate(string text)
    {
        return text.Length <= 300 ? text : text[..300] + "...";
    }
}
