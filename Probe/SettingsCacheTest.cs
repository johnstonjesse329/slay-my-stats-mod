using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of <see cref="SettingsCache"/> (asking costs nothing, only a refresh reads) and of the cost of one
/// <see cref="DisplaySettings.Read"/> against a store that counts its calls. Needs no game or Steam.
/// </summary>
public static class SettingsCacheTest
{
    /// <summary>An in-memory game storage that counts every call and every read of config.json.</summary>
    private sealed class Counting : IModStore
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        public int Calls, ConfigReads;

        public void Put(string name, string text) => _files[name] = System.Text.Encoding.UTF8.GetBytes(text);
        public byte[]? ReadBytes(string name)
        {
            Calls++;
            if (name == ModConfig.UserFileName) ConfigReads++;
            return _files.GetValueOrDefault(name);
        }
        public bool WriteBytes(string name, byte[] bytes) { Calls++; _files[name] = bytes; return true; }
        public bool AppendBytes(string name, byte[] bytes) { Calls++; _files[name] = [.. _files.GetValueOrDefault(name) ?? [], .. bytes]; return true; }
        public bool Exists(string name) { Calls++; return _files.ContainsKey(name); }
        public bool FolderExists(string name) { Calls++; return false; }
        public bool CreateFolder(string name) { Calls++; return true; }
        public bool Delete(string name) { Calls++; return _files.Remove(name); }
        public bool Move(string from, string to) { Calls++; _files[to] = _files[from]; return _files.Remove(from); }
        public string? ReadShippedText(string name) { Calls++; return null; }
        public IReadOnlyList<string> List(string folder) { Calls++; return []; }
    }

    private static readonly DisplaySettings AllOn = new(true, true, true, true, true, true);
    private static readonly DisplaySettings AllOff = new(false, false, false, false, false, false);

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine(passed ? $"ok   {what}" : $"FAIL {what}");
            ok &= passed;
        }

        // ---- asking never reads
        int calls = 0;
        DisplaySettings next = AllOff;
        SettingsCache cache = new(() => { calls++; return next; });
        bool none = true;
        for (int i = 0; i < 10_000; i++) none &= cache.Get() == null;
        Check("get: nothing is held and nothing is read before the first refresh", none && calls == 0 && cache.Reads == 0);
        cache.Refresh();
        bool held = true;
        for (int i = 0; i < 10_000; i++) held &= cache.Get() == AllOff;
        Check("get: 10,000 asks after one refresh are one read, and all-off is held like any value", held && calls == 1 && cache.Reads == 1);
        next = AllOn;
        Check("get: a changed source isn't seen without a refresh", cache.Get() == AllOff && calls == 1);
        cache.Refresh();
        Check("refresh: reads once more and replaces all-off", cache.Get() == AllOn && calls == 2 && cache.Reads == 2);
        SettingsCache failing = new(() => calls++ > 2 ? throw new IOException("unreadable") : AllOn);
        failing.Refresh();
        bool threw = false;
        try { failing.Refresh(); } catch (IOException) { threw = true; }
        Check("refresh: a reader that throws keeps the held value", threw && failing.Get() == AllOn && failing.Reads == 2);

        Overlap(Check);

        // ---- what one read of the config costs
        string tempRoot = Directory.CreateTempSubdirectory("smst-settings").FullName;
        try
        {
            Counting store = new();
            ModFiles.Use(store);
            store.Put(ModConfig.UserFileName, """{"showRunStrength":false}""");
            store.Calls = store.ConfigReads = 0;
            DisplaySettings read = DisplaySettings.Read(ModFiles.UserRoot, _ => { });
            Check("read: the file's keys are what comes back", read == AllOn with { RunStrength = false });
            Check($"read: config.json is read once ({store.ConfigReads})", store.ConfigReads == 1);
            Check($"read: at most 3 storage calls ({store.Calls})", store.Calls <= 3);
            store.Put(ModConfig.UserFileName, "{ nonsense");
            Check("read: a broken file turns everything off", DisplaySettings.Read(ModFiles.UserRoot, _ => { }) == AllOff);
        }
        finally
        {
            ModFiles.Use(null);
            Directory.Delete(tempRoot, recursive: true);
        }

        Console.WriteLine(ok ? "settings-cache: all checks passed" : "settings-cache: FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>Refreshes overlapping each other and readers: nobody may see a value older than the last refresh
    /// that had finished when they asked.</summary>
    private static void Overlap(Action<string, bool> check)
    {
        // Each value carries the order of its read in its six flags (0 to 63).
        static DisplaySettings Numbered(int n) =>
            new((n & 1) != 0, (n & 2) != 0, (n & 4) != 0, (n & 8) != 0, (n & 16) != 0, (n & 32) != 0);
        static int Number(DisplaySettings s) => (s.CardStats ? 1 : 0) | (s.RunStrength ? 2 : 0) | (s.SynergyHints ? 4 : 0) |
            (s.EventStats ? 8 : 0) | (s.CardSuggestions ? 16 : 0) | (s.PathHints ? 32 : 0);

        bool passed = true;
        for (int round = 0; round < 200 && passed; round++)
        {
            int source = 0, finished = 0, stale = 0;
            SettingsCache cache = new(() =>
            {
                int n = Interlocked.Increment(ref source);
                if (n % 3 == 0) Thread.Yield();     // a slow read, for a later one to overtake
                return Numbered(n);
            });
            void Refresher()
            {
                for (int i = 0; i < 15; i++)
                {
                    int before = Volatile.Read(ref source);
                    cache.Refresh();
                    // At least one read newer than `before` has been stored.
                    int now;
                    do now = Volatile.Read(ref finished);
                    while (before + 1 > now && Interlocked.CompareExchange(ref finished, before + 1, now) != now);
                }
            }
            void Reader()
            {
                for (int i = 0; i < 500; i++)
                {
                    int atLeast = Volatile.Read(ref finished);
                    if (atLeast > 0 && (cache.Get() is not { } got || Number(got) < atLeast)) Interlocked.Increment(ref stale);
                }
            }
            Thread[] threads = [new(Refresher), new(Refresher), new(Reader), new(Reader)];
            foreach (Thread t in threads) t.Start();
            foreach (Thread t in threads) t.Join();
            passed = stale == 0 && cache.Get() is { } last && Number(last) == 30 && cache.Reads == 30;
        }
        check("refresh: overlapping refreshes and readers never see a value older than the last finished refresh", passed);
    }
}
