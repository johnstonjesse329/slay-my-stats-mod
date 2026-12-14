using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-coop-gap: how much do the remote seats' GLOBAL 52-59 matter. Each decision of a co-op fixture is encoded as dumped (exact: the
/// host's bookkeeping) and again with every seat's screen / status words set the way the old live default left them (room screen for the
/// room kind, only the shared-event vote bit), then the graph engine's pick is compared.
/// </summary>
public static class BotNetCoopGapTest
{
    private const int Screen0 = 16 + 52, Status0 = 16 + 56;

    public static int SelfTest(string character, string[] fixturePaths, string paramsPath, string modelPath, string? vocabPath = null)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? BotNetTokTest.DefaultVocab);
        var graph = SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphModel.Load(Path.Combine(modelPath, "graph.json"), Path.Combine(modelPath, "weights.bin"));
        SlayMyStats.SlayMyStatsCode.BotNet.Graph.Ops.MaxDegree = 1;
        var exec = new SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor(graph);
        var cells = new SortedDictionary<string, int[]>(); // [decisions, frames whose 52-59 differ, picks changed]
        foreach (string fixturePath in fixturePaths)
        {
            var fx = TokFixtureDecision.Read(fixturePath);
            string[] tsv = File.ReadAllLines(fixturePath + ".seats.tsv").Where(l => l.Length > 0).ToArray();
            for (int d = 0; d < fx.Count; d++)
            {
                string[] f = tsv[d].Split('\t');
                int seat = int.Parse(f[2]), nSeats = int.Parse(f[3]), kind = int.Parse(f[4]);
                int room = kind == 5 ? 0 : 6; // card reward: a finished combat room (no screen); ancient: the event room
                byte[] alt = (byte[])fx[d].Frame.Clone();
                bool differs = false;
                for (int s = 0; s < 4; s++)
                {
                    int sc = s < nSeats ? room : 0;
                    int oldSc = BitConverter.ToInt32(alt, (Screen0 + s) * 4);
                    int oldSt = BitConverter.ToInt32(alt, (Status0 + s) * 4);
                    int newSt = oldSt & 8;
                    if (s != seat && oldSc != sc) differs = true;
                    if (oldSt != newSt) differs = true;
                    if (s != seat) BitConverter.TryWriteBytes(alt.AsSpan((Screen0 + s) * 4), sc);
                    BitConverter.TryWriteBytes(alt.AsSpan((Status0 + s) * 4), newSt);
                }
                int a = Pick(tok, exec, fx[d].Frame), b = Pick(tok, exec, alt);
                string key = $"{(kind == 5 ? "card_reward" : "ancient")} seats={nSeats}";
                if (!cells.TryGetValue(key, out int[]? c)) cells[key] = c = new int[3];
                c[0]++;
                if (differs) c[1]++;
                if (a != b) c[2]++;
            }
        }
        Console.WriteLine("kind / seat count: decisions | frames with remote GLOBAL 52-59 off the live default | picks changed");
        int[] tot = new int[3];
        foreach (var (k, v) in cells) { Console.WriteLine($"  {k}: {v[0]} | {v[1]} | {v[2]}"); for (int i = 0; i < 3; i++) tot[i] += v[i]; }
        Console.WriteLine($"total: {tot[0]} | {tot[1]} | {tot[2]}");
        return 0;
    }

    private static int Pick(BotTokenizer tok, SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor exec, byte[] frame)
    {
        var o = exec.Run(tok.Encode(frame).Tensors().Select(GraphBotEngine.ToTensor).ToArray());
        long cols = o[0].Shape[^1];
        float[] l = o[0].F.Slice(0, (int)cols).ToArray();
        int arg = 0;
        for (int i = 1; i < l.Length; i++) if (l[i] > l[arg]) arg = i;
        return arg;
    }
}
