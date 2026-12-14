using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>A botnet file or the network did not match botnet_manifest.json: the loader refuses instead of guessing.</summary>
public sealed class BotNetRefusedException(string message) : Exception(message);

/// <summary>
/// The pinned botnet data (botnet_manifest.json, built into the .dll): sha256 and byte size of the model, the tokenizer
/// parameters, the vocabulary and the catalog, the model's input names and element types, and the encoder's reset flags.
/// Every loader (model, tokenizer, vocabulary) calls <see cref="RequireFile"/> on the file it is about to read and refuses on any
/// difference. No game types, so the probe can link it.
/// </summary>
public sealed class BotNetManifest
{
    public const string ResourceName = "botnet_manifest.json";

    public sealed record Entry(string Role, string Name, long Bytes, string Sha256);

    public IReadOnlyDictionary<string, Entry> Files { get; }
    public IReadOnlyList<(string Name, string Type)> OnnxInputs { get; }
    public IReadOnlyList<string> OnnxOutputs { get; }
    public int ResetFlags { get; }

    /// <summary>sha256 of the manifest text itself (lower-case hex); logged with every line.</summary>
    public string Hash { get; }

    private BotNetManifest(Dictionary<string, Entry> files, List<(string, string)> inputs, List<string> outputs, int flags, string hash)
    {
        Files = files;
        OnnxInputs = inputs;
        OnnxOutputs = outputs;
        ResetFlags = flags;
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

    public static BotNetManifest Parse(byte[] bytes)
    {
        using JsonDocument doc = JsonDocument.Parse(bytes);
        JsonElement root = doc.RootElement;
        if (root.GetProperty("version").GetInt32() != 1) throw new BotNetRefusedException("botnet_manifest.json: unknown version");
        var files = new Dictionary<string, Entry>();
        foreach (JsonProperty p in root.GetProperty("files").EnumerateObject())
            files[p.Name] = new Entry(p.Name, p.Value.GetProperty("name").GetString()!, p.Value.GetProperty("bytes").GetInt64(),
                p.Value.GetProperty("sha256").GetString()!.ToLowerInvariant());
        var inputs = root.GetProperty("onnx_inputs").EnumerateArray()
            .Select(e => (e[0].GetString()!, e[1].GetString()!)).ToList();
        var outputs = root.GetProperty("onnx_outputs").EnumerateArray().Select(e => e.GetString()!).ToList();
        return new BotNetManifest(files, inputs, outputs, root.GetProperty("reset_flags").GetInt32(),
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    // path -> (length, last write ticks) of a file already hashed and found right, so a second loader does not hash 80 MB again
    private static readonly Dictionary<string, (long Length, long Ticks)> Verified = [];

    /// <summary>Checks that the file at <paramref name="path"/> is the one the manifest pins for <paramref name="role"/> (size first, then sha256).
    /// Throws <see cref="BotNetRefusedException"/> when it is missing or differs.</summary>
    public void RequireFile(string role, string path)
    {
        if (!Files.TryGetValue(role, out Entry? e)) throw new BotNetRefusedException($"botnet manifest has no entry '{role}'");
        var info = new FileInfo(path);
        if (!info.Exists) throw new BotNetRefusedException($"{e.Name}: not found at {path}");
        if (info.Length != e.Bytes) throw new BotNetRefusedException($"{e.Name}: {info.Length} bytes, the manifest pins {e.Bytes}");
        string key = info.FullName;
        lock (Verified)
            if (Verified.TryGetValue(key, out var seen) && seen == (info.Length, info.LastWriteTimeUtc.Ticks)) return;
        string sha;
        using (FileStream f = File.OpenRead(path)) sha = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
        if (sha != e.Sha256) throw new BotNetRefusedException($"{e.Name}: sha256 {sha} is not the pinned {e.Sha256}");
        lock (Verified) Verified[key] = (info.Length, info.LastWriteTimeUtc.Ticks);
    }

    /// <summary>The manifest's file names in <paramref name="dir"/>, every one verified; throws on the first that is not.</summary>
    public void RequireDirectory(string dir)
    {
        foreach (Entry e in Files.Values) RequireFile(e.Role, Path.Combine(dir, e.Name));
    }

    public string PathOf(string dir, string role) => Path.Combine(dir, Files[role].Name);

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
