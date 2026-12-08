using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Snapshot health (SnapshotHealth, PackStore): fresh, stale, failed, damaged, the retry schedule, the
/// fallback list and what goes into a run. Offline: updates go to a stub handler.</summary>
public static class SnapshotTest
{
    private sealed class Stub(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Interlocked.Increment(ref Calls);
            return answer(stop);
        }
    }

    private static byte[] Zip(byte[] bytes)
    {
        MemoryStream into = new();
        using (GZipStream zip = new(into, CompressionLevel.Fastest)) zip.Write(bytes);
        return into.ToArray();
    }

    private static byte[] Pack(object built, string? advice = null) => Zip(Encoding.UTF8.GetBytes(
        $"{{\"v\":1,\"built\":{built},\"synergy\":null," + (advice == null ? "" : $"\"advice\":\"{advice}\",") +
        "\"ruler\":{\"encounters\":{},\"cuts\":{\"acts\":[],\"run\":{\"guard\":[1,2],\"pace\":[1,2]}}},\"lanes\":{}}"));

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    public static async Task<int> SelfTest()
    {
        bool ok = true;
        void Check(string name, bool pass)
        {
            if (!pass) ok = false;
            Console.WriteLine($"{(pass ? "ok  " : "FAIL")} {name}");
        }

        DateTimeOffset now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        long Ago(double days) => now.AddDays(-days).ToUnixTimeSeconds();
        string root = Directory.CreateTempSubdirectory("smst-snapshot").FullName;
        List<string> errors = [];
        int folders = 0;
        string Folder() => Path.Combine(root, $"c{folders++}");
        PackStore Store(string folder, byte[]? shipped, Dictionary<string, byte[]>? more = null)
        {
            PackStore s = new(folder, name => name == PackStore.PackFile ? shipped : more?.GetValueOrDefault(name),
                _ => { }, errors.Add) { Clock = () => now };
            return s;
        }
        Uri url = new("https://slay-my-stats.com/mod/v1/pack.json.gz");
        TimeSpan quick = TimeSpan.FromSeconds(1);
        async Task Update(PackStore s, Stub stub, bool defer = false)
        {
            using HttpClient http = new(stub);
            await s.Refresh(url, http, quick, defer);
        }
        Stub Offline() => new(_ => throw new HttpRequestException("No such host is known (C:\\Users\\someone\\x)"));
        Stub Good(long built) => new(_ => Task.FromResult(Ok(Pack(built))));

        // --- health of a loaded snapshot
        Fallbacks.Reset();
        PackStore fresh = Store(Folder(), Pack(Ago(0.2)));
        fresh.Load();
        Check("fresh pack is healthy, no warning",
            fresh.Health is { Source: "shipped" } h0 && !SnapshotHealth.Unhealthy(h0) && SnapshotHealth.Warning(h0) == null);
        Check("shipped-only: source shipped, id is 10 hex", fresh.Health!.ContentId.Length == 10);
        errors.Clear();
        PackStore old = Store(Folder(), Pack(Ago(3)));
        old.Load();
        string date = DateTimeOffset.FromUnixTimeSeconds(Ago(3)).ToString("yyyy-MM-dd");
        Check("3-day-old pack is unhealthy, logged at error level",
            SnapshotHealth.Reason(old.Health!) == "stale" && errors.Any(e => e.Contains("NOT TRUSTED")));
        Check("exact warning text, retry line off by default",
            SnapshotHealth.Warning(old.Health) == $"Stats are from {date}: update failed" && !SnapshotHealth.ShowRetryLine);
        SnapshotHealth.ShowRetryLine = true;
        string both = SnapshotHealth.Warning(old.Health)!;
        SnapshotHealth.ShowRetryLine = false;
        Console.WriteLine("draft lines, as they would show with the flag on:");
        foreach (string line in both.Split('\n')) Console.WriteLine($"  | {line}");
        Check("second line is the draft text", both.EndsWith("\n" + SnapshotHealth.RetryLine));
        Check("no warning when healthy even with the flag", SnapshotHealth.Warning(fresh.Health) == null);

        PackStore garbage = Store(Folder(), Pack("\"soon\""));
        garbage.Load();
        Check("build time that isn't a number: no snapshot, unhealthy, no new text",
            garbage.Health is { Source: "none" } g && SnapshotHealth.Unhealthy(g) && SnapshotHealth.Warning(g) == null);
        PackStore zero = Store(Folder(), Pack(0));
        zero.Load();
        Check("build time 0: unhealthy", zero.Health is { } z && SnapshotHealth.Unhealthy(z));
        PackStore future = Store(Folder(), Pack(now.AddDays(5).ToUnixTimeSeconds()));
        future.Load();
        Check("build time 5 days ahead: unhealthy, no date shown",
            SnapshotHealth.Reason(future.Health!) == "future-build-time" && SnapshotHealth.Warning(future.Health) == null);
        PackStore slightly = Store(Folder(), Pack(now.AddHours(20).ToUnixTimeSeconds()));
        slightly.Load();
        Check("build time within the 1-day clock allowance: healthy", !SnapshotHealth.Unhealthy(slightly.Health!));
        PackStore none = Store(Folder(), null);
        none.Load();
        Check("no snapshot at all: unhealthy", none.Health is { Source: "none" } n && SnapshotHealth.Reason(n) == "none");

        // --- failed updates, persisted
        string shared = Folder();
        PackStore a = Store(shared, Pack(Ago(0.2)));
        a.Load();
        await Update(a, Offline());
        Check("failed update: unhealthy, counter 1, kind offline",
            a.Health is { Failures: 1, LastUpdate: "failed", Kind: "offline" } ha && SnapshotHealth.Reason(ha) == "update-failed");
        Check("the error text has no path or user name", !a.Health!.Error.Contains("Users") && !a.Health.Error.Contains("someone")
            && a.Health.Error.Length <= 60 && a.Health.Error.Contains("slay-my-stats.com"));
        PackStore b = Store(shared, Pack(Ago(0.2)));
        b.Load();
        Check("a new store on the same folder still knows (1 failed, unhealthy)", b.Health is { Failures: 1 } hb && SnapshotHealth.Unhealthy(hb));
        await Update(b, Offline());
        Check("second failure: counter 2", b.Health!.Failures == 2);
        PackStore c = Store(shared, Pack(Ago(0.2)));
        c.Load();
        Check("counter 2 across a restart", c.Health!.Failures == 2);
        await Update(c, Good(Ago(0.1)));
        Check("success resets the counter and is healthy",
            c.Health is { Failures: 0, LastUpdate: "ok", Source: "downloaded" } hc && !SnapshotHealth.Unhealthy(hc));
        Check("ETag recorded when the site gives one or none", c.Health!.ContentId.Length == 10);
        PackStore d = Store(shared, Pack(Ago(0.2)));
        d.Load();
        Check("after the reset, a restart is healthy", d.Health!.Failures == 0 && !SnapshotHealth.Unhealthy(d.Health));

        // --- failure kinds
        async Task<SnapshotRecord> Kind(Stub stub, string? over = null)
        {
            PackStore s = Store(Folder(), Pack(Ago(0.2)));
            s.OverrideHost = over;
            s.Load();
            await Update(s, stub);
            return s.Health!;
        }
        SnapshotRecord offline = await Kind(Offline());
        SnapshotRecord timeout = await Kind(new Stub(async stop => { await Task.Delay(5000, stop); return Ok([]); }));
        SnapshotRecord http503 = await Kind(new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));
        SnapshotRecord badData = await Kind(new Stub(_ => Task.FromResult(Ok(Encoding.UTF8.GetBytes("not a pack")))));
        SnapshotRecord overridden = await Kind(Offline(), "127.0.0.1");
        Check("kind offline (connect)", offline.Kind == "offline");
        Check("kind offline (timeout)", timeout.Kind == "offline");
        Check("kind http with status", http503 is { Kind: "http", Status: 503 });
        Check("kind bad-data", badData.Kind == "bad-data");
        Check("kind override, host recorded", overridden is { Kind: "override", Override: "127.0.0.1" });
        Check("kind none after success", c.Health!.Kind == "none");
        Check("default address is not an override", SnapshotHealth.IsDefault(new Uri(SnapshotHealth.DefaultStatsUrl)) &&
            !SnapshotHealth.IsDefault(new Uri("http://127.0.0.1:1/")));

        // --- bad cache set aside
        string badFolder = Folder();
        Directory.CreateDirectory(badFolder);
        File.WriteAllText(Path.Combine(badFolder, PackStore.PackFile), "garbage");
        File.WriteAllText(Path.Combine(badFolder, PackStore.EtagFile), "\"x\"");
        PackStore heal = Store(badFolder, Pack(Ago(0.2)));
        heal.Load();
        Check("bad cached pack renamed aside, shipped used, healed in the record",
            !File.Exists(Path.Combine(badFolder, PackStore.PackFile)) &&
            File.ReadAllText(Path.Combine(badFolder, PackStore.PackFile + ".bad")) == "garbage" &&
            heal.Health is { Source: "shipped" } hh && hh.Healed.Contains("pack"));
        File.WriteAllText(Path.Combine(badFolder, PackStore.PackFile), "garbage two");
        heal.Load();
        Check("only the newest .bad is kept",
            Directory.GetFiles(badFolder, "pack*.bad").Length == 1 &&
            File.ReadAllText(Path.Combine(badFolder, PackStore.PackFile + ".bad")) == "garbage two");
        await Update(heal, Good(Ago(0.1)));
        Check("the next update downloads a clean copy", heal.Health is { Source: "downloaded", LastUpdate: "ok" });
        string advName = "advice.0123456789.json";
        File.WriteAllText(Path.Combine(badFolder, advName), "{\"v\":1,\"rev\":1}");
        errors.Clear();
        heal.ChooseAdvice(advName);
        Check("a cached advice file with the wrong hash is renamed aside", File.Exists(Path.Combine(badFolder, "advice.bad")));

        // --- the fallback list
        Fallbacks.Reset();
        string syn = "{\"v\":1,\"synergy\":{\"tag\":\"t\"}}";
        string synName = $"synergy.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(syn)))[..10].ToLowerInvariant()}.json";
        byte[] packWithSyn = Zip(Encoding.UTF8.GetBytes(
            $"{{\"v\":1,\"built\":{Ago(0.2)},\"synergy\":\"{synName}\",\"ruler\":{{\"encounters\":{{}},\"cuts\":{{\"acts\":[],\"run\":{{\"guard\":[1,2],\"pace\":[1,2]}}}}}},\"lanes\":{{}}}}"));
        PackStore withSyn = Store(Folder(), packWithSyn, new() { ["synergy.json"] = Zip(Encoding.UTF8.GetBytes(syn)) });
        withSyn.Load();
        new PickStore(Folder(), _ => null, _ => { }).Load();
        IReadOnlyList<SourceNote> notes = Fallbacks.All;
        foreach (SourceNote note in notes) Console.WriteLine($"  source {note.What}: {note.Source} {note.Id}");
        Check("snapshot source listed", notes.Any(x => x is { What: "snapshot", Source: "shipped" }));
        Check("advice source listed (built-in, with revision)", notes.Any(x => x is { What: "advice", Source: "built-in" } && x.Id.Contains('@')));
        Check("synergy source listed (bundled, by name)", notes.Any(x => x is { What: "synergy", Source: "bundled" } && x.Id == synName));
        Check("pick model source listed", notes.Any(x => x is { What: "picks", Source: "none" }));
        string cacheFolder = Folder();
        Directory.CreateDirectory(cacheFolder);
        File.WriteAllText(Path.Combine(cacheFolder, PackStore.PackFile + ".x"), "");
        byte[] adv = Encoding.UTF8.GetBytes("{\"v\":1,\"rev\":99999}");
        string advGood = $"advice.{Convert.ToHexString(SHA256.HashData(adv))[..10].ToLowerInvariant()}.json";
        File.WriteAllBytes(Path.Combine(cacheFolder, advGood), adv);
        PackStore advStore = Store(cacheFolder, Pack(Ago(0.2)));
        advStore.ChooseAdvice(advGood);
        Check("advice from the pack's name is 'pack-named'", Fallbacks.All.Any(x => x is { What: "advice", Source: "pack-named" }));
        advStore.ChooseAdvice(null);
        Check("an older cached advice file is 'cached-older'", Fallbacks.All.Any(x => x is { What: "advice", Source: "cached-older" }));

        // --- what goes into the run: slay_my_stats_mod.health.snapshot, through the real Uploader.Enqueue
        JsonObject Uploaded(PackStore store)
        {
            SnapshotHealth.PinForRun();
            string queue = Directory.CreateTempSubdirectory("smst-snapshot-q").FullName;
            try
            {
                Uploader uploader = new(new Uri("https://example.invalid/mod"), queue,
                    () => throw new InvalidOperationException("no network"), _ => { }, "0.0.9");
                uploader.Enqueue("{\"start_time\":1700000000,\"win\":true}", mods: []);
                return JsonNode.Parse(File.ReadAllText(Directory.GetFiles(queue, "*.json").Single()))!.AsObject();
            }
            finally
            {
                Directory.Delete(queue, recursive: true);
            }
        }
        static string Sha10(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..10].ToLowerInvariant();

        byte[] shippedGz = Pack(Ago(3));
        string runFolder = Folder();
        PackStore forRun = Store(runFolder, shippedGz);
        forRun.Load();
        JsonObject sentShipped = Uploaded(forRun);
        JsonObject? snap = sentShipped["slay_my_stats_mod"]?["health"]?["snapshot"] as JsonObject;
        Check("the run carries slay_my_stats_mod.version", sentShipped["slay_my_stats_mod"]?["version"]?.GetValue<string>() == "0.0.9");
        Check("path slay_my_stats_mod.health.snapshot exists", snap != null);
        Check("source is a string, built an integer, id 10 lowercase hex",
            snap?["source"]?.GetValue<string>() == "shipped" && snap["built"]?.GetValue<long>() == Ago(3) &&
            System.Text.RegularExpressions.Regex.IsMatch(snap["id"]?.GetValue<string>() ?? "", "^[0-9a-f]{10}$"));
        Check("shipped: id is the first 10 hex of SHA-256 of the shipped gzip bytes", snap?["id"]?.GetValue<string>() == Sha10(shippedGz));
        Check("no override key when the address is the default", snap != null && !snap.ContainsKey("override"));
        string[] keys = ["source", "built", "id", "etag", "ageDays", "healthy", "why", "lastUpdate", "failed", "kind", "status",
            "error", "failures", "healed", "sources"];
        Check("every snapshot key present", snap != null && keys.All(k => snap.ContainsKey(k)));
        Check("sources entries have w, s, v", snap?["sources"] is JsonArray { Count: > 0 } list &&
            list.All(e => e is JsonObject o && o.ContainsKey("w") && o.ContainsKey("s") && o.ContainsKey("v")));
        Console.WriteLine($"  uploaded health ({snap?.ToJsonString().Length} chars): {sentShipped["slay_my_stats_mod"]?["health"]?.ToJsonString()}");
        Check("small: under 1 KB", (snap?.ToJsonString().Length ?? 9999) < 1024);

        await Update(forRun, Good(Ago(0.1)));
        byte[] storedGz = File.ReadAllBytes(Path.Combine(runFolder, PackStore.PackFile));
        JsonObject? snapDown = Uploaded(forRun)["slay_my_stats_mod"]?["health"]?["snapshot"] as JsonObject;
        Check("downloaded: source downloaded and id is the first 10 hex of SHA-256 of the stored gzip bytes",
            snapDown?["source"]?.GetValue<string>() == "downloaded" && snapDown["id"]?.GetValue<string>() == Sha10(storedGz));
        forRun.OverrideHost = "127.0.0.1";
        await Update(forRun, Offline());
        JsonObject? snapOv = Uploaded(forRun)["slay_my_stats_mod"]?["health"]?["snapshot"] as JsonObject;
        Check("override host appears only with a non-default address", snapOv?["override"]?.GetValue<string>() == "127.0.0.1");
        PackStore noneStore = Store(Folder(), null);
        noneStore.Load();
        JsonObject? snapNone = Uploaded(noneStore)["slay_my_stats_mod"]?["health"]?["snapshot"] as JsonObject;
        Check("no snapshot: source none, id null", snapNone?["source"]?.GetValue<string>() == "none" && snapNone["id"] == null);

        // --- retry schedule
        string rf = Folder();
        long oldBuilt = Ago(3), newBuilt = Ago(0.1);
        PackStore r = Store(rf, Pack(oldBuilt));
        r.RetryUrl = url;
        r.Load();
        Stub down = Offline();
        Check("no retry when the last update didn't fail", r.OnRunStart() == null);
        await Update(r, down);
        Check("failed at launch: counter 1", r.Health!.Failures == 1);
        now = now.AddMinutes(10);
        Check("inside 30 minutes: no retry at run start", r.OnRunStart() == null);
        now = now.AddMinutes(21);
        // the retry uses a real HttpClient; use RetryIfDue with the stub instead
        Stub back = Good(newBuilt);
        Task? retry = r.RetryIfDue(url, () => new HttpClient(back), quick);
        Check("after 30 minutes: retry at run start (in the background)", retry != null);
        if (retry != null) await retry;
        Check("retry succeeded: a stub call was made, failures reset", back.Calls >= 1 && r.Health!.Failures == 0 && r.Health.LastUpdate == "ok");
        Check("a run in progress keeps its snapshot: not swapped until the next run start", r.Current!.Data.Built == oldBuilt);
        now = now.AddMinutes(40);
        Check("next run start takes it up and does not retry again",
            r.RetryIfDue(url, () => new HttpClient(back), quick) == null && r.Current!.Data.Built == newBuilt);
        int calls = back.Calls;
        now = now.AddHours(5);
        Check("stops after success: no more requests", r.RetryIfDue(url, () => new HttpClient(back), quick) == null && back.Calls == calls);

        Directory.Delete(root, recursive: true);
        Console.WriteLine(ok ? "snapshot self-test OK" : "snapshot self-test WRONG");
        return ok ? 0 : 1;
    }
}
