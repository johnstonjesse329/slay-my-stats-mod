using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The snapshot in use: the pack, its synergy data if any could be had, and where it came from.</summary>
public sealed record StatsPack(PackData Data, JsonObject? Synergy, string Source);

/// <summary>
/// The in-game stats snapshot on this computer. <see cref="Load"/> takes the newer of the copy downloaded before
/// (in the cache folder) and the one shipped inside the mod; <see cref="Refresh"/> asks the site once, at launch,
/// for a newer one, and the synergy file and advice file (card-suggestion data, see <see cref="AdviceFile"/>) it names.
/// Anything wrong with a download leaves what was already there. Nothing here throws to the caller, and no Godot
/// or game code.
/// </summary>
public sealed class PackStore
{
    public const string PackFile = "pack.json.gz";
    public const string EtagFile = "pack.etag";
    public const int MaxDownload = 5 * 1024 * 1024;
    public const int MaxUnzipped = 20 * 1024 * 1024;

    // Only a name like this is ever turned into a file path or an address.
    private static readonly Regex SynergyName = new(@"^synergy\.([0-9a-f]{10})\.json\z");
    private static readonly Regex AdviceName = new(@"^advice\.([0-9a-f]{10})\.json\z");

    private readonly string _folder;
    private readonly Func<string, byte[]?> _bundled;
    private readonly Action<string> _log;
    private readonly Action<string> _logError;
    private volatile StatsPack? _current;

    /// <summary>The snapshot is retried this often at most while a session lasts (see <see cref="RetryIfDue"/>).</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(30);
    public const string HealthFile = "pack.health.json";

    private readonly List<string> _healed = [];
    private string _lastUpdate = "none", _kind = "none", _error = "";
    private int _status, _failures, _running;
    private bool _pending;
    private DateTimeOffset? _lastAttempt;
    private string _contentId = "";
    private string? _etag;
    private string _source = "none";
    private long? _built;

    /// <summary>The time, for tests to move.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>The host of a stats address that isn't the built-in one; set before <see cref="Load"/>.</summary>
    public string? OverrideHost { get; set; }

    /// <summary>How the snapshot stands after the last load or update attempt.</summary>
    public SnapshotRecord? Health { get; private set; }

    /// <param name="bundled">A file shipped inside the mod, by name (<see cref="PackFile"/> or "synergy.json"),
    /// or null.</param>
    /// <param name="logError">Where an unhealthy snapshot is reported; the ordinary log by default.</param>
    public PackStore(string cacheFolder, Func<string, byte[]?> bundled, Action<string> log, Action<string>? logError = null)
    {
        _folder = cacheFolder;
        _bundled = bundled;
        _log = log;
        _logError = logError ?? log;
        ReadFailureState();
    }

    /// <summary>The newest good snapshot, or null with none. A run holds on to the one it started with.</summary>
    public StatsPack? Current => _current;

    public StatsPack? Load()
    {
        (PackData? cached, byte[]? cachedBytes) = ReadCachedPack();
        byte[]? shippedBytes = _bundled(PackFile);
        PackData? shipped = Parse(shippedBytes, "the shipped snapshot");
        PackData? pack = cached != null && (shipped == null || cached.Built >= shipped.Built) ? cached : shipped;
        _current = pack == null
            ? null
            : new StatsPack(pack, Synergy(pack.Synergy), pack == cached ? "downloaded" : "shipped");
        _source = _current?.Source ?? "none";
        _built = pack?.Built;
        byte[]? chosen = pack == null ? null : pack == cached ? cachedBytes : shippedBytes;
        _contentId = chosen == null ? "" : Id(chosen);
        _etag = pack != null && pack == cached ? ReadEtag() : null;
        Fallbacks.Record("snapshot", _source, _contentId == "" ? "-" : _contentId);
        _log(_current == null
            ? "Stats: no snapshot on this computer."
            : $"Stats: using the {Describe(_current)}.");
        AdviceFile advice = ChooseAdvice(pack?.Advice);
        Advice.Use(advice);
        _log($"Advice: using {advice.Label}.");
        Assess();
        return _current;
    }

    /// <summary>First 10 hex digits of the SHA-256 of the bytes: the id a file is told apart by.</summary>
    internal static string Id(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..10].ToLowerInvariant();

