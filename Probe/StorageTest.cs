using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of where the mod keeps its files (<see cref="ModFiles"/>), against an in-memory stand-in for the game's
/// ModStorage. Needs no game or Steam. Proves: every mod file goes to the store and none to the disk, the config,
/// queue and checkpoint code work through it, the one-time move from the old folder copies and never replaces or
/// deletes, and listing works whether the game spells names with their folder or not.
/// </summary>
public static class StorageTest
{
    /// <summary>The store's rules as far as they are known: names are relative with "/", folders are made on demand.</summary>
    private sealed class Memory(bool fullNames, bool nested) : IModStore
    {
        public readonly SortedDictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public readonly HashSet<string> Folders = [];
        public readonly Dictionary<string, string> Shipped = [];
        public byte[]? ReadBytes(string name) => Files.GetValueOrDefault(name);
        public bool WriteBytes(string name, byte[] bytes) { Files[name] = bytes; return true; }
        public bool AppendBytes(string name, byte[] bytes) { Files[name] = [.. Files.GetValueOrDefault(name) ?? [], .. bytes]; return true; }
        public bool Exists(string name) => Files.ContainsKey(name);
        public bool FolderExists(string name) => Folders.Contains(name) || Files.Keys.Any(k => k.StartsWith(name + "/", StringComparison.Ordinal));
        public bool CreateFolder(string name) { Folders.Add(name); return true; }
        public bool Delete(string name) => Files.Remove(name);
        public bool Move(string from, string to) { Files[to] = Files[from]; return Files.Remove(from); }
        public string? ReadShippedText(string name) => Shipped.GetValueOrDefault(name);

        public IReadOnlyList<string> List(string folder)
        {
            string prefix = folder.Length == 0 ? "" : folder + "/";
            HashSet<string> names = [];
            foreach (string key in Files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
            {
                string rest = key[prefix.Length..];
                if (nested) names.Add(rest);                                                   // every file below
                else names.Add(rest.Contains('/') ? rest[..rest.IndexOf('/')] : rest);        // direct children, folders as names
            }
            return names.Select(n => fullNames ? prefix + n : n).ToList();
        }
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine(passed ? $"ok   {what}" : $"FAIL {what}");
            ok &= passed;
        }

