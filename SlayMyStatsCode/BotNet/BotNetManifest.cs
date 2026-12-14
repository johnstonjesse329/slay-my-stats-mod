using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>A botnet file or the network did not match botnet_manifest.json: the loader refuses instead of guessing.</summary>
public sealed class BotNetRefusedException(string message) : Exception(message);

/// <summary>
/// The pinned botnet data (botnet_manifest.json, version 2, built into the .dll, written by tools/botnet_manifest.py): per character the
/// sha256 and byte size of its model, tokenizer parameters and tokenizer config, its checkpoint version and encoder reset flags; the shared
/// vocabulary and catalog; and the model input names and element types every model must have. Every loader (model, tokenizer, vocabulary)
/// calls <see cref="RequireFile"/> on the file it is about to read and refuses on any difference. A character with no entry is inactive.
/// Layout beside the mod's .dll: botnet\&lt;character, lower case&gt;\{model, tok_params.bin, tok_params.json} and botnet\vocab\{vocab.json, catalog.json}.
/// No game types, so the probe can link it.
/// </summary>
public sealed class BotNetManifest
{
    public const string ResourceName = "botnet_manifest.json";

    public sealed record Entry(string Role, string Name, long Bytes, string Sha256);

    /// <summary>One character's network: its three files, the checkpoint it came from and the encoder's reset flags.</summary>
    public sealed record CharacterEntry(string Id, int CheckpointVersion, int ResetFlags, Entry Model, Entry TokParams, Entry TokJson,
        Entry? Graph = null, Entry? Weights = null)
    {
        /// <summary>The folder under botnet\ holding this character's files.</summary>
        public string FolderName => Id.ToLowerInvariant();
    }

    /// <summary>The shared files: "vocab" and "catalog".</summary>
    public IReadOnlyDictionary<string, Entry> Shared { get; }
    public IReadOnlyDictionary<string, CharacterEntry> Characters { get; }
    public IReadOnlyList<(string Name, string Type)> OnnxInputs { get; }
    public IReadOnlyList<string> OnnxOutputs { get; }

    /// <summary>sha256 of the manifest text itself (lower-case hex); logged with every line.</summary>
    public string Hash { get; }

    private BotNetManifest(Dictionary<string, Entry> shared, Dictionary<string, CharacterEntry> characters, List<(string, string)> inputs, List<string> outputs, string hash)
    {
        Shared = shared;
        Characters = characters;
        OnnxInputs = inputs;
        OnnxOutputs = outputs;
        Hash = hash;
    }

    private static BotNetManifest? _current;

    /// <summary>The manifest built into this assembly; the probe's copy is the same file.</summary>
    public static BotNetManifest Current => _current ??= FromEmbedded();

    private static BotNetManifest FromEmbedded()
    {
        using Stream? s = typeof(BotNetManifest).Assembly.GetManifestResourceStream(ResourceName);
        if (s == null) throw new BotNetRefusedException("botnet_manifest.json is not built into this assembly");
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return Parse(ms.ToArray());
    }

    private static Entry ReadEntry(string role, JsonElement e) =>
        new(role, e.GetProperty("name").GetString()!, e.GetProperty("bytes").GetInt64(), e.GetProperty("sha256").GetString()!.ToLowerInvariant());

