using SlayMyStats.SlayMyStatsCode;
using SlayMyStats.SlayMyStatsCode.BotNet;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-virtual: the bot loads the way the game loads it, from the virtual shipped folder ("/ModFolder/botnet") through an in-memory
/// store holding the real shipped files (laid out as tools/botnet_stage.py lays them out). Every character's full engine is built, the
/// removal rule included, both with the removal-ratings path from the manifest and with the tokenizer's own fallback. Also pins that
/// ModFiles reads a virtual root spelled with either separator (Path.GetDirectoryName / Path.Combine turn "/ModFolder" into "\ModFolder").
/// </summary>
public static class BotNetVirtualTest
{
    private sealed class Shipped : IModStore
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.Ordinal);
        public byte[]? ReadBytes(string name) => null;
        public bool WriteBytes(string name, byte[] bytes) => false;
        public bool AppendBytes(string name, byte[] bytes) => false;
        public bool Exists(string name) => false;
        public bool FolderExists(string name) => false;
        public bool CreateFolder(string name) => false;
        public bool Delete(string name) => false;
        public bool Move(string from, string to) => false;
        public IReadOnlyList<string> List(string folder) => [];
        public string? ReadShippedText(string name) => Files.TryGetValue(name, out byte[]? b) ? System.Text.Encoding.UTF8.GetString(b) : null;
        public byte[]? ReadShippedBytes(string name) => Files.GetValueOrDefault(name);
        public bool ShippedExists(string name) => Files.ContainsKey(name);
    }

    public static int SelfTest()
    {
        int fail = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) fail++;
        }

        // The same sources botnet_stage.py copies from (tools/botnet_manifest.py's defaults).
        const string spike = @"E:\GitHub repos\slay-my-stats\local_data\sim_learn\spirenet\onnx_spike";
        BotNetManifest m = BotNetManifest.Current;
        var store = new Shipped();
        bool sources = true;
        foreach (var (role, e) in m.Shared)
        {
            string src = role == "removal_ratings" ? BotNetTokTest.DefaultRatings : Path.Combine(Path.GetDirectoryName(BotNetTokTest.DefaultVocab)!, e.Name);
            if (!File.Exists(src)) { sources = false; Console.WriteLine($"  missing source {src}"); continue; }
            store.Files[$"botnet/vocab/{e.Name}"] = File.ReadAllBytes(src);
        }
        foreach (BotNetManifest.CharacterEntry c in m.Characters.Values)
        {
            string chDir = c.FolderName == "ironclad" ? spike : Path.Combine(spike, c.FolderName);
            foreach (BotNetManifest.Entry e in new[] { c.TokParams, c.TokJson, c.Graph, c.Weights })
            {
                string src = Path.Combine(e == c.Graph || e == c.Weights ? Path.Combine(spike, "managed", c.FolderName) : chDir, e.Name);
                if (!File.Exists(src)) { sources = false; Console.WriteLine($"  missing source {src}"); continue; }
                store.Files[$"botnet/{c.FolderName}/{e.Name}"] = File.ReadAllBytes(src);
            }
        }
        Check(sources, "the shipped botnet files are all found at the staging sources");

        ModFiles.Use(store);
        try
        {
            const string dir = ModFiles.ShippedRoot + "/botnet";
            string vocab = m.SharedPath(dir, "vocab");
            Check(ModFiles.Exists(vocab), "the shared vocabulary resolves under the shipped root");
            string back = vocab.Replace('/', '\\');
            Check(ModFiles.Exists(back), "the same path spelled with backslashes resolves as shipped");
            Check(ModFiles.Exists(@"\ModFolder\botnet\vocab\" + m.Shared["vocab"].Name), @"\ModFolder\x resolves as shipped");
            Check(ModFiles.Exists(@"/ModFolder\botnet/vocab\" + m.Shared["vocab"].Name), @"/ModFolder\x resolves as shipped");
            Check(ModFiles.IsVirtual(@"\ModStorage\x") && ModFiles.IsVirtual(@"/ModStorage\x"), "a backslash-spelled storage root is virtual");
            Check(!ModFiles.IsVirtual(@"\ModFolderX\x") && !ModFiles.IsVirtual(@"/ModFolders") && !ModFiles.IsVirtual(@"C:\ModFolder\x"), "a longer name or a drive path is not a virtual root");
            Check(ModFiles.Show(@"\ModFolder\botnet\a.json") == "the mod's folder/botnet/a.json", "a backslash-spelled shipped path is shown as the mod's folder");
            bool refused = false;
            try { ModFiles.WriteAllText(@"\ModFolder\botnet\x.json", "x"); } catch (IOException) { refused = true; }
            Check(refused, "a backslash-spelled shipped path stays read-only");

            // BotNetLive.Start's load of the shared files, then every character's engine as the factory builds it.
            try
            {
                m.RequireShared(dir);
                VocabLoader.Loaded v = VocabLoader.Load(m.SharedPath(dir, "vocab"), m.SharedPath(dir, "catalog"));
                Check(v.Vocab != null, "the shared files verify and the vocabulary loads from the virtual folder");
            }
            catch (Exception e) { Check(false, $"the shared files load from the virtual folder ({e.Message})"); }

            Func<string, IBotEngine> factory = BotNetService.EngineFactory(dir);
            foreach (BotNetManifest.CharacterEntry c in m.Characters.Values)
            {
                try
                {
                    using IBotEngine engine = factory(c.Id);
                    Check(true, $"{c.Id}: the full engine loads from {dir}");
                }
                catch (Exception e) { Check(false, $"{c.Id}: the full engine loads from {dir} ({e.GetType().Name}: {e.Message})"); }
                try
                {
                    // the tokenizer's own way to find the ratings next to the vocabulary, with no explicit path
                    BotTokenizer.Load(BotNetManifest.PathOf(dir, c, c.TokParams), c, m.SharedPath(dir, "vocab"));
                    Check(true, $"{c.Id}: the removal ratings are found next to the vocabulary without an explicit path");
                }
                catch (Exception e) { Check(false, $"{c.Id}: the removal ratings are found next to the vocabulary ({e.Message})"); }
            }
        }
        finally { ModFiles.Use(null); }

        Console.WriteLine(fail == 0 ? "botnet-virtual: all passed" : $"botnet-virtual: {fail} FAILED");
        return fail == 0 ? 0 : 1;
    }
}
