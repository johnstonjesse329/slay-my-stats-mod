using System.Text;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.Probe;

/// <summary>
/// botnet-pick &lt;character&gt; &lt;frames.bin&gt; &lt;picks.txt&gt; &lt;model dir with graph.json + weights.bin&gt; &lt;tok_params.bin&gt; [vocab]: the mod path (C# tokenizer + graph engine) on the shop / card_select frames
/// that the host parity harness recorded (SPIREHOST_BOTNET_PARITY + ".frames.bin": per frame label, hook sequence number, episode, step, frame
/// bytes, decoded actions as "Verb|Kind|Id|Slot"), against the pick the host's run took (picks.txt: "seq pick n_actions kind", written by
/// onnx_spike/botpick_enc_b/make_picks.py from the net dump). Prints per label: frames, picks equal, differing frames with the logit margin.
/// </summary>
public static class BotNetPickTest
{
    public static int Run(string character, string framesPath, string picksPath, string modelPath, string paramsPath, string? vocabPath = null)
    {
        BotNetManifest.CharacterEntry entry = BotNetManifest.Current.Require(character);
        var picks = new Dictionary<long, (int Pick, int N, int Kind)>();
        var hists = new Dictionary<long, (string Hist, string Mask)>();
        foreach (string line in File.ReadLines(picksPath))
        {
            string[] p = line.Split(' ');
            if (p.Length >= 4) picks[long.Parse(p[0])] = (int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            if (p.Length >= 6) hists[long.Parse(p[0])] = (p[4], p[5]);
        }

        var frames = new List<(int Label, long Seq, int Episode, int Step, byte[] Frame, string[] Actions)>();
        using (var f = new BinaryReader(File.OpenRead(framesPath), Encoding.UTF8))
        {
            while (f.BaseStream.Position < f.BaseStream.Length)
            {
                int label = f.ReadInt32();
                long seq = f.ReadInt64();
                int ep = f.ReadInt32(), step = f.ReadInt32();
                byte[] frame = f.ReadBytes(f.ReadInt32());
                var acts = new string[f.ReadInt32()];
                for (int i = 0; i < acts.Length; i++) acts[i] = f.ReadString();
                frames.Add((label, seq, ep, step, frame, acts));
            }
        }

        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? BotNetTokTest.DefaultVocab, BotNetTokTest.DefaultRatings);
        var graph = SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphModel.Load(Path.Combine(modelPath, "graph.json"), Path.Combine(modelPath, "weights.bin"));
        SlayMyStats.SlayMyStatsCode.BotNet.Graph.Ops.MaxDegree = 1;
        var exec = new SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor(graph);

        var total = new int[3];
        var equal = new int[3];
        var missing = new int[3];
        var errors = new int[3];
        var histDiff = new int[3];
        var maskDiff = new int[3];
        foreach (var x in frames)
        {
            string name = x.Label == 1 ? "shop" : "card_select";
            total[x.Label]++;
            if (!picks.TryGetValue(x.Seq, out var hp))
            {
                missing[x.Label]++;
                Console.WriteLine($"{name} seq {x.Seq}: no host pick recorded");
                continue;
            }
            try
            {
                BotInputs inp = tok.Encode(x.Frame);
                if (hists.TryGetValue(x.Seq, out var hm))
                {
                    string h = string.Join(",", inp.History.Select(v => (int)v));
                    string m = new string(inp.ActMask.Select(v => v ? '1' : '0').ToArray());
                    if (h != hm.Hist) { histDiff[x.Label]++; if (histDiff[x.Label] <= 3) Console.WriteLine($"{name} seq {x.Seq}: history differs, run last 8 [{string.Join(",", hm.Hist.Split(',').TakeLast(8))}] mod last 8 [{string.Join(",", h.Split(',').TakeLast(8))}]"); }
                    if (m != hm.Mask) { maskDiff[x.Label]++; if (maskDiff[x.Label] <= 3) Console.WriteLine($"{name} seq {x.Seq}: act_mask differs, run {hm.Mask} mod {m}"); }
                }
                var o = exec.Run(inp.Tensors().Select(GraphBotEngine.ToTensor).ToArray());
                long cols = o[0].Shape[^1];
                float[] logits = o[0].F.Slice(0, (int)cols).ToArray();
                int n = Math.Min(logits.Length, x.Actions.Length);
                int arg = 0;
                for (int i = 1; i < n; i++) if (logits[i] > logits[arg]) arg = i;
                if (arg == hp.Pick)
                {
                    equal[x.Label]++;
                }
                else
                {
                    float margin = hp.Pick < logits.Length ? logits[arg] - logits[hp.Pick] : float.NaN;
                    Console.WriteLine($"{name} seq {x.Seq} ep {x.Episode} step {x.Step}: mod pick {arg} ({x.Actions[arg]}) != host pick {hp.Pick} ({(hp.Pick < x.Actions.Length ? x.Actions[hp.Pick] : "?")}), logit margin {margin:G4}, n_actions {x.Actions.Length}, logits {logits.Length}");
                }
            }
            catch (Exception e)
            {
                errors[x.Label]++;
                Console.WriteLine($"{name} seq {x.Seq}: {e.GetType().Name}: {e.Message}");
            }
        }

        foreach (int l in new[] { 1, 2 })
        {
            Console.WriteLine($"{(l == 1 ? "shop" : "card_select")}: frames {total[l]}, mod pick = host pick {equal[l]}, no host pick {missing[l]}, exceptions {errors[l]}, history differs {histDiff[l]}, act_mask differs {maskDiff[l]}");
        }
        return errors[1] + errors[2] + missing[1] + missing[2] + (total[1] - equal[1]) + (total[2] - equal[2]) == 0 ? 0 : 1;
    }
}
