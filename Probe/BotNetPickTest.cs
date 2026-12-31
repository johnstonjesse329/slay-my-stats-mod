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
        var runPicks = new Dictionary<long, int>(); // the action the host's run took (bf16): what the loop-ban memory records
        foreach (string line in File.ReadLines(picksPath))
        {
            string[] p = line.Split(' ');
            if (p.Length >= 4) picks[long.Parse(p[0])] = (int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            if (p.Length >= 6) hists[long.Parse(p[0])] = (p[4], p[5]);
            if (p.Length >= 7) runPicks[long.Parse(p[0])] = int.Parse(p[6]);
        }

        var labels = new List<string> { "?", "shop", "card_select" };
        bool v2 = framesPath.EndsWith(".frames2.bin", StringComparison.Ordinal); // every kind, with the acting seat and the seat count
        var frames = new List<(int Label, long Seq, int Episode, int Step, byte[] Frame, string[] Actions, int Seat, int Seats)>();
        using (var f = new BinaryReader(File.OpenRead(framesPath), Encoding.UTF8))
        {
            while (f.BaseStream.Position < f.BaseStream.Length)
            {
                int label;
                if (v2)
                {
                    string name2 = f.ReadString();
                    label = labels.IndexOf(name2);
                    if (label < 0)
                    {
                        labels.Add(name2);
                        label = labels.Count - 1;
                    }
                }
                else
                {
                    label = f.ReadInt32();
                }
                long seq = f.ReadInt64();
                int ep = f.ReadInt32(), step = f.ReadInt32();
                int seat = 0, seats = 1;
                if (v2)
                {
                    seat = f.ReadInt32();
                    seats = f.ReadInt32();
                }
                byte[] frame = f.ReadBytes(f.ReadInt32());
                var acts = new string[f.ReadInt32()];
                for (int i = 0; i < acts.Length; i++) acts[i] = f.ReadString();
                frames.Add((label, seq, ep, step, frame, acts, seat, seats));
            }
        }

        BotTokenizer tok = BotTokenizer.Load(paramsPath, entry, vocabPath ?? BotNetTokTest.DefaultVocab, BotNetTokTest.DefaultRatings);
        var graph = SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphModel.Load(Path.Combine(modelPath, "graph.json"), Path.Combine(modelPath, "weights.bin"));
        SlayMyStats.SlayMyStatsCode.BotNet.Graph.Ops.MaxDegree = 2; // the mod runs two threads
        var exec = new SlayMyStats.SlayMyStatsCode.BotNet.Graph.GraphExecutor(graph);

        int nl = labels.Count;
        // The mod keeps one loop-ban memory for its own seat (BotNetService): one state per acting seat, fed in frame order (v2 files only).
        var cycles = new Dictionary<(int Episode, int Seat), BotCycleState>();
        var total = new int[nl];
        var equal = new int[nl];
        var missing = new int[nl];
        var errors = new int[nl];
        var histDiff = new int[nl];
        var maskDiff = new int[nl];
        var times = new List<double>();
        foreach (var x in frames)
        {
            string name = labels[x.Label];
            total[x.Label]++;
            if (!picks.TryGetValue(x.Seq, out var hp))
            {
                missing[x.Label]++;
                Console.WriteLine($"{name} seq {x.Seq}: no host pick recorded");
                continue;
            }
            try
            {
                BotCycleState? cyc = null;
                if (v2 && runPicks.Count > 0)
                {
                    if (!cycles.TryGetValue((x.Episode, x.Seat), out cyc)) cycles[(x.Episode, x.Seat)] = cyc = new BotCycleState();
                }
                var watch = System.Diagnostics.Stopwatch.StartNew();
                BotInputs inp = tok.Encode(x.Frame, cyc);
                if (cyc != null && runPicks.TryGetValue(x.Seq, out int rp)) cyc.Record(rp);
                if (hists.TryGetValue(x.Seq, out var hm))
                {
                    string h = string.Join(",", inp.History.Select(v => (int)v));
                    string m = new string(inp.ActMask.Select(v => v ? '1' : '0').ToArray());
                    if (h != hm.Hist) { histDiff[x.Label]++; if (histDiff[x.Label] <= 3) Console.WriteLine($"{name} seq {x.Seq}: history differs, run last 8 [{string.Join(",", hm.Hist.Split(',').TakeLast(8))}] mod last 8 [{string.Join(",", h.Split(',').TakeLast(8))}]"); }
                    if (m != hm.Mask) { maskDiff[x.Label]++; if (maskDiff[x.Label] <= 3) Console.WriteLine($"{name} seq {x.Seq}: act_mask differs, run {hm.Mask} mod {m}"); }
                }
                var o = exec.Run(inp.Tensors().Select(GraphBotEngine.ToTensor).ToArray());
                times.Add(watch.Elapsed.TotalMilliseconds);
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
                    Console.WriteLine($"{name} seq {x.Seq} ep {x.Episode} step {x.Step} seat {x.Seat}/{x.Seats}: mod pick {arg} ({x.Actions[arg]}) != host pick {hp.Pick} ({(hp.Pick < x.Actions.Length ? x.Actions[hp.Pick] : "?")}), logit margin {margin:G4}, n_actions {x.Actions.Length}, logits {logits.Length}");
                }
            }
            catch (Exception e)
            {
                errors[x.Label]++;
                Console.WriteLine($"{name} seq {x.Seq}: {e.GetType().Name}: {e.Message}");
            }
        }

        int bad = 0;
        for (int l = 1; l < nl; l++)
        {
            Console.WriteLine($"{labels[l]}: frames {total[l]}, mod pick = host pick {equal[l]}, no host pick {missing[l]}, exceptions {errors[l]}, history differs {histDiff[l]}, act_mask differs {maskDiff[l]}");
            bad += errors[l] + missing[l] + (total[l] - equal[l]);
        }
        times.Sort();
        if (times.Count > 0) Console.WriteLine($"ms per screen (tokenizer + network, 2 threads): median {times[times.Count / 2]:F0}, p95 {times[times.Count * 95 / 100]:F0}, screens {times.Count}");
        return bad == 0 ? 0 : 1;
    }
}