    /// <summary>The cached pack and its bytes. A file that is there but unusable is renamed to
    /// <c>pack.json.gz.bad</c> (the newest one kept), with its ETag, so the next update downloads a clean copy.</summary>
    private (PackData?, byte[]?) ReadCachedPack()
    {
        byte[]? bytes = ReadCached(PackFile);
        PackData? pack = Parse(bytes, "the downloaded snapshot");
        if (bytes != null && pack == null)
        {
            Quarantine(PackFile, PackFile + ".bad", "pack");
            File.Delete(Path.Combine(_folder, EtagFile));
            return (null, null);
        }
        return (pack, bytes);
    }

    /// <summary>Move an unusable cache file aside (never deleted): one <c>.bad</c> per kind, the newest.</summary>
    private void Quarantine(string name, string badName, string kind)
    {
        try
        {
            File.Move(Path.Combine(_folder, name), Path.Combine(_folder, badName), overwrite: true);
            if (!_healed.Contains(kind)) _healed.Add(kind);
            _logError($"Stats: the downloaded {kind} file {name} was unusable; moved aside as {badName}, using what is shipped.");
        }
        catch (Exception e)
        {
            _log($"Stats: couldn't move {name} aside ({e.GetType().Name}).");
        }
    }

    /// <summary>Work out the health record, keep it in <see cref="Health"/> and <see cref="SnapshotHealth.Latest"/>,
    /// and say so at error level when it can't be trusted.</summary>
    private void Assess()
    {
        SnapshotRecord record = new(_source, _built, _contentId, _etag, _lastUpdate, _kind, _status, _error, _failures,
            OverrideHost, _healed.ToList(), Clock().ToUnixTimeSeconds());
        Health = record;
        SnapshotHealth.Latest = record;
        if (SnapshotHealth.Unhealthy(record)) _logError(SnapshotHealth.LogLine(record));
    }

    /// <summary>The failure state kept across restarts: how many updates in a row failed, and the last reason.</summary>
    private void ReadFailureState()
    {
        try
        {
            if (ReadCached(HealthFile) is not { } bytes || JsonNode.Parse(bytes) is not JsonObject o) return;
            _failures = Math.Clamp(o["failures"]?.GetValue<int>() ?? 0, 0, 1_000_000);
            if (_failures == 0) return;
            _lastUpdate = "failed";
            _kind = Word(o["kind"]?.GetValue<string>());
            _status = o["status"]?.GetValue<int>() ?? 0;
            _error = (o["error"]?.GetValue<string>() ?? "").Left(60);
        }
        catch (Exception)
        {
            // an unreadable record counts as none
        }
    }

