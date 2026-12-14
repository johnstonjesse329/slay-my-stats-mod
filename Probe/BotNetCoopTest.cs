using System.Diagnostics;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-coop (phase B, part 1): the mod path on co-op frames. The fixture (export_coop_fixture.py in the botpick_coop run folder) holds the
/// MOD encoder's frame of every card reward / Ancient decision of a host co-op run, with the host run's own 11 network tensors, the fp32
/// ONNX Runtime logits on them and the host's pick; <c>.seats.tsv</c> beside it has episode, step, acting seat, seat count, kind and whether
/// the host's frame equals the mod's. Checks per decision: the C# tokenizer reproduces all 11 host tensors, cond carries the real seat count
/// and the seats' characters (cond = ascension, n_seats, char of seats 0-3, 0 beyond the seat count), the graph engine's argmax equals the
/// host's pick. Counts per seat count and acting seat; any difference fails (a pick that differs from the bf16 GPU pick only inside the
/// bf16/fp32 noise is listed with its margin and still fails: the gate is exact).
/// </summary>
public static class BotNetCoopTest
{
    public static int SelfTest(string character, string fixturePath, string paramsPath, string modelPath, string? vocabPath = null)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        var fx = TokFixtureDecision.Read(fixturePath);
        string[] tsv = File.ReadAllLines(fixturePath + ".seats.tsv").Where(l => l.Length > 0).ToArray();
        if (tsv.Length != fx.Count) { Console.WriteLine($"FAIL: fixture has {fx.Count} decisions, seats.tsv {tsv.Length}"); return 1; }
        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? BotNetTokTest.DefaultVocab);
        var graph = SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphModel.Load(Path.Combine(modelPath, "graph.json"), Path.Combine(modelPath, "weights.bin"));
        SlayMyStats.SlayMyStatsCode.BotNet.Graph.Ops.MaxDegree = 1;
        var exec = new SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor(graph);
        var names = BotInputs.Names;
        var cells = new SortedDictionary<string, int[]>(); // key -> [decisions, tensors identical, cond ok, pick == host pick, host frame == mod frame]
        int errors = 0, badTensors = 0, badCond = 0, badPick = 0, badFrame = 0;
        for (int d = 0; d < fx.Count; d++)
        {
            string[] f = tsv[d].Split('\t');
            int seat = int.Parse(f[2]), nSeats = int.Parse(f[3]), kind = int.Parse(f[4]);
            bool frameSame = f[5] == "1";
            string key = $"{(kind == 5 ? "card_reward" : "ancient")} seats={nSeats} acting_seat={seat}";
            if (!cells.TryGetValue(key, out int[]? c)) cells[key] = c = new int[5];
            c[0]++;
            TokFixtureDecision x = fx[d];
            try
            {
                BotInputs inp = tok.Encode(x.Frame);
                var t = inp.Tensors();
                bool ok = true;
                for (int k = 0; k < names.Length && ok; k++)
                {
                    var (_, code, shape, want) = x.Inputs[k];
                    ok = code switch { 2 => t[k].Data is long[], 4 => t[k].Data is short[], 5 => t[k].Data is bool[], _ => false } && shape.SequenceEqual(t[k].Shape);
                    for (long i = 0; ok && i < want.Length; i++) ok = Equals(want.GetValue(i), t[k].Data.GetValue(i));
                }
                if (ok) c[1]++; else badTensors++;
                long[] cond = inp.Cond;
                bool condOk = cond[1] == nSeats;
                for (int s = 0; s < 4; s++) condOk &= s < nSeats ? cond[2 + s] > 1 : cond[2 + s] == 0;
                if (condOk) c[2]++; else badCond++;
                var o = exec.Run(inp.Tensors().Select(GraphBotEngine.ToTensor).ToArray());
                long cols = o[0].Shape[^1];
                float[] logits = o[0].F.Slice(0, (int)cols).ToArray();
                int arg = 0;
                for (int i = 1; i < logits.Length; i++) if (logits[i] > logits[arg]) arg = i;
                if (arg == x.Picked) c[3]++;
                else
                {
                    badPick++;
                    float margin = x.Picked >= 0 && x.Picked < logits.Length ? logits[arg] - logits[x.Picked] : float.NaN;
                    Console.WriteLine($"  PICK DIFFERS {key} decision {d} ({x.Identity}): C# {arg}, host {x.Picked}, fp32 margin {margin:G3}, ORT fp32 argmax {x.OrtArgmax}");
                }
                if (frameSame) c[4]++; else badFrame++;
            }
            catch (Exception e)
            {
                errors++;
                Console.WriteLine($"decision {d} {key}: {e.GetType().Name}: {e.Message}");
            }
        }
        Console.WriteLine("per kind / seat count / acting seat: decisions | all 11 tensors identical | cond right | C# pick == host pick | host frame == mod frame");
        foreach (var (k, v) in cells) Console.WriteLine($"  {k}: {v[0]} | {v[1]} | {v[2]} | {v[3]} | {v[4]}");
        Console.WriteLine($"decisions {fx.Count}: errors {errors}, tensor mismatches {badTensors}, cond wrong {badCond}, pick differs {badPick}, host frame != mod frame {badFrame}");
        bool pass = errors == 0 && badTensors == 0 && badCond == 0 && badPick == 0 && badFrame == 0 && fx.Count > 0;
        Console.WriteLine(pass ? "PASS" : "FAIL");
        return pass ? 0 : 1;
    }
}
