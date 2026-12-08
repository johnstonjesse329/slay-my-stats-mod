using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Draft: the pick model's file (picks.json.gz, beside the stats snapshot) on this computer. Like
/// <see cref="PackStore"/>: <see cref="Load"/> takes the newer of the copy downloaded before and the one shipped
/// inside the mod, <see cref="Refresh"/> asks the site once at launch, and anything wrong with a download (damaged,
/// too big, another version) leaves what was there. No model at all is fine: the rules carry on alone. Nothing here
/// throws to the caller, and no Godot or game code.
/// </summary>
public sealed class PickStore
{
    public const string PicksFile = "picks.json.gz";
    public const string EtagFile = "picks.etag";

    private readonly string _folder;
    private readonly Func<string, byte[]?> _bundled;
    private readonly Action<string> _log;
    private volatile PickModel? _current;

    /// <param name="bundled">A file shipped inside the mod, by name (<see cref="PicksFile"/>), or null.</param>
    public PickStore(string cacheFolder, Func<string, byte[]?> bundled, Action<string> log)
    {
        _folder = cacheFolder;
        _bundled = bundled;
        _log = log;
    }

    /// <summary>The newest good model, or null with none. A run may hold on to the one it started with.</summary>
    public PickModel? Current => _current;

    /// <summary>The model in a file's bytes (gzip or plain), or null when it is damaged or not a version this reads.</summary>
    public static PickModel? Read(byte[]? bytes) =>
        bytes == null ? null : Parse(bytes, _ => { });

    private static PickModel? Parse(byte[] bytes, Action<string> log)
    {
        try
        {
            PickModel? model = PickModel.Parse(JsonNode.Parse(PackStore.Unzip(bytes)) as JsonObject);
            if (model == null) log("isn't a pick model this version reads");
            return model;
        }
        catch (Exception e)
        {
            log($"is damaged ({e.Message})");
            return null;
        }
    }

    private PickModel? Parse(byte[]? bytes, string what)
    {
        if (bytes == null) return null;
        string? problem = null;
        PickModel? model = Parse(bytes, why => problem = why);
        if (problem != null) _log($"Picks: {what} {problem}.");
        return model;
    }

    public PickModel? Load()
    {
        PickModel? cached = Parse(ReadCached(PicksFile), "the downloaded model");
        PickModel? shipped = Parse(_bundled(PicksFile), "the shipped model");
        PickModel? model = cached != null && (shipped == null || cached.Built >= shipped.Built) ? cached : shipped;
        _current = model;
        Fallbacks.Record("picks", model == null ? "none" : model == cached ? "downloaded" : "shipped",
            model == null ? "-" : $"built:{model.Built}");
        _log(model == null
            ? "Picks: no pick model on this computer."
            : $"Picks: using the {(model == cached ? "downloaded" : "shipped")} model built {Date(model.Built)}.");
        return model;
    }

    /// <summary>Download the model if the site's differs from the cached one.</summary>
    public async Task Refresh(Uri url, HttpClient http, TimeSpan? timeout = null)
    {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(10);
        try
        {
            Directory.CreateDirectory(_folder);
            PickModel? cached = Parse(ReadCached(PicksFile), "the downloaded model");
            // Without a good copy the ETag is worthless: the site would answer "not changed" for good.
            string? etag = cached == null ? null : ReadEtag();

            using CancellationTokenSource stop = new(limit);
            using HttpRequestMessage request = new(HttpMethod.Get, url);
            if (etag != null && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue? tag))
                request.Headers.IfNoneMatch.Add(tag);
            using HttpResponseMessage response =
                await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop.Token);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                _log("Picks: the model hasn't changed.");
            }
            else
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"the site answered {(int)response.StatusCode}");
                byte[] body = await PackStore.ReadLimited(response.Content, stop.Token);
                PickModel fresh = Parse(body, "the download") ?? throw new InvalidDataException("the download isn't usable");
                // The old ETag goes first, so it is never left beside a newer file.
                File.Delete(Path.Combine(_folder, EtagFile));
                Write(PicksFile, body);
                if (response.Headers.ETag is { } newTag) Write(EtagFile, System.Text.Encoding.UTF8.GetBytes(newTag.ToString()));
                _log($"Picks: downloaded the model built {Date(fresh.Built)}.");
            }
        }
        catch (Exception e)
        {
            _log($"Picks: couldn't update the model ({(e is OperationCanceledException ? "it took too long" : e.Message)}).");
        }

        Load();
    }

    private byte[]? ReadCached(string name)
    {
        try
        {
            FileInfo file = new(Path.Combine(_folder, name));
            return file.Exists && file.Length <= PackStore.MaxDownload ? File.ReadAllBytes(file.FullName) : null;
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

    private static string Date(long built) => built <= 0
        ? "(undated)"
        : DateTimeOffset.FromUnixTimeSeconds(built).ToString("yyyy-MM-dd HH:mm 'UTC'");
}