        string tempRoot = Directory.CreateTempSubdirectory("smst-storage").FullName;
        try
        {
            // ---- the config, through the store only
            Memory store = new(fullNames: false, nested: false);
            ModFiles.Use(store);
            List<string> log = [];
            UploadSettings settings = UploadSettings.Read(ModFiles.UserRoot, log.Add);
            Check("config: a missing config.json is created in the store with the defaults", store.Files.ContainsKey("config.json") && settings.Error == null && settings.Enabled);
            Check("config: the log names the store, not a path", log.Any(l => l.Contains("the mod's storage/config.json")) && !log.Any(l => l.Contains("/ModStorage")));
            Check("config: a hand edit through ConfigEditor lands in the store", ConfigEditor.SetFlag(Path.Combine(ModFiles.UserRoot, "config.json"), "uploadsEnabled", false)
                && !UploadSettings.Read(ModFiles.UserRoot, _ => { }).Enabled);
            store.Files["config.json"] = "{ nonsense"u8.ToArray();
            Check("config: a broken file pauses uploads and the note goes to the store",
                UploadSettings.Read(ModFiles.UserRoot, _ => { }).Paused && store.Files.ContainsKey(UploadSettings.ErrorFileName));
            store.Files["config.json"] = "{}"u8.ToArray();
            Check("config: fixed, the note is deleted", !UploadSettings.Read(ModFiles.UserRoot, _ => { }).Paused && !store.Files.ContainsKey(UploadSettings.ErrorFileName));

            // ---- the shipped files
            store.Shipped["SlayMyStats.config.json"] = """{"statsUrl":"https://example.com/pack","endpoints":{"prod":"https://example.com/mod"}}""";
            Check("shipped: ModConfig reads the mod's own folder through the store",
                ModConfig.StatsUrl(ModFiles.UserRoot, ModFiles.ShippedRoot)?.ToString() == "https://example.com/pack"
                && ModConfig.Load(ModFiles.UserRoot, ModFiles.ShippedRoot, _ => { })?.Endpoints.ContainsKey("prod") == true);
            store.Files["config.json"] = """{"endpoints":{"prod":"https://example.com/mod","gamma":"https://example.org/mod"},"feedbackSite":"gamma"}"""u8.ToArray();
            ModConfig? retired = ModConfig.Load(ModFiles.UserRoot, ModFiles.ShippedRoot, _ => { });
            Check("config: a retired site still listed is dropped, prod stays", retired?.Endpoints.Keys.SequenceEqual(["prod"]) == true);
            ModConfig? feedback = ModConfig.Load(ModFiles.UserRoot, ModFiles.ShippedRoot, _ => { }, forFeedback: true);
            Check("config: feedback set to the retired site can't be sent, and never goes to prod instead", feedback != null && feedback.FeedbackAddress() == null);
            store.Files["config.json"] = """{"endpoints":{"gamma":"https://example.org/mod"}}"""u8.ToArray();
            Check("config: only the retired site listed sends nothing, without failing", ModConfig.Load(ModFiles.UserRoot, ModFiles.ShippedRoot, _ => { }) == null
                && ModConfig.Load(ModFiles.UserRoot, ModFiles.ShippedRoot, _ => { }, forFeedback: true) == null);
            store.Files["config.json"] = "{}"u8.ToArray();
            bool refused = false;
            try { ModFiles.WriteAllText(Path.Combine(ModFiles.ShippedRoot, "x.json"), "{}"); } catch (IOException) { refused = true; }
            Check("shipped: the mod's own folder can't be written", refused);

            // ---- the upload queue, with the installed game version beside the run's own build id
            Uploader.InstalledGameVersion = "v9.9.9";
            string queue = Path.Combine(ModFiles.UserRoot, "queue", "test");
            Uploader uploader = new(new Uri("https://example.invalid/mod"), queue, () => throw new InvalidOperationException("no network"), _ => { }, "0.0.0");
            uploader.Enqueue("""{"start_time":1700000002,"build_id":"v0.1.0","win":true}""", mods: []);
            uploader.Enqueue("""{"start_time":1700000001,"build_id":"v0.1.0","win":false}""", mods: null);
            JsonObject queued = JsonNode.Parse(Encoding.UTF8.GetString(store.Files["queue/test/1700000002.json"]))!.AsObject();
            Check("queue: the run is in the store", store.Files.Count(f => f.Key.StartsWith("queue/test/")) == 2);
            Check("upload: installed_game_version is its own field and build_id is untouched",
                queued["installed_game_version"]?.ToString() == "v9.9.9" && queued["build_id"]?.ToString() == "v0.1.0");
            Check("queue: listing finds the runs", ModFiles.GetFiles(queue, "*.json").Length == 2 && ModFiles.GetFiles(queue, "*.json")[0].EndsWith("1700000001.json"));
            Check("queue: HasQueuedOrSent sees a queued run", uploader.HasQueuedOrSent(1700000001) && !uploader.HasQueuedOrSent(5));
            Uploader.InstalledGameVersion = null;

            // ---- the Steam build: stamped on a watched run when it is queued, on no run from history, and kept as queued
            Uploader.SteamBuildInfo played = new("v9.9.9", 4242, "public");
            Uploader.SessionSteamBuild = played;
            Uploader.InstalledGameVersion = "v9.9.9";
            uploader.Enqueue("""{"start_time":1700000010,"win":true}""", mods: [], telemetry: new JsonObject { ["v"] = 3 }, steamBuild: Uploader.SessionSteamBuild);
            uploader.Enqueue("""{"start_time":1700000011,"win":true}""", mods: null, steamBuild: Uploader.SessionSteamBuild);   // history: unwatched
            // The player then switches branch and restarts; the session now reports something else.
            Uploader.SessionSteamBuild = new("v9.9.10", 4300, "beta");
            Uploader.InstalledGameVersion = "v9.9.10";
            JsonObject watched = JsonNode.Parse(Encoding.UTF8.GetString(store.Files["queue/test/1700000010.json"]))!.AsObject();
            JsonObject history = JsonNode.Parse(Encoding.UTF8.GetString(store.Files["queue/test/1700000011.json"]))!.AsObject();
            Check("steam_build: a watched run carries version, build_id and branch as captured",
                watched["steam_build"]?.ToJsonString() == """{"version":"v9.9.9","build_id":4242,"branch":"public"}""");
            Check("steam_build: a queued run keeps what was captured at enqueue after the session values change",
                Uploader.SteamBuildInfo.FromJson(watched["steam_build"]) == played && watched["installed_game_version"]?.ToString() == "v9.9.9");
            Check("steam_build: a run from history carries none", !history.ContainsKey("steam_build"));
            uploader.Enqueue("""{"start_time":1700000012,"win":true}""", mods: [], telemetry: new JsonObject { ["v"] = 3 });
            Check("steam_build: a watched run with no known build carries none, never the session's guess",
                !JsonNode.Parse(Encoding.UTF8.GetString(store.Files["queue/test/1700000012.json"]))!.AsObject().ContainsKey("steam_build"));
            // The checkpoint keeps it across a restart, and a recovered run is stamped from the checkpoint, not the new session.
            string cpb = Path.Combine(ModFiles.UserRoot, "map-checkpoints", "7656", "profile1", "50.json");
            CheckpointFile.Write(cpb, new JsonObject { ["mods"] = new JsonArray(), ["steamBuild"] = played.ToJson() }.ToJsonString(), "", whole: true);
            CheckpointFile.Saved savedBuild = CheckpointFile.Read(cpb);
            uploader.Enqueue("""{"start_time":1700000013,"win":true}""", mods: [], steamBuild: Uploader.SteamBuildInfo.FromJson(savedBuild.SteamBuild));
            Check("steam_build: a run recovered from its checkpoint keeps the build of the session that played it",
                Uploader.SteamBuildInfo.FromJson(JsonNode.Parse(Encoding.UTF8.GetString(store.Files["queue/test/1700000013.json"]))!["steam_build"]) == played);
            Check("steam_build: an unreadable build in a checkpoint gives none", Uploader.SteamBuildInfo.FromJson(new JsonObject { ["version"] = "v1" }) == null);

            // ---- the upload line's contract: the fixture the site's tests copy (docs/upload-line-example.json)
            string examplePath = Path.Combine(AppContext.BaseDirectory, "upload-line-example.json");
            JsonObject example = JsonNode.Parse(File.ReadAllText(examplePath))!.AsObject();
            Uploader.SessionSteamBuild = Uploader.SteamBuildInfo.FromJson(example["steam_build"]);
            Uploader.InstalledGameVersion = (string?)example["installed_game_version"];
            JsonObject input = (JsonObject)example.DeepClone();
            foreach (string added in new[] { "slay_my_stats_mod", "telemetry", "installed_game_version", "steam_build" }) input.Remove(added);
            uploader.Enqueue(input.ToJsonString(), mods: example["slay_my_stats_mod"]!["mods"]!.AsArray(),
                telemetry: example["telemetry"]!.AsObject(), steamBuild: Uploader.SessionSteamBuild,
                logHealth: example["slay_my_stats_mod"]!["logHealth"]!.AsObject());
            JsonObject produced = JsonNode.Parse(Encoding.UTF8.GetString(store.Files[$"queue/test/{(long)example["start_time"]!}.json"]))!.AsObject();
            Check("contract: the mod's line has exactly the example's top-level keys",
                produced.Select(p => p.Key).Order().SequenceEqual(example.Select(p => p.Key).Order()));
            Check("contract: the mod's line equals the example (version 0.0.0 as the probe's uploader)",
                produced.ToJsonString() == example.ToJsonString());
            Uploader.SessionSteamBuild = null;
            Uploader.InstalledGameVersion = null;

            // ---- checkpoints: the small file whole, the log appended, a cut-short line closed
            string cp = Path.Combine(ModFiles.UserRoot, "map-checkpoints", "7656", "profile1", "42.json");
            CheckpointFile.Write(cp, """{"lastFight":"A"}""", "{\"q\":1}\n{\"q\":2}\n", whole: true);
            ModFiles.AppendAllText(CheckpointFile.LogPath(cp), "{\"q\":3");   // a crash mid-line
            CheckpointFile.Write(cp, """{"lastFight":"B"}""", "{\"q\":4}\n", whole: false);
            CheckpointFile.Saved saved = CheckpointFile.Read(cp);
            Check("checkpoint: both files are in the store", store.Files.ContainsKey("map-checkpoints/7656/profile1/42.json") && store.Files.ContainsKey("map-checkpoints/7656/profile1/42.ndjson"));
            Check("checkpoint: read back, the cut-short line costs only itself", saved.LastFight == "B" && saved.LogInOwnFile
                && saved.Telemetry?["log"]?.AsArray().Select(e => (int)e!["q"]!).SequenceEqual([1, 2, 4]) == true);
            foreach (bool full in new[] { false, true })
            foreach (bool nested in new[] { false, true })
            {
                Memory other = new(full, nested);
                ModFiles.Use(other);
                other.Files["map-checkpoints/7656/profile1/42.json"] = "{}"u8.ToArray();
                other.Files["map-checkpoints/7656/profile2/43.json"] = "{}"u8.ToArray();
                other.Files["map-checkpoints/7656/profile2/43.ndjson"] = "{}"u8.ToArray();
                string root = Path.Combine(ModFiles.UserRoot, "map-checkpoints", "7656");
                string[] found = ModFiles.GetFiles(root, "*.json", recursive: true);
                Check($"listing ({(full ? "full" : "short")} names, {(nested ? "all below" : "one level")}): a recursive list finds every checkpoint once",
                    found.Length == 2 && found.All(f => Path.GetFileName(Path.GetDirectoryName(f)) is "profile1" or "profile2"));
                Check($"listing ({(full ? "full" : "short")} names, {(nested ? "all below" : "one level")}): a flat list leaves the folders alone",
                    ModFiles.GetFiles(root, "*").Length == 0 && ModFiles.DirectoryExists(root) && !ModFiles.DirectoryExists(Path.Combine(root, "nope")));
            }

            // ---- the one-time move from the old folder
            Memory target = new(false, false);
            ModFiles.Use(target);
            string old = Path.Combine(tempRoot, "SlayMyStats");
            Directory.CreateDirectory(Path.Combine(old, "queue", "prod"));
            File.WriteAllText(Path.Combine(old, "config.json"), """{"uploadsEnabled":false}""");
            File.WriteAllText(Path.Combine(old, "queue", "prod", "1.json"), "{}");
            File.WriteAllText(Path.Combine(old, "queue", "prod", "sent.txt"), "1\n");
            File.WriteAllText(Path.Combine(old, "queue", "prod", "2.json.tmp"), "half");
            target.Files["queue/prod/sent.txt"] = "already\n"u8.ToArray();
            int copied = ModFiles.MigrateFrom(old, _ => { });
            Check("move: files are copied with their folders", copied == 2 && target.Files.ContainsKey("config.json") && target.Files.ContainsKey("queue/prod/1.json"));
            Check("move: a file already in the store is not replaced", Encoding.UTF8.GetString(target.Files["queue/prod/sent.txt"]) == "already\n");
            Check("move: a half-written .tmp is left behind", !target.Files.ContainsKey("queue/prod/2.json.tmp"));
            Check("move: the old files are all still there", File.Exists(Path.Combine(old, "config.json")) && File.Exists(Path.Combine(old, "queue", "prod", "sent.txt")) && File.Exists(Path.Combine(old, "queue", "prod", "2.json.tmp")));
            File.WriteAllText(Path.Combine(old, "late.txt"), "x");
            Check("move: it happens once", ModFiles.MigrateFrom(old, _ => { }) == 0 && !target.Files.ContainsKey("late.txt") && target.Files.ContainsKey(ModFiles.MigratedMarker));
            Memory empty = new(false, false);
            ModFiles.Use(empty);
            Check("move: no old folder is fine", ModFiles.MigrateFrom(Path.Combine(tempRoot, "none"), _ => { }) == 0);

            // ---- no store, no way onto the disk
            ModFiles.Use(null);
            bool stopped = false;
            try { ModFiles.WriteAllText(Path.Combine(ModFiles.UserRoot, "x.txt"), "x"); } catch (IOException) { stopped = true; }
            Check("no store: a mod file can't be written anywhere else", stopped && !File.Exists(Path.Combine(ModFiles.UserRoot, "x.txt")));
            string real = Path.Combine(tempRoot, "plain.txt");
            ModFiles.WriteAllText(real, "ok");
            Check("plain paths still work as files", ModFiles.ReadAllText(real) == "ok");
        }
        finally
        {
            ModFiles.Use(null);
            Uploader.InstalledGameVersion = null;
            Uploader.SessionSteamBuild = null;
            Directory.Delete(tempRoot, recursive: true);
        }

        Console.WriteLine(ok ? "storage: all checks passed" : "storage: FAILED");
        return ok ? 0 : 1;
    }
}