    public static BotNetManifest Parse(byte[] bytes)
    {
        using JsonDocument doc = JsonDocument.Parse(bytes);
        JsonElement root = doc.RootElement;
        if (root.GetProperty("version").GetInt32() != 2) throw new BotNetRefusedException("botnet_manifest.json: unknown version");
        var shared = new Dictionary<string, Entry>();
        foreach (JsonProperty p in root.GetProperty("shared").EnumerateObject()) shared[p.Name] = ReadEntry(p.Name, p.Value);
        var chars = new Dictionary<string, CharacterEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty p in root.GetProperty("characters").EnumerateObject())
        {
            JsonElement c = p.Value;
            string id = p.Name.ToUpperInvariant();
            chars[id] = new CharacterEntry(id, c.GetProperty("checkpoint_version").GetInt32(), c.GetProperty("reset_flags").GetInt32(),
                ReadEntry("model", c.GetProperty("model")), ReadEntry("tok_params", c.GetProperty("tok_params")), ReadEntry("tok_json", c.GetProperty("tok_json")),
                c.TryGetProperty("graph", out JsonElement g) ? ReadEntry("graph", g) : null,
                c.TryGetProperty("weights", out JsonElement w) ? ReadEntry("weights", w) : null);
        }
        var inputs = root.GetProperty("onnx_inputs").EnumerateArray()
            .Select(e => (e[0].GetString()!, e[1].GetString()!)).ToList();
        var outputs = root.GetProperty("onnx_outputs").EnumerateArray().Select(e => e.GetString()!).ToList();
        return new BotNetManifest(shared, chars, inputs, outputs, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    /// <summary>The character's entry, or null when the manifest has none (the character stays inactive).</summary>
    public CharacterEntry? Find(string? characterId) =>
        characterId != null && Characters.TryGetValue(characterId, out CharacterEntry? c) ? c : null;

    public CharacterEntry Require(string? characterId) =>
        Find(characterId) ?? throw new BotNetRefusedException($"the botnet manifest has no entry for {characterId ?? "no character"}");

    // path -> (length, last write ticks) of a file already hashed and found right, so a second loader does not hash 80 MB again
    private static readonly Dictionary<string, (long Length, long Ticks)> Verified = [];

    /// <summary>Checks that the file at <paramref name="path"/> is the one the manifest pins in <paramref name="e"/> (size first, then sha256).
    /// Throws <see cref="BotNetRefusedException"/> when it is missing or differs.</summary>
    public static void RequireFile(Entry e, string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new BotNetRefusedException($"{e.Name}: not found at {path}");
        if (info.Length != e.Bytes) throw new BotNetRefusedException($"{e.Name}: {info.Length} bytes, the manifest pins {e.Bytes}");
        string key = info.FullName + "|" + e.Sha256;
        lock (Verified)
            if (Verified.TryGetValue(key, out var seen) && seen == (info.Length, info.LastWriteTimeUtc.Ticks)) return;
        string sha;
        using (FileStream f = File.OpenRead(path)) sha = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
        if (sha != e.Sha256) throw new BotNetRefusedException($"{e.Name}: sha256 {sha} is not the pinned {e.Sha256}");
        lock (Verified) Verified[key] = (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    /// <summary>Checks a shared file by role ("vocab" or "catalog"); the vocabulary loader calls this.</summary>
    public void RequireFile(string sharedRole, string path)
    {
        if (!Shared.TryGetValue(sharedRole, out Entry? e)) throw new BotNetRefusedException($"botnet manifest has no shared entry '{sharedRole}'");
        RequireFile(e, path);
    }

    /// <summary>The shared files (vocab, catalog) in <paramref name="botnetDir"/>\vocab, every one verified.</summary>
    public void RequireShared(string botnetDir)
    {
        foreach (Entry e in Shared.Values) RequireFile(e, Path.Combine(botnetDir, "vocab", e.Name));
    }

    /// <summary>The character's three files in <paramref name="botnetDir"/>\&lt;character&gt;, every one verified.</summary>
    public void RequireCharacter(string botnetDir, CharacterEntry c)
    {
        foreach (Entry e in new[] { c.Model, c.TokParams, c.TokJson }) RequireFile(e, Path.Combine(botnetDir, c.FolderName, e.Name));
    }

    /// <summary>The files of the plain-C# engine in <paramref name="botnetDir"/>\&lt;character&gt;: tokenizer parameters, tokenizer config, graph.json and weights.bin, every one verified.
    /// Refuses when the manifest pins no graph / weights for the character.</summary>
    public void RequireManagedCharacter(string botnetDir, CharacterEntry c)
    {
        if (c.Graph == null || c.Weights == null) throw new BotNetRefusedException($"the botnet manifest pins no graph.json / weights.bin for {c.Id}");
        foreach (Entry e in new[] { c.TokParams, c.TokJson, c.Graph, c.Weights }) RequireFile(e, Path.Combine(botnetDir, c.FolderName, e.Name));
    }

    public static string PathOf(string botnetDir, CharacterEntry c, Entry e) => Path.Combine(botnetDir, c.FolderName, e.Name);
    public string SharedPath(string botnetDir, string role) => Path.Combine(botnetDir, "vocab", Shared[role].Name);

    /// <summary>The loaded network's inputs and outputs must be exactly the pinned names and element types, in order.</summary>
    public void RequireGraph(IReadOnlyList<(string Name, string Type)> inputs, IReadOnlyList<string> outputs)
    {
        if (inputs.Count != OnnxInputs.Count)
            throw new BotNetRefusedException($"the network has {inputs.Count} inputs, the manifest pins {OnnxInputs.Count}");
        for (int i = 0; i < inputs.Count; i++)
            if (inputs[i] != OnnxInputs[i])
                throw new BotNetRefusedException($"network input {i} is {inputs[i].Name}:{inputs[i].Type}, the manifest pins {OnnxInputs[i].Name}:{OnnxInputs[i].Type}");
        if (!outputs.SequenceEqual(OnnxOutputs))
            throw new BotNetRefusedException($"network outputs are {string.Join(",", outputs)}, the manifest pins {string.Join(",", OnnxOutputs)}");
    }
}
