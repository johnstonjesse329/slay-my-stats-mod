using Microsoft.ML.OnnxRuntime;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>One input tensor: a typed array (long, short, bool or float) in C order and its shape.</summary>
public readonly record struct OnnxInput(string Name, Array Data, long[] Shape);

/// <summary>Runs the spirenet policy network through ONNX Runtime on the CPU. Plain C#, no game types.</summary>
public sealed class OnnxPolicy : IDisposable
{
    private readonly SessionOptions _options;
    private readonly InferenceSession _session = null!;
    private readonly RunOptions _runOptions = new();

    /// <summary>Policies created in this process (the flag-off test reads it).</summary>
    public static int Created;

    /// <summary>Loads the model after the manifest has vouched for the file; refuses (BotNetRefusedException) a file or a graph that differs.</summary>
    public OnnxPolicy(string modelPath, BotNetManifest.CharacterEntry character, int intraOpThreads = 4)
    {
        BotNetManifest.RequireFile(character.Model, modelPath);
        BotNetNative.Install();
        _options = new SessionOptions { IntraOpNumThreads = intraOpThreads, InterOpNumThreads = 1 };
        try
        {
            _session = new InferenceSession(modelPath, _options);
            BotNetManifest.Current.RequireGraph(InputInfo, _session.OutputMetadata.Keys.ToList());
        }
        catch
        {
            _session?.Dispose();
            _options.Dispose();
            throw;
        }
        Interlocked.Increment(ref Created);
    }

    /// <summary>The graph's input names and element types, in the order the graph declares them.</summary>
    public IReadOnlyList<(string Name, string Type)> InputInfo =>
        _session.InputMetadata.Select(kv => (kv.Key, kv.Value.ElementDataType.ToString())).ToList();

    /// <summary>One forward pass. Inputs in the graph's order. Returns the logits of row 0 (all padded entries, masked ones
    /// are -inf) and the value of row 0.</summary>
    public (float[] Logits, float Value) Run(IReadOnlyList<OnnxInput> inputs)
    {
        var values = new List<OrtValue>(inputs.Count);
        try
        {
            var names = new string[inputs.Count];
            for (int i = 0; i < inputs.Count; i++)
            {
                names[i] = inputs[i].Name;
                values.Add(Wrap(inputs[i]));
            }

            using var outs = _session.Run(_runOptions, names, values, ["logits", "value"]);
            float[] logits = outs[0].GetTensorDataAsSpan<float>().ToArray();
            long cols = outs[0].GetTensorTypeAndShape().Shape[^1];
            if (logits.Length != cols) logits = logits.AsSpan(0, (int)cols).ToArray();
            float value = outs[1].GetTensorDataAsSpan<float>()[0];
            return (logits, value);
        }
        finally
        {
            foreach (OrtValue v in values) v.Dispose();
        }
    }

    private static OrtValue Wrap(OnnxInput x) => x.Data switch
    {
        long[] a => OrtValue.CreateTensorValueFromMemory(a, x.Shape),
        short[] a => OrtValue.CreateTensorValueFromMemory(a, x.Shape),
        bool[] a => OrtValue.CreateTensorValueFromMemory(a, x.Shape),
        float[] a => OrtValue.CreateTensorValueFromMemory(a, x.Shape),
        int[] a => OrtValue.CreateTensorValueFromMemory(a, x.Shape),
        _ => throw new ArgumentException($"input {x.Name}: unsupported array type {x.Data.GetType()}")
    };

    public void Dispose()
    {
        _runOptions.Dispose();
        _session.Dispose();
        _options.Dispose();
    }
}