    private void WriteFailureState()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            Write(HealthFile, System.Text.Encoding.UTF8.GetBytes(new JsonObject
            {
                ["failures"] = _failures, ["kind"] = _kind, ["status"] = _status, ["error"] = _error
            }.ToJsonString()));
        }
        catch (Exception)
        {
            // the count is for the owner's report; never worth failing a launch
        }
    }

    private static string Word(string? kind) =>
        kind is "offline" or "http" or "bad-data" or "override" ? kind : "bad-data";

    /// <summary>Which of the four kinds an update failure is, and the status for "http".</summary>
    internal static (string Kind, int Status) Classify(Exception e) => e switch
    {
        HttpRequestException { StatusCode: { } code } => ("http", (int)code),
        HttpRequestException or System.Net.Sockets.SocketException or OperationCanceledException => ("offline", 0),
        _ => ("bad-data", 0)
    };

    /// <summary>The advice file to use: among the usable ones (the one the pack names, older cached ones, the one
    /// built into the mod) the highest revision, the downloaded one on a tie. Never null.</summary>
    /// <param name="name">The advice file the pack names, or null.</param>
    public AdviceFile ChooseAdvice(string? name)
    {
        List<AdviceFile> candidates = [];
        if (name != null && AdviceName.IsMatch(name) && TryAdvice(name) is { } named)
            candidates.Add(named);
        foreach (string file in CachedAdvices().OrderByDescending(f => f, StringComparer.Ordinal))
        {
            string cachedName = Path.GetFileName(file);
            if (cachedName != name && TryAdvice(cachedName) is { } older)
                candidates.Add(older);
        }
        AdviceFile chosen = Advice.Choose(Advice.Builtin, candidates);
        Fallbacks.Record("advice",
            ReferenceEquals(chosen, Advice.Builtin) ? "built-in" : chosen.Label == name ? "pack-named" : "cached-older",
            $"{chosen.Label}@{chosen.Rev}");
        return chosen;
    }

    /// <summary>A cached advice file that is usable; one that is there but isn't is renamed aside.</summary>
    private AdviceFile? TryAdvice(string name)
    {
        byte[]? bytes = ReadCached(name);
        AdviceFile? file = ParseAdvice(bytes, name);
        if (bytes != null && file == null) Quarantine(name, "advice.bad", "advice");
        return file;
    }

    private JsonObject? TrySynergy(string name)
    {
        byte[]? bytes = ReadCached(name);
        JsonObject? file = ParseSynergy(bytes, name);
        if (bytes != null && file == null) Quarantine(name, "synergy.bad", "synergy");
        return file;
    }

    /// <summary>Whether <see cref="RetryIfDue"/> would try now: the last update failed, none is running, and the
    /// last attempt was at least <see cref="RetryEvery"/> ago.</summary>
    public bool RetryDue =>
        _lastUpdate == "failed" && Volatile.Read(ref _running) == 0 &&
        (_lastAttempt == null || Clock() - _lastAttempt >= RetryEvery);

    /// <summary>Where <see cref="OnRunStart"/> retries; null (no stats switched on) retries nothing.</summary>
    public Uri? RetryUrl { get; set; }

    /// <summary>What the game calls when a run starts: <see cref="RetryIfDue"/> with the configured address.</summary>
    public Task? OnRunStart() => RetryIfDue(RetryUrl, () => new HttpClient());

    /// <summary>Called when a run starts: first takes up a snapshot a retry fetched, then, if due, starts one more
    /// update in the background (never on the caller's thread). A retry that succeeds is loaded at the next run
    /// start, so a run keeps the snapshot and advice it began with. Null when nothing was started.</summary>
    public Task? RetryIfDue(Uri? url, Func<HttpClient> http, TimeSpan? timeout = null)
    {
        if (_pending)
        {
            _pending = false;
            Load();
        }
        if (url == null || !RetryDue) return null;
        return Task.Run(async () =>
        {
            using HttpClient client = http();
            await Refresh(url, client, timeout, deferLoad: true);
        });
    }

    /// <summary>Download the snapshot if the site's differs from the cached one, then any synergy file it names
    /// that isn't here yet.</summary>
    /// <param name="deferLoad">Keep using the loaded snapshot until <see cref="RetryIfDue"/> next runs.</param>
    public async Task Refresh(Uri url, HttpClient http, TimeSpan? timeout = null, bool deferLoad = false)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            _lastAttempt = Clock();
            bool fresh = false;
            TimeSpan limit = timeout ?? TimeSpan.FromSeconds(10);
            try
            {
                Directory.CreateDirectory(_folder);
                PackData? cached = ReadCachedPack().Item1;
                // Without a good copy the ETag is worthless: the site would answer "not changed" for good.
                string? etag = cached == null ? null : ReadEtag();

                using (CancellationTokenSource stop = new(limit))
                using (HttpRequestMessage request = new(HttpMethod.Get, url))
                {
                    if (etag != null && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue? tag))
                        request.Headers.IfNoneMatch.Add(tag);
                    using HttpResponseMessage response =
                        await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
                    if (response.StatusCode == HttpStatusCode.NotModified)
                    {
                        _log("Stats: the snapshot hasn't changed.");
                    }
                    else
                    {
                        if (response.StatusCode != HttpStatusCode.OK)
                            throw new HttpRequestException($"the site answered {(int)response.StatusCode}", null, response.StatusCode);
                        byte[] body = await ReadLimited(response.Content, stop.Token);
                        cached = Parse(body, "the download") ?? throw new InvalidDataException("the download isn't usable");
                        // The old ETag goes first, so it is never left beside a newer pack.
                        File.Delete(Path.Combine(_folder, EtagFile));
                        Write(PackFile, body);
                        if (response.Headers.ETag is { } newTag) Write(EtagFile, System.Text.Encoding.UTF8.GetBytes(newTag.ToString()));
                        fresh = true;
                        _log($"Stats: downloaded the snapshot built {Date(cached.Built)}.");
                    }
                }

                // Its own failures are logged there: a bad advice file never stops the synergy one.
                if (cached?.Advice is { } adviceName) await FetchAdvice(new Uri(url, adviceName), adviceName, http, limit);
                if (cached?.Synergy is { } name) await FetchSynergy(new Uri(url, name), name, http, limit);
                _lastUpdate = "ok";
                _kind = "none";
                _status = 0;
                _error = "";
                _failures = 0;
            }
            catch (Exception e)
            {
                (string kind, int status) = Classify(e);
                _lastUpdate = "failed";
                _kind = OverrideHost != null ? "override" : kind;
                _status = status;
                _error = $"{kind}{(status != 0 ? " " + status : "")} {e.GetType().Name} {url.Host}".Left(60);
                _failures = Math.Min(_failures + 1, 1_000_000);
                _log($"Stats: couldn't update the snapshot ({(e is OperationCanceledException ? "it took too long" : e.Message)}).");
            }
            WriteFailureState();

            if (deferLoad && fresh) _pending = true;
            if (deferLoad && fresh) Assess();
            else Load();
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task FetchSynergy(Uri url, string name, HttpClient http, TimeSpan limit)
    {
        if (!SynergyName.IsMatch(name) || TrySynergy(name) != null) return;
        using CancellationTokenSource stop = new(limit);
        using HttpResponseMessage response =
            await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"the site answered {(int)response.StatusCode} for {name}", null, response.StatusCode);
        byte[] body = await ReadLimited(response.Content, stop.Token);
        if (ParseSynergy(body, name) == null) throw new InvalidDataException($"{name} isn't usable");
        Write(name, body);
        _log($"Stats: downloaded {name}.");
        // Only the one in use is kept.
        foreach (string old in CachedSynergies().Where(f => Path.GetFileName(f) != name))
            File.Delete(old);
    }

    /// <summary>Downloads the named advice file unless it is here already. Any trouble is one log line and leaves
    /// the files already here, the mod's own included, in use.</summary>
    private async Task FetchAdvice(Uri url, string name, HttpClient http, TimeSpan limit)
    {
        try
        {
            if (!AdviceName.IsMatch(name) || TryAdvice(name) != null) return;
            using CancellationTokenSource stop = new(limit);
            using HttpResponseMessage response =
                await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stop.Token);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException($"the site answered {(int)response.StatusCode}", null, response.StatusCode);
            byte[] body = await ReadLimited(response.Content, stop.Token);
            if (ParseAdvice(body, name) == null) throw new InvalidDataException("it isn't usable");
            Write(name, body);
            _log($"Advice: downloaded {name}.");
            // Only the one in use is kept.
            foreach (string old in CachedAdvices().Where(f => Path.GetFileName(f) != name))
                File.Delete(old);
        }
        catch (Exception e)
        {
            _log($"Advice: couldn't use {name} ({(e is OperationCanceledException ? "it took too long" : e.Message)}); keeping what is here.");
        }
    }

    /// <summary>The named synergy data; failing that, whatever older copy there is, since the game data it
    /// describes changes only with game patches.</summary>
    private JsonObject? Synergy(string? name)
    {
        if (name == null)
        {
            Fallbacks.Record("synergy", "none", "-");
            return null;
        }
        byte[]? shipped = _bundled("synergy.json");
        JsonObject? found;
        if ((found = TrySynergy(name)) != null) Fallbacks.Record("synergy", "cached", name);
        else if ((found = ParseSynergy(shipped, name)) != null) Fallbacks.Record("synergy", "bundled", name);
        else
        {
            string? olderName = null;
            foreach (string file in CachedSynergies())
            {
                string cachedName = Path.GetFileName(file);
                if ((found = TrySynergy(cachedName)) == null) continue;
                olderName = cachedName;
                break;
            }
            if (olderName != null) Fallbacks.Record("synergy", "cached-older", olderName);
            else if ((found = ParseSynergy(shipped, null)) != null) Fallbacks.Record("synergy", "bundled-older", $"synergy.json:{Id(shipped!)}");
            else Fallbacks.Record("synergy", "none", "-");
        }
        return found;
    }

    private string[] CachedSynergies()
    {
        try
        {
            return Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "synergy.*.json").Where(f => SynergyName.IsMatch(Path.GetFileName(f)))
                    .ToArray()
                : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private string[] CachedAdvices()
    {
        try
        {
            return Directory.Exists(_folder)
                ? Directory.GetFiles(_folder, "advice.*.json").Where(f => AdviceName.IsMatch(Path.GetFileName(f)))
                    .ToArray()
                : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private PackData? Parse(byte[]? bytes, string what)
    {
        if (bytes == null) return null;
        try
        {
            PackData? pack = JsonSerializer.Deserialize<PackData>(Unzip(bytes));
            if (pack is { Version: 1, Built: > 0, Ruler: { } ruler, Lanes: not null } && Whole(ruler) &&
                (pack.Synergy == null || SynergyName.IsMatch(pack.Synergy)))
                return pack;
            _log($"Stats: {what} isn't a snapshot this version reads.");
        }
        catch (Exception e)
        {
            _log($"Stats: {what} is damaged ({e.Message}).");
        }
        return null;
    }

    /// <summary>Every list the ruler indexes into is there.</summary>
    private static bool Whole(RulerData ruler)
    {
        static bool Edges(Cut? cut) => cut is { Guard.Length: 2, Pace.Length: 2 };
        return ruler.Encounters != null && ruler.Encounters.Values.All(e => e is { Pool: not null, Tiers: not null }) &&
               ruler.Cuts is { Acts: not null } cuts && Edges(cuts.Run) && cuts.Acts.All(Edges);
    }

    /// <summary>The synergy data, if it parses and (when <paramref name="name"/> is given) its content is what
    /// the name says.</summary>
    private static JsonObject? ParseSynergy(byte[]? bytes, string? name)
    {
        if (bytes == null) return null;
        try
        {
            byte[] json = Unzip(bytes);
            if (name != null && !Convert.ToHexString(SHA256.HashData(json))
                    .StartsWith(SynergyName.Match(name).Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                return null;
            return JsonNode.Parse(json) is JsonObject root && root["v"]?.GetValue<int>() == 1 &&
                   root["synergy"] is JsonObject
                ? root
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The advice file, if it parses (<see cref="AdviceFile.Parse"/>) and its content is what its name says:
    /// the first 10 hex digits of the SHA-256 of the bytes after unzipping, as for the synergy file.</summary>
    private static AdviceFile? ParseAdvice(byte[]? bytes, string name)
    {
        if (bytes == null) return null;
        try
        {
            byte[] json = Unzip(bytes);
            return Convert.ToHexString(SHA256.HashData(json))
                .StartsWith(AdviceName.Match(name).Groups[1].Value, StringComparison.OrdinalIgnoreCase)
                ? AdviceFile.Parse(json, name)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The bytes, unzipped if they are gzip, up to <see cref="MaxUnzipped"/>.</summary>
    internal static byte[] Unzip(byte[] bytes)
    {
        if (bytes is not [0x1f, 0x8b, ..]) return bytes;
        using GZipStream zip = new(new MemoryStream(bytes), CompressionMode.Decompress);
        return Copy(zip, MaxUnzipped);
    }

    private static byte[] Copy(Stream from, int max)
    {
        MemoryStream into = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = from.Read(buffer)) > 0)
        {
            if (into.Length + read > max) throw new InvalidDataException("it is too big");
            into.Write(buffer, 0, read);
        }
        return into.ToArray();
    }

    internal static async Task<byte[]> ReadLimited(HttpContent content, CancellationToken stop)
    {
        await using Stream from = await content.ReadAsStreamAsync(stop);
        MemoryStream into = new();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await from.ReadAsync(buffer, stop)) > 0)
        {
            if (into.Length + read > MaxDownload) throw new InvalidDataException("the download is too big");
            into.Write(buffer, 0, read);
        }
        return into.ToArray();
    }

    private byte[]? ReadCached(string name)
    {
        try
        {
            FileInfo file = new(Path.Combine(_folder, name));
            return file.Exists && file.Length <= MaxDownload ? File.ReadAllBytes(file.FullName) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private string? ReadEtag() =>
        ReadCached(EtagFile) is { } bytes ? System.Text.Encoding.UTF8.GetString(bytes).Trim() : null;

    /// <summary>Whole or not at all: written beside the file, then moved over it.</summary>
    private void Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        string temp = $"{path}.{Environment.ProcessId}.tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private static string Date(long built) =>
        DateTimeOffset.FromUnixTimeSeconds(built).ToString("yyyy-MM-dd HH:mm 'UTC'");

    private static string Describe(StatsPack pack) =>
        $"{pack.Source} snapshot built {Date(pack.Data.Built)}{(pack.Synergy == null ? ", without synergy data" : "")}";
}

internal static class TextExtensions
{
    internal static string Left(this string text, int max) => text.Length <= max ? text : text[..max];
}
