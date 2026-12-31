// Adapted from spirenet py/native/spire_native.c and py/spire/tokenize.py. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>The 11 network inputs of one decision (batch of 1), in the dtypes and padded shapes the model is fed: int64
/// types / rel / dest / edges / cond, int16 raw / history, bool masks. Plain arrays in C order; no ONNX Runtime types.</summary>
public sealed class BotInputs
{
    public required long[] Types { get; init; }      // (M)
    public required short[] Raw { get; init; }       // (M, width)
    public required long[] Rel { get; init; }        // (M, 3)
    public required long[] Dest { get; init; }       // (M)
    public required long[] Edges { get; init; }      // (Ne, 3)
    public required bool[] TokMask { get; init; }    // (1, T)
    public required bool[] ActMask { get; init; }    // (1, A)
    public required bool[] KidMask { get; init; }    // (Nk)
    public required bool[] VarMask { get; init; }    // (Nv)
    public required long[] Cond { get; init; }       // (1, 6)
    public required short[] History { get; init; }   // (1, 197)
    public required int Width { get; init; }

    /// <summary>The model's input names, in the graph's order.</summary>
    public static readonly string[] Names =
        ["types", "raw", "rel", "dest", "edges", "tok_mask", "act_mask", "kid_mask", "var_mask", "cond", "history"];

    /// <summary>Name, data and shape of each input, in the graph's order.</summary>
    public (string Name, Array Data, long[] Shape)[] Tensors() =>
    [
        ("types", Types, [Types.Length]),
        ("raw", Raw, [Types.Length, Width]),
        ("rel", Rel, [Types.Length, 3]),
        ("dest", Dest, [Types.Length]),
        ("edges", Edges, [Edges.Length / 3, 3]),
        ("tok_mask", TokMask, [1, TokMask.Length]),
        ("act_mask", ActMask, [1, ActMask.Length]),
        ("kid_mask", KidMask, [KidMask.Length]),
        ("var_mask", VarMask, [VarMask.Length]),
        ("cond", Cond, [1, 6]),
        ("history", History, [1, History.Length]),
    ];
}

/// <summary>Turns one spirenet observation frame (the frame payload, little-endian int32 words) into the network inputs.
/// A port of encode_plan / encode_fill / frame_dir / frame_v5 / fill_coop / collate_fill of spire_native.c for a batch of
/// one, with the collate shapes of tokenize.py (token bucket, action_align, child_align).
///
/// Integer semantics of the kernel: raw slots are the value as stored into an int32 and saturated to int16 (Sat16);
/// relations, edges and cond are wrapped to int16 (Wrap16); derived arithmetic is exact in int64 (the C kernel wraps it to
/// int32 first, which Sat16 reproduces). The history input is 197 zeros (tokenizer config public_history = false, checked at
/// load) except, with mask_dominated_potion_discard, the last six slots (see <see cref="BotCycleBan"/>). Every table / column index comes from tok_params.bin, nothing about the schema is hard-coded here.</summary>
public sealed class BotTokenizer
{
    private const int HistoryWidth = 197;

    private readonly long[] _p, _prog, _progn;
    private readonly long[] _creOff, _creRows, _optOff, _optRows, _refOff, _refRows;
    private readonly long[] _buckets;
    private readonly int _actionAlign, _childAlign, _width;
    private readonly BotCycleBan? _cycleBan;   // tokenizer config mask_dominated_potion_discard; null = history all zeros

    /// <summary>Both co-op inputs (the co-op seat / vote features and the Mend target) are on in this tokenizer's params.</summary>
    public bool CoopInputsOn => _p[NP.MEND_TARGET] != 0 && _p[NP.COOP_FEATURES] != 0;

    private BotTokenizer(long[] p, long[] prog, long[] progn, long[] poly, long[] buckets, int actionAlign, int childAlign, BotCycleBan? cycleBan)
    {
        _cycleBan = cycleBan;
        _p = p; _prog = prog; _progn = progn; _buckets = buckets;
        _actionAlign = actionAlign; _childAlign = childAlign;
        _width = (int)p[NP.WIDTH];
        long nc = p[NP.N_CRE_POLY], no = p[NP.N_OPT_POLY], nr = p[NP.N_REF_POLY];
        if (poly.Length != 2 * (nc + no + nr)) throw new InvalidDataException("tok_params: poly length");
        _creOff = poly[..(int)nc]; _creRows = poly[(int)nc..(int)(2 * nc)];
        long q = 2 * nc;
        _optOff = poly[(int)q..(int)(q + no)]; _optRows = poly[(int)(q + no)..(int)(q + 2 * no)];
        q += 2 * no;
        _refOff = poly[(int)q..(int)(q + nr)]; _refRows = poly[(int)(q + nr)..(int)(q + 2 * nr)];
    }

    /// <summary>Loads tok_params.bin and the tok_params.json beside it, both checked against the character's manifest entry
    /// (size and sha256 of params | prog | progn | poly, little-endian int64), then the tokenizer config. A config with
    /// mask_dominated_potion_discard, commit_select or removal_rule needs the vocabulary (<paramref name="vocabJsonPath"/>); a removal_rule also the pinned
    /// removal-ratings.json (<paramref name="removalRatingsPath"/>, default: beside the vocabulary file).</summary>
    public static BotTokenizer Load(string paramsBinPath, BotNetManifest.CharacterEntry character, string? vocabJsonPath = null, string? removalRatingsPath = null)
    {
        BotNetManifest.RequireFile(character.TokParams, paramsBinPath);
        BotNetManifest.RequireFile(character.TokJson, Path.ChangeExtension(paramsBinPath, ".json"));
        byte[] bin = ModFiles.ReadAllBytes(paramsBinPath);
        string jsonPath = Path.ChangeExtension(paramsBinPath, ".json");
        using JsonDocument doc = JsonDocument.Parse(ModFiles.ReadAllText(jsonPath));
        JsonElement root = doc.RootElement;
        JsonElement cfg = root.GetProperty("tokenizer").GetProperty("config");
        if (cfg.GetProperty("public_history").GetBoolean())
            throw new InvalidDataException("tok_params.json: public_history is true; the history input is not zeros then");
        // the layout of the bin, from the manifest
        long[] Slice(string name)
        {
            JsonElement a = root.GetProperty("arrays").GetProperty(name);
            long off = a.GetProperty("offset_bytes").GetInt64(), len = a.GetProperty("length_bytes").GetInt64();
            if (off + len > bin.Length || len % 8 != 0) throw new InvalidDataException($"tok_params: {name} outside the file");
            var r = new long[len / 8];
            for (int i = 0; i < r.Length; i++) r[i] = BinaryPrimitives.ReadInt64LittleEndian(bin.AsSpan((int)off + 8 * i));
            return r;
        }

        long[] p = Slice("params"), prog = Slice("prog"), progn = Slice("progn"), poly = Slice("poly");
        if (p.Length != NP.END || p[NP.COUNT] != NP.END || p[NP.VERSION] != NP.NativeVersion)
            throw new InvalidDataException("tok_params: params layout is not native version 11");
        if (prog.Length != p[NP.N_ENT] * p[NP.WIDTH] || progn.Length != p[NP.N_ENT])
            throw new InvalidDataException("tok_params: prog / progn sizes");
        BotCycleBan? cycleBan = null;
        bool Flag(string name) => cfg.TryGetProperty(name, out JsonElement f) && f.GetBoolean();
        bool maskPotion = Flag("mask_dominated_potion_discard"), commit = Flag("commit_select"), removal = Flag("removal_rule"), rewardMask = Flag("mask_reward_relic_before_card");
        if (maskPotion || commit || removal || rewardMask)
        {
            if (!cfg.GetProperty("cycle_ban").GetBoolean())
                throw new InvalidDataException("tok_params.json: mask_dominated_potion_discard / commit_select / removal_rule without cycle_ban");
            if (vocabJsonPath == null)
                throw new InvalidDataException("tok_params.json: the history input needs the vocabulary (potion mask, commit_select, removal rule)");
            VocabSet v = VocabSet.FromJson(CanonicalJson.ParseFile(vocabJsonPath));
            int Id(string cat, string name) => v[cat].Index.TryGetValue(name, out int i) ? i : -1;
            BotRemovalRule? rule = null;
            if (removal)
            {
                // the rule reads the pinned removal-ratings.json (manifest shared role "removal_ratings"), not the name the config records
                string ratings = removalRatingsPath ?? SiblingOf(vocabJsonPath, BotNetManifest.Current.Shared["removal_ratings"].Name);
                BotNetManifest.Current.RequireFile("removal_ratings", ratings);
                rule = BotRemovalRule.Load(ratings, v);
            }

            RewardMaskIds? reward = null;
            if (rewardMask)
            {
                HashSet<int> Ids(string cat, params string[] names) => names.Select(nm => Id(cat, nm)).Where(i => i >= 0).ToHashSet();
                reward = new RewardMaskIds(
                    Ids("relic", "BOOK_OF_FIVE_RINGS", "LUCKY_FYSH", "MOLTEN_EGG", "TOXIC_EGG", "FROZEN_EGG", "FRESNEL_LENS"),
                    Ids("enum:RewardType", "Card", "SpecialCard"), Id("enum:RewardType", "Relic"),
                    Ids("relic", "BOWLER_HAT", "DRAGON_FRUIT"), Id("enum:RewardType", "Gold"), Id("relic", "ECTOPLASM"));
            }

            string rules = cfg.TryGetProperty("rules_mode", out JsonElement rm) ? rm.GetString() ?? "mask" : "mask";
            cycleBan = new BotCycleBan(Id("relic", "BELT_BUCKLE"), Id("relic", "DELICATE_FROND"), Id("relic", "PETRIFIED_TOAD"), Id("potion", "ENTROPIC_BREW"),
                                       maskPotion, commit, rule, rules == "free",
                                       new[] { Id("enchantment", "SHARP"), Id("enchantment", "ADROIT") }.Where(i => i >= 0), reward, Id("event", "THE_ARCHITECT"), Id("event_option_key", "THE_ARCHITECT.dialogue"));
        }

        long[] buckets = cfg.GetProperty("token_buckets").EnumerateArray().Select(e => e.GetInt64()).ToArray();
        return new BotTokenizer(p, prog, progn, poly, buckets, cfg.GetProperty("action_align").GetInt32(),
                                cfg.GetProperty("child_align").GetInt32(), cycleBan);
    }

    /// <summary>A file next to <paramref name="path"/> by string work on the last separator: Path.GetDirectoryName turns the virtual "/ModFolder/..." into "\ModFolder\..." on Windows.</summary>
    private static string SiblingOf(string path, string name)
    {
        int cut = path.LastIndexOfAny(['/', '\\']);
        return cut < 0 ? name : path[..(cut + 1)] + name;
    }

    /// <summary>cycle.py state_key: a hash of the whole tokenized sample except its history record (counts, types, raw, rel, edges, cond).</summary>
    private static string StateKey(long tok, long kid, long nv, long na, sbyte[] types, short[] raw, short[] rel, short[] edges, short[] cond)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<long> counts = [tok, kid, nv, na];
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(counts));
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(types.AsSpan()));
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(raw.AsSpan()));
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(rel.AsSpan()));
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(edges.AsSpan()));
        h.AppendData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(cond.AsSpan()));
        return Convert.ToHexString(h.GetHashAndReset());
    }

    // ------------------------------------------------------------------ int helpers (sat16 / wrap16 / clip64)

    private static short Sat16(long v)
    {
        int x = unchecked((int)(uint)(ulong)v);
        return (short)(x > 32767 ? 32767 : x < -32768 ? -32768 : x);
    }

    private static short Wrap16(long v) => unchecked((short)(ushort)(ulong)v);

    private static long Clip(long v, long lo, long hi) => v < lo ? lo : v > hi ? hi : v;

    private static long Resolve(long[] off, long[] rows, long n, long disc, long ids)
    {
        long d = Clip(disc, 0, n - 1);
        return rows[d] > 0 && ids > 0 ? off[d] + ids : 0;
    }

    private static long Ref(long[] bas, long table, long row)
    {
        long b = bas[Clip(table, 0, NP.NTables - 1)];
        return table >= 0 && b >= 0 ? b + row : -1;
    }

    private static long Align(long n, long a) => Math.Max(a, (n + a - 1) / a * a);

    // ------------------------------------------------------------------ frame directory (frame_dir)

    private void FrameDir(int[] W, long len, long[] n, long[] o)
    {
        long[] P = _p;
        const long fb = 0;
        if (len < P[NP.DIR_W0] + NP.NTables * P[NP.DIR_STRIDE]) throw new InvalidDataException("frame outside the word buffer");
        long baseNtab = NP.NTables + (P[NP.FORECAST] != 0 ? 1 : 0) + (P[NP.CALC] != 0 ? NP.NCalc : 0) + (P[NP.HIDDEN] != 0 ? 1 : 0);
        long diff = W[fb + P[NP.H_N_TABLES]] - baseNtab;
        bool hasSr = false;
        int nPv2 = 0;
        // The host always sends the PublicInputsV2 trailers when the parity / eval harness asks for them (habit_eval ORs the bit in); a model whose
        // tok_params do not consume them (Silent, Defect) never reads them there (the bot strips them), so they are skipped here too.
        bool ignoreTrailers = false;
        if (P[NP.PUBLIC_INPUTS_V2] == 0 && (diff == 6 || (diff == 7 && P[NP.STRUCTURED_OBS] != 0)))
        {
            hasSr = diff == 7;
            ignoreTrailers = true;
        }
        else if (diff == 0) { }
        else if (diff == 1 && P[NP.STRUCTURED_OBS] != 0) hasSr = true;
        else if (diff == 4 && P[NP.PUBLIC_INPUTS_V2] != 0) nPv2 = 4;
        else if (diff == 5 && P[NP.STRUCTURED_OBS] != 0 && P[NP.PUBLIC_INPUTS_V2] != 0) { hasSr = true; nPv2 = 4; }
        else if (diff == 6 && P[NP.PUBLIC_INPUTS_V2] != 0) nPv2 = 6;
        else if (diff == 7 && P[NP.STRUCTURED_OBS] != 0 && P[NP.PUBLIC_INPUTS_V2] != 0) { hasSr = true; nPv2 = 6; }
        // v2.2 frames: three Calc5 and two Calc6 trailers follow the public_inputs_v2 ones.
        else if (P[NP.CALC5] != 0 && P[NP.CALC6] != 0 && P[NP.PUBLIC_INPUTS_V2] != 0 && (diff == 11 || (diff == 12 && P[NP.STRUCTURED_OBS] != 0)))
        {
            hasSr = diff == 12;
            nPv2 = 6;
        }
        else throw new InvalidDataException($"frame has N_TABLES {W[fb + P[NP.H_N_TABLES]]} that this tokenizer does not accept");

        long dBase = fb + P[NP.DIR_W0], x0 = P[NP.DATA_W0], stride = P[NP.DIR_STRIDE];
        for (int t = 0; t < NP.NTables; t++)
        {
            long rows = W[dBase + t * stride + 1], off = W[dBase + t * stride + 3] >> 2;
            long nc = P[NP.NCOLS + t];
            if (rows < 0 || off < 0 || off + rows * nc > len) throw new InvalidDataException($"table {t} of a frame is elided or out of bounds");
            n[t] = rows;
            o[t] = fb + off;
            x0 += rows * nc;
        }

        long tf = P[NP.T_FORECAST];
        n[tf] = 0; o[tf] = fb;
        if (P[NP.FORECAST] != 0)
        {
            if (x0 + stride > len) throw new InvalidDataException("FORECAST entry beyond the frame");
            long e = fb + x0, rows = W[e + 1], off = W[e + 3] >> 2;
            if (W[e] != tf || W[e + 2] != P[NP.FC_NCOLS] || rows < 0 || off != x0 + stride || off + rows * P[NP.FC_NCOLS] > len)
                throw new InvalidDataException("FORECAST entry of a frame is malformed or out of bounds");
            n[tf] = rows; o[tf] = fb + off;
            x0 = off + rows * P[NP.FC_NCOLS];
        }

        for (int k = 0; k < NP.NCalc; k++) { long tc = P[NP.T_CALC + k]; n[tc] = 0; o[tc] = fb; }
        if (P[NP.CALC] != 0)
        {
            for (int k = 0; k < NP.NCalc; k++)
            {
                long tc = P[NP.T_CALC + k], nc = P[NP.NCOLS + tc];
                if (x0 + stride > len) throw new InvalidDataException("calc entry beyond the frame");
                long e = fb + x0, rows = W[e + 1], off = W[e + 3] >> 2;
                if (W[e] != tc || W[e + 2] != nc || rows < 0 || off != x0 + stride || off + rows * nc > len)
                    throw new InvalidDataException("calc entry of a frame is malformed or out of bounds");
                n[tc] = rows; o[tc] = fb + off;
                x0 = off + rows * nc;
            }

            if (!hasSr && nPv2 == 0 && !ignoreTrailers && P[NP.HIDDEN] == 0 && x0 != len)
                throw new InvalidDataException("calc trailer chain does not end at the frame end");
        }

        long tsr = P[NP.T_SREF];
        n[tsr] = 0; o[tsr] = fb;
        if (hasSr)
        {
            long nc = P[NP.SR_NCOLS];
            if (x0 + stride > len) throw new InvalidDataException("STRUCT_REF entry beyond the frame");
            long e = fb + x0, rows = W[e + 1], off = W[e + 3] >> 2;
            if (W[e] != P[NP.WIRE_SREF] || W[e + 2] != nc || rows < 0 || rows > P[NP.SR_MAX_ROWS] || off != x0 + stride || off + rows * nc > len)
                throw new InvalidDataException("STRUCT_REF entry of a frame is malformed or out of bounds");
            n[tsr] = rows; o[tsr] = fb + off;
            x0 = off + rows * nc;
            if (nPv2 == 0 && !ignoreTrailers && P[NP.HIDDEN] == 0 && x0 != len)
                throw new InvalidDataException("STRUCT_REF trailer chain does not end at the frame end");
        }

        for (int k = 0; k < NP.NPubV2; k++) { long tp = P[NP.T_PUB_V2 + k]; n[tp] = 0; o[tp] = fb; }
        if (nPv2 > 0)
        {
            for (int k = 0; k < nPv2; k++)
            {
                long tp = P[NP.T_PUB_V2 + k], nc = P[NP.PUB_NCOLS + k], cap = P[NP.PUB_MAX_ROWS + k];
                if (x0 + stride > len) throw new InvalidDataException("public_inputs_v2 entry beyond the frame");
                long e = fb + x0, rows = W[e + 1], off = W[e + 3] >> 2;
                if (W[e] != P[NP.WIRE_PUB_V2 + k] || W[e + 2] != nc || rows < 0 || rows > cap || off != x0 + stride || off + rows * nc > len)
                    throw new InvalidDataException("public_inputs_v2 entry of a frame is malformed or out of bounds");
                n[tp] = rows; o[tp] = fb + off;
                x0 = off + rows * nc;
            }

            if (diff >= 11)
            {
                x0 = CombatOnlyTrailers(W, x0, len, NP.T_CALC5, NP.WIRE_CALC5, NP.CALC5_NCOLS, NP.CALC5_MAX_ROWS, 3);
                x0 = CombatOnlyTrailers(W, x0, len, NP.T_CALC6, NP.WIRE_CALC6, NP.CALC6_NCOLS, NP.CALC6_MAX_ROWS, 2);
            }

            if (P[NP.HIDDEN] == 0 && x0 != len)
                throw new InvalidDataException("public_inputs_v2 trailer chain does not end at the frame end");
        }

        for (int k = 0; k < 3; k++) { long tc = P[NP.T_CALC5 + k]; n[tc] = 0; o[tc] = fb; }
        for (int k = 0; k < 2; k++) { long tc = P[NP.T_CALC6 + k]; n[tc] = 0; o[tc] = fb; }

        if (P[NP.HIDDEN] != 0)
        {
            if (x0 + stride > len) throw new InvalidDataException("HDRAW entry beyond the frame");
            long e = fb + x0, rows = W[e + 1], off = W[e + 3] >> 2;
            if (W[e] != P[NP.T_HDRAW] || W[e + 2] != P[NP.HD_NCOLS] || rows < 0 || off != x0 + stride || off + rows * P[NP.HD_NCOLS] != len)
                throw new InvalidDataException("HDRAW entry of a frame is malformed or does not end the frame");
        }
    }

    /// <summary>The Calc5 and Calc6 tables describe a fight. The bot only chooses outside fights, so each must be empty:
    /// their derived flags are not ported, and a frame that has rows is refused.</summary>
    private long CombatOnlyTrailers(int[] W, long x0, long len, int table, int wire, int ncols, int maxRows, int count)
    {
        long[] P = _p;
        long stride = P[NP.DIR_STRIDE];
        for (int k = 0; k < count; k++)
        {
            if (x0 + stride > len) throw new InvalidDataException("combat calc entry beyond the frame");
            long e = x0, rows = W[e + 1], off = W[e + 3] >> 2;
            if (W[e] != P[wire + k] || W[e + 2] != P[ncols + k] || rows != 0 || rows > P[maxRows + k] || off != x0 + stride)
                throw new InvalidDataException($"combat calc table {W[e]} has {rows} rows or a malformed entry");
            x0 = off;
        }
        return x0;
    }

    // ------------------------------------------------------------------ AHEAD slots and the DROP rule (frame_v5)

    private void FrameV5(int[] W, long[] n, long[] o, int[] ah)
    {
        long[] P = _p;
        long ta = P[NP.T_AHEAD], tn = P[NP.T_NODES], tr = P[NP.T_CALC + 2];
        long g = P[NP.GLOB_W0];
        bool inCombat = W[g + P[NP.G_IN_COMBAT]] == 1;
        n[ta] = 0; o[ta] = 0;
        if (P[NP.ROUTE_SUMMARY] != 0)
        {
            if (inCombat && n[tn] == 0)
                throw new InvalidDataException("route_summary: a frame with IN_COMBAT = 1 has no MAP_NODES rows");
            long ns = P[NP.NCOLS + ta], ncr = P[NP.NCOLS + tr], ncn = P[NP.NCOLS + tn], nr = n[tr];
            long route = o[tr], nodes = o[tn];
            if (ns > NP.NAhMax) throw new InvalidDataException("AHEAD slot count");
            for (long k = 0; k < ns; k++) ah[k] = k >= 8 && k <= 28 ? -1 : 0;
            ah[0] = (int)nr;
            for (long r = 0; r < nr; r++)
            {
                long owner = W[route + r * ncr + P[NP.CC_OWNER + 2]];
                if (owner < 0 || owner >= n[tn]) throw new InvalidDataException("ROUTE row parent outside MAP_NODES");
                long node = nodes + owner * ncn;
                long ty = W[node + P[NP.MN_PT]], fl = W[node + P[NP.MN_FLAGS]];
                for (int k = 0; k < NP.NAhTypes; k++) ah[1 + k] += ty == P[NP.PT_IDS + k] ? 1 : 0;
                ah[7] += (fl & P[NP.FL_BOSS]) != 0 ? 1 : 0;
                ah[29] += (fl & P[NP.FL_QUEST]) != 0 ? 1 : 0;
            }

            for (int j = 0; j <= NP.NAhPairs; j++)
            {
                long c = j == 0 ? P[NP.RC_TO_BOSS] : P[NP.RC_PAIRS + j - 1], mn = long.MaxValue, mx = long.MinValue;
                bool neg = false;
                for (long r = 0; r < nr; r++)
                {
                    long v = W[route + r * ncr + c];
                    if (v >= 0 && v < mn) mn = v;
                    if (v > mx) mx = v;
                    neg |= v == -1;
                }

                int minv = unchecked((int)(mn == long.MaxValue ? -1 : mn)), maxv = unchecked((int)(nr == 0 || neg ? -1 : mx));
                if (j == 0) ah[8] = minv;
                else { ah[9 + 2 * (j - 1)] = minv; ah[10 + 2 * (j - 1)] = maxv; }
            }

            n[ta] = 1;
        }

        if (P[NP.DROP] != 0 && inCombat && W[g + P[NP.G_KIND]] != P[NP.KIND_MAP])
        {
            long[] tabs = [P[NP.T_ACTIONS], P[NP.T_OPTIONS], P[NP.T_REFS]];
            long[] cols = [P[NP.A_SRC_T], P[NP.O_REF_T], P[NP.RF_ET]];
            for (int k = 0; k < 3; k++)
            {
                long nc = P[NP.NCOLS + tabs[k]];
                for (long r = 0; r < n[tabs[k]]; r++)
                    if (W[o[tabs[k]] + r * nc + cols[k]] == tn)
                        throw new InvalidDataException($"A1: frame step {W[P[NP.H_STEP]]} (IN_COMBAT = 1, KIND != MAP: map tables dropped): table {tabs[k]} row {r} refers to MAP_NODES");
            }

            n[tn] = 0;
            n[P[NP.T_EDGES]] = 0;
            n[tr] = 0;
            n[P[NP.T_PUB_V2 + 4]] = 0;
        }
    }

    // ------------------------------------------------------------------ encode one frame

    /// <summary>The 11 inputs for one OBS frame (batch of 1). Throws <see cref="InvalidDataException"/> on a malformed frame.</summary>
    public BotInputs Encode(ReadOnlySpan<byte> frame) => Encode(frame, null);

    /// <summary>
    /// With a <paramref name="cycle"/> state (one per seat of a run) the history input also carries the room-local loop bans; the state remembers this frame until
    /// <see cref="BotCycleState.Record"/>. Without one (or when the character has no history input) only the first-visit masks are stamped.
    /// </summary>
    public BotInputs Encode(ReadOnlySpan<byte> frame, BotCycleState? cycle)
    {
        if (frame.Length % 4 != 0 || frame.Length == 0) throw new InvalidDataException("frame length is not a multiple of 4");
        var W = new int[frame.Length / 4];
        for (int i = 0; i < W.Length; i++) W[i] = BinaryPrimitives.ReadInt32LittleEndian(frame[(4 * i)..]);
        long len = W.Length;

        long[] P = _p;
        var n = new long[NP.NTab];
        var o = new long[NP.NTab];
        var bas = new long[NP.NTab];
        var ah = new int[NP.NAhMax];
        FrameDir(W, len, n, o);
        FrameV5(W, n, o, ah);

        // counts (encode_plan)
        long tok = 2, kid = 0;
        for (int s = 0; s < 10; s++) tok += n[P[NP.SEG_TAB + s]];
        for (int s = 10; s < NP.NKidEnd; s++) kid += n[P[NP.SEG_TAB + s]];
        long nv = n[P[NP.T_VARS]], na = n[P[NP.T_ACTIONS]];
        long total = tok + kid + nv + na, nEdgeRows = 2 * n[P[NP.T_EDGES]];

        // encode_fill
        long width = _width;
        long gW = P[NP.GLOB_W0];
        long T_SEATS = P[NP.T_SEATS], T_CARDS = P[NP.T_CARDS], T_VARS = P[NP.T_VARS];
        long T_CRE = P[NP.T_CREATURES], T_POW = P[NP.T_POWERS], T_INT = P[NP.T_INTENTS];
        long T_RELICS = P[NP.T_RELICS], T_POTIONS = P[NP.T_POTIONS], T_NODES = P[NP.T_NODES];
        long T_EDGES = P[NP.T_EDGES], T_OPT = P[NP.T_OPTIONS], T_REFS = P[NP.T_REFS], T_ACT = P[NP.T_ACTIONS];
        long T_AHEAD = P[NP.T_AHEAD], lv = P[NP.LV];
        long ncreP = P[NP.N_CRE_POLY], noptP = P[NP.N_OPT_POLY], nrefP = P[NP.N_REF_POLY];

        for (int t = 0; t < NP.NTab; t++) bas[t] = -1;
        long s2 = 2;
        var seg0 = new long[NP.NSeg];
        for (int k = 0; k < NP.NSeg; k++)
        {
            long t = P[NP.SEG_TAB + k];
            seg0[k] = s2;
            if (k < NP.NKidEnd) bas[t] = s2;
            s2 += n[t];
        }

        long varBase = seg0[NP.NKidEnd], actBase = seg0[NP.NKidEnd + 1];
        if (s2 != total) throw new InvalidDataException("row count mismatch");

        var types = new sbyte[total];
        var raw = new short[total * width];
        var rel = new short[total * 3];
        Array.Fill(rel, (short)-1);
        var edges = new short[nEdgeRows * 3];
        var cond = new short[6];

        types[0] = (sbyte)P[NP.ENT_GLOBAL];
        types[1] = (sbyte)P[NP.ENT_DECISION];
        for (int k = 0; k < NP.NSeg; k++)
        {
            long t = P[NP.SEG_TAB + k];
            for (long r = 0; r < n[t]; r++) types[seg0[k] + r] = (sbyte)P[NP.SEG_ENT + k];
        }

        // GLOBAL / DECISION rows
        {
            long e = P[NP.ENT_GLOBAL];
            for (long j = 0; j < _progn[e]; j++) raw[j] = Sat16(W[gW + _prog[e * width + j]]);
            raw[P[NP.D_KIND_SUB]] = Sat16((long)W[gW + P[NP.G_KIND]] * 16 + Clip(W[gW + P[NP.G_SUB]], 0, 15));
        if (P[NP.CALC5] != 0)
        {
            raw[P[NP.D_ACT_DOMINION]] = Sat16(W[gW + P[NP.G_ACT_DOMINION]]);
            raw[P[NP.D_ACT_DOMINION_FLAGS]] = Sat16(W[gW + P[NP.G_ACT_DOMINION_FLAGS]]);
        }
            e = P[NP.ENT_DECISION];
            for (long j = 0; j < _progn[e]; j++) raw[width + j] = Sat16(W[gW + _prog[e * width + j]]);
            long cat = W[gW + P[NP.G_PCAT]], sid = W[gW + P[NP.G_PSID]];
            if (cat > 0 && cat < nrefP && _refRows[cat] > 0 && sid > 0) raw[width + P[NP.D_PROMPT]] = Sat16(_refOff[cat] + sid);
        }

        // slot columns of every table row
        for (int k = 0; k < NP.NSeg; k++)
        {
            long t = P[NP.SEG_TAB + k], e = P[NP.SEG_ENT + k], nc = P[NP.NCOLS + t], kk = _progn[e];
            for (long r = 0; r < n[t]; r++)
            {
                long rr = (seg0[k] + r) * width;
                for (long j = 0; j < kk; j++)
                {
                    long col = _prog[e * width + j];
                    raw[rr + j] = Sat16(t == T_AHEAD ? ah[r * nc + col] : W[o[t] + r * nc + col]);
                }
            }
        }

        long ns = n[T_SEATS], bsSeat = bas[T_SEATS], bcr = bas[T_CRE], ncre = n[T_CRE];
        long ncSeat = P[NP.NCOLS + T_SEATS], ncCre = P[NP.NCOLS + T_CRE], ncAct = P[NP.NCOLS + T_ACT];
        long oSeat = o[T_SEATS], oCre = o[T_CRE], oAct = o[T_ACT];

        // SEATS: "acts" bit, creature relation
        for (long r = 0; r < ns; r++)
        {
            long rr = (bsSeat + r) * width;
            bool hit = false;
            for (long a = 0; a < na && !hit; a++) hit = W[oAct + a * ncAct + P[NP.A_SEAT]] == r;
            raw[rr + P[NP.D_ACTS]] = (short)(hit ? 1 : 0);
            long crow = W[oSeat + r * ncSeat + P[NP.S_CROW]];
            rel[(bsSeat + r) * 3 + 1] = Wrap16(crow >= 0 ? bcr + crow : -1);
        }

        // CARDS
        {
            long nc = P[NP.NCOLS + T_CARDS], b0 = bas[T_CARDS];
            for (long r = 0; r < n[T_CARDS]; r++)
            {
                long c = o[T_CARDS] + r * nc, rr = (b0 + r) * width;
                long up = W[c + P[NP.K_UP]], zone = W[c + P[NP.K_ZONE]], aux = W[c + P[NP.K_AUX]], lr = W[c + P[NP.K_LINK]];
                raw[rr + P[NP.D_C_STATIC]] = Sat16(P[NP.ST_CARD] + (long)W[c + P[NP.K_ID]] * lv + (up < lv - 1 ? up : lv - 1));
                raw[rr + P[NP.D_C_PILE]] = Sat16(zone == P[NP.ZONE_CHOICE] ? aux : 0);
                raw[rr + P[NP.D_C_GROUP]] = Sat16(zone == P[NP.ZONE_OFFER] ? aux : -1);
                rel[(b0 + r) * 3 + 1] = Wrap16(lr >= 0 ? b0 + lr : -1);
            }
        }

        // CREATURES
        for (long r = 0; r < ncre; r++)
        {
            long c = oCre + r * ncCre, rr = (bcr + r) * width;
            long kind = W[c + P[NP.CR_KIND]], mid = W[c + P[NP.CR_MODEL]], hp = W[c + P[NP.CR_HP]], poi = W[c + P[NP.CR_POISON]];
            raw[rr + P[NP.D_CR_MODEL]] = Sat16(Resolve(_creOff, _creRows, ncreP, kind, mid));
            raw[rr + P[NP.D_CR_STATIC]] = Sat16(kind == P[NP.PLAYER] ? 0 : P[NP.ST_MONSTER] + mid);
            raw[rr + P[NP.D_CR_LETHAL]] = (short)(poi > 0 && poi >= hp && hp > 0 ? 1 : 0);
        }

        // RELICS / POTIONS / MAP_NODES
        {
            long nc = P[NP.NCOLS + T_RELICS], b0 = bas[T_RELICS];
            for (long r = 0; r < n[T_RELICS]; r++)
                raw[(b0 + r) * width + P[NP.D_RELIC]] = Sat16(P[NP.ST_RELIC] + (long)W[o[T_RELICS] + r * nc + P[NP.RL_ID]]);
            nc = P[NP.NCOLS + T_POTIONS]; b0 = bas[T_POTIONS];
            for (long r = 0; r < n[T_POTIONS]; r++)
                raw[(b0 + r) * width + P[NP.D_POTION]] = Sat16(P[NP.ST_POTION] + (long)W[o[T_POTIONS] + r * nc + P[NP.PT_ID]]);
            nc = P[NP.NCOLS + T_NODES]; b0 = bas[T_NODES];
            long cur = W[gW + P[NP.G_CUR_ROW]];
            for (long r = 0; r < n[T_NODES]; r++)
                raw[(b0 + r) * width + P[NP.D_DROW]] = Sat16((long)W[o[T_NODES] + r * nc + P[NP.MN_ROW]] - cur);
        }

        // OPTIONS
        {
            long nc = P[NP.NCOLS + T_OPT], b0 = bas[T_OPT];
            for (long r = 0; r < n[T_OPT]; r++)
            {
                long c = o[T_OPT] + r * nc;
                raw[(b0 + r) * width + P[NP.D_KEY]] = Sat16(Resolve(_optOff, _optRows, noptP, W[c + P[NP.O_KIND]], W[c + P[NP.O_KEY]]));
                rel[(b0 + r) * 3 + 1] = Wrap16(Ref(bas, W[c + P[NP.O_REF_T]], W[c + P[NP.O_REF_R]]));
            }
        }

        // POWERS
        {
            long nc = P[NP.NCOLS + T_POW], b0 = bas[T_POW];
            for (long r = 0; r < n[T_POW]; r++)
            {
                long c = o[T_POW] + r * nc, rr = (b0 + r) * width;
                long app = W[c + P[NP.P_APPLIER]];
                raw[rr + P[NP.D_PW_STATIC]] = Sat16(P[NP.ST_POWER] + (long)W[c + P[NP.P_ID]]);
                long ak = 0;
                if (app >= 0 && ncre > 0) ak = W[oCre + Clip(app, 0, ncre - 1) * ncCre + P[NP.CR_KIND]];
                raw[rr + P[NP.D_PW_AK]] = Sat16(ak);
                rel[(b0 + r) * 3] = Wrap16(bcr + W[c + P[NP.P_OWNER]]);
                rel[(b0 + r) * 3 + 1] = Wrap16(app >= 0 ? bcr + app : -1);
            }
        }

        // INTENTS
        {
            long nc = P[NP.NCOLS + T_INT], b0 = bas[T_INT];
            for (long r = 0; r < n[T_INT]; r++)
                rel[(b0 + r) * 3] = Wrap16(bcr + W[o[T_INT] + r * nc + P[NP.I_OWNER]]);
        }

        // FORECAST: kids of their creature
        {
            long tf = P[NP.T_FORECAST], nc = P[NP.NCOLS + tf], b0 = bas[tf];
            for (long r = 0; r < n[tf]; r++)
                rel[(b0 + r) * 3] = Wrap16(bcr + W[o[tf] + r * nc + P[NP.FC_OWNER]]);
        }

        // TURN / FOE / ROUTE: kids of the creature / creature / map node of their OWNER_ROW
        for (int k = 0; k < NP.NCalc; k++)
        {
            long tc = P[NP.T_CALC + k], oc = P[NP.CC_OWNER + k], ob = bas[P[NP.CC_OWNER_T + k]];
            long nc = P[NP.NCOLS + tc], b0 = bas[tc];
            for (long r = 0; r < n[tc]; r++)
                rel[(b0 + r) * 3] = Wrap16(ob + W[o[tc] + r * nc + oc]);
        }

        // AHEAD: the kid of the sample's GLOBAL token (row 0)
        if (n[T_AHEAD] != 0) rel[bas[T_AHEAD] * 3] = 0;

        // STRUCT_REF: kids of their owning entity (OPTION / POWER / RELIC)
        {
            long tsr = P[NP.T_SREF], nc = P[NP.NCOLS + tsr], b0 = bas[tsr];
            for (long r = 0; r < n[tsr]; r++)
            {
                long ot = W[o[tsr] + r * nc + P[NP.SR_OT]], orow = W[o[tsr] + r * nc + P[NP.SR_OR]];
                long dst = ot >= 0 && ot < NP.NTables && bas[ot] >= 0 && orow >= 0 && orow < n[ot] ? bas[ot] + orow : -1;
                rel[(b0 + r) * 3] = Wrap16(dst);
            }
        }

        // PUB_RUN (Table 21): kid of the sample's GLOBAL token (row 0)
        {
            long tpr = P[NP.T_PUB_V2], b0 = bas[tpr];
            for (long r = 0; r < n[tpr]; r++) rel[(b0 + r) * 3] = 0;
        }

        // PUB_CARD_META (Table 22): kids of their owning entity (RELIC token / POWER kid)
        {
            long tp = P[NP.T_PUB_V2 + 1], nc = P[NP.NCOLS + tp], b0 = bas[tp];
            for (long r = 0; r < n[tp]; r++)
            {
                long ot = W[o[tp] + r * nc + P[NP.PCM_OT]], orow = W[o[tp] + r * nc + P[NP.PCM_OR]];
                long dst = ot >= 0 && ot < NP.NTables && bas[ot] >= 0 && orow >= 0 && orow < n[ot] ? bas[ot] + orow : -1;
                rel[(b0 + r) * 3] = Wrap16(dst);
            }
        }

        // PUB_FOE_PASSIVE (Table 23): kids of their owning enemy CREATURE token
        {
            long tp = P[NP.T_PUB_V2 + 2], nc = P[NP.NCOLS + tp], b0 = bas[tp];
            for (long r = 0; r < n[tp]; r++)
            {
                long orow = W[o[tp] + r * nc + P[NP.PFOE_OR]];
                rel[(b0 + r) * 3] = Wrap16(orow >= 0 && orow < ncre ? bcr + orow : -1);
            }
        }

        // PUB_CARD_ROW_EXTRA (Table 24): kids of their owning CARD token
        {
            long tp = P[NP.T_PUB_V2 + 3], nc = P[NP.NCOLS + tp], b0 = bas[tp];
            long ncards = n[T_CARDS], bcard = bas[T_CARDS];
            for (long r = 0; r < n[tp]; r++)
            {
                long orow = W[o[tp] + r * nc + P[NP.PCREX_OR]];
                rel[(b0 + r) * 3] = Wrap16(orow >= 0 && orow < ncards ? bcard + orow : -1);
            }
        }

        if (P[NP.PUBLIC_INPUTS_V2] != 0)
        {
            // PUB_MAP_NODE_ODDS (Table 25): owner MAP_NODES row
            long tp = P[NP.T_PUB_V2 + 4], nc = P[NP.NCOLS + tp], b0 = bas[tp];
            long bn = bas[T_NODES], nn = n[T_NODES];
            for (long r = 0; r < n[tp]; r++)
            {
                long orow = W[o[tp] + r * nc + P[NP.PMNO_OR]];
                rel[(b0 + r) * 3] = Wrap16(orow >= 0 && orow < nn ? bn + orow : -1);
            }

            // PUB_PARENT_MENU (Table 26): kid of GLOBAL (row 0)
            tp = P[NP.T_PUB_V2 + 5]; b0 = bas[tp];
            for (long r = 0; r < n[tp]; r++) rel[(b0 + r) * 3] = 0;
        }

        // REFS
        {
            long nc = P[NP.NCOLS + T_REFS], b0 = bas[T_REFS];
            for (long r = 0; r < n[T_REFS]; r++)
            {
                long c = o[T_REFS] + r * nc;
                raw[(b0 + r) * width + P[NP.D_REF]] = Sat16(Resolve(_refOff, _refRows, nrefP, W[c + P[NP.RF_CAT]], W[c + P[NP.RF_VOC]]));
                rel[(b0 + r) * 3] = Wrap16(Ref(bas, W[c + P[NP.RF_OT]], W[c + P[NP.RF_OR]]));
                rel[(b0 + r) * 3 + 1] = Wrap16(Ref(bas, W[c + P[NP.RF_ET]], W[c + P[NP.RF_ER]]));
            }
        }

        // VARS: per-target rows go to the first action with the same (src_table, src_row, tgt) key
        {
            long nc = P[NP.NCOLS + T_VARS];
            for (long r = 0; r < n[T_VARS]; r++)
            {
                long c = o[T_VARS] + r * nc;
                long ot = W[c + P[NP.V_OT]], orow = W[c + P[NP.V_OR]], vt = W[c + P[NP.V_TGT]];
                long dst = Ref(bas, ot, orow);
                bool matched = false;
                if (vt >= 0)
                {
                    long vkey = (ot * 4096 + orow) * 64 + vt;
                    for (long a = 0; a < na; a++)
                    {
                        long ar = oAct + a * ncAct;
                        long st = W[ar + P[NP.A_SRC_T]], tg = W[ar + P[NP.A_TGT]];
                        long akey = st >= 0 && tg >= 0 ? (st * 4096 + W[ar + P[NP.A_SRC_R]]) * 64 + tg : -1;
                        if (akey == vkey) { dst = actBase + a; matched = true; break; }
                    }
                }

                rel[(varBase + r) * 3] = Wrap16(dst);
                if (P[NP.STRUCTURED_OBS] != 0 && !matched && ot == T_CARDS && vt >= 0 && vt < ncre)
                    rel[(varBase + r) * 3 + 1] = Wrap16(bcr + vt);
            }
        }

        // ACTIONS
        for (long a = 0; a < na; a++)
        {
            long ar = oAct + a * ncAct;
            long tg = W[ar + P[NP.A_TGT]], seat = W[ar + P[NP.A_SEAT]];
            long rl = (actBase + a) * 3;
            rel[rl] = Wrap16(Ref(bas, W[ar + P[NP.A_SRC_T]], W[ar + P[NP.A_SRC_R]]));
            rel[rl + 1] = Wrap16(tg >= 0 ? bcr + tg : -1);
            rel[rl + 2] = Wrap16(seat < ns ? bsSeat + seat : -1);
        }

        // MAP_EDGES: (from, to, 0) per edge, then (to, from, 1)
        {
            long nc = P[NP.NCOLS + T_EDGES], ne = n[T_EDGES], bn = bas[T_NODES];
            for (long r = 0; r < ne; r++)
            {
                long c = o[T_EDGES] + r * nc;
                long a = (long)W[c + P[NP.E_FROM]] + bn, b = (long)W[c + P[NP.E_TO]] + bn;
                long eo = r * 3, ei = (ne + r) * 3;
                edges[eo] = Wrap16(a); edges[eo + 1] = Wrap16(b); edges[eo + 2] = 0;
                edges[ei] = Wrap16(b); edges[ei + 1] = Wrap16(a); edges[ei + 2] = 1;
            }
        }

        // cond: ascension, n_seats, character of seats 0..3
        cond[0] = Wrap16(W[gW + P[NP.G_ASC]]);
        cond[1] = Wrap16(W[gW + P[NP.G_NSEATS]]);
        for (long r = 0; r < ns && r < 4; r++) cond[2 + r] = Wrap16(W[oSeat + r * ncSeat + P[NP.S_CHAR]]);

        if (P[NP.COOP_FEATURES] != 0 || P[NP.MEND_TARGET] != 0)
            FillCoop(W, gW, n, o, bas, actBase, raw, rel);

        BotInputs res = Collate(types, raw, rel, edges, cond, tok, kid, nv, na, total);
        _cycleBan?.Stamp(res.History, W, P, n, o, cycle, cycle == null ? null : StateKey(tok, kid, nv, na, types, raw, rel, edges, cond));
        return res;
    }

    /// <summary>fill_coop: the co-op seat / vote features and the Mend target relation.</summary>
    private void FillCoop(int[] W, long g, long[] n, long[] o, long[] bas, long actBase, short[] raw, short[] rel)
    {
        long[] P = _p;
        long width = _width, ts = P[NP.T_SEATS], to = P[NP.T_OPTIONS], ta = P[NP.T_ACTIONS];
        long ns = n[ts], no = n[to], na = n[ta], bs = bas[ts], bo = bas[to];
        long ncs = P[NP.NCOLS + ts], nco = P[NP.NCOLS + to], nca = P[NP.NCOLS + ta];
        if (P[NP.COOP_FEATURES] != 0)
        {
            for (long r = 0; r < ns; r++)
            {
                long seat = W[o[ts] + r * ncs + P[NP.S_SEAT]];
                long extra = ((long)W[g + P[NP.G_SEAT_SCREEN] + seat] << 1) | ((long)W[g + P[NP.G_SEAT_STATUS] + seat] << 5);
                if (extra != 0)
                {
                    long i = (bs + r) * width + P[NP.D_ACTS];
                    raw[i] = Sat16(raw[i] | extra);
                }
            }

            for (long r = 0; r < no; r++)
            {
                uint votes = ((uint)W[o[to] + r * nco + P[NP.O_FLAGS]] >> 7) & 15;
                if (votes != 0)
                    raw[(bo + r) * width + P[NP.D_VOTE_COUNT]] =
                        (short)((votes & 1) + ((votes >> 1) & 1) + ((votes >> 2) & 1) + ((votes >> 3) & 1));
            }
        }

        if (P[NP.MEND_TARGET] != 0)
        {
            bool hasMend = false;
            for (long r = 0; r < no; r++)
            {
                long op = o[to] + r * nco;
                hasMend |= W[op + P[NP.O_KIND]] == P[NP.REST_OPTION] && W[op + P[NP.O_KEY]] == P[NP.MEND_KEY];
            }

            for (long a = 0; a < na; a++)
            {
                long ac = o[ta] + a * nca;
                if (W[ac + P[NP.A_SRC_T]] != to) continue;
                long source = W[ac + P[NP.A_SRC_R]];
                if (source < 0 || source >= no) throw new InvalidDataException("MEND source outside OPTIONS");
                if (hasMend)
                {
                    long op = o[to] + source * nco;
                    if (W[op + P[NP.O_KIND]] == P[NP.REST_OPTION] && W[op + P[NP.O_KEY]] == P[NP.MEND_KEY])
                    {
                        long target = W[ac + P[NP.A_AUX]];
                        if (target < 0 || target >= ns || target == W[ac + P[NP.A_SEAT]])
                            throw new InvalidDataException("MEND target must be another seat");
                        rel[(actBase + a) * 3 + 1] = Wrap16(bs + target);
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ collate (collate_fill, batch of 1)

    private BotInputs Collate(sbyte[] types, short[] raw, short[] rel, short[] edges, short[] cond,
                              long nt, long nk, long nv, long na, long total)
    {
        long T = -(-nt / 64) * 64;
        foreach (long e in _buckets) if (nt <= e) { T = e; break; }
        long A = Align(na, _actionAlign), Nk = Align(nk, _childAlign), Nv = Align(nv, _childAlign);
        long Ne = Align(edges.Length / 3, _childAlign);
        long BT = T, N = BT + Nk + Nv + A;
        long M = total;

        var dest = new long[M];
        long p = 0;
        for (long x = 0; x < nt; x++) dest[p++] = x;
        for (long x = 0; x < nk; x++) dest[p++] = BT + x;
        for (long x = 0; x < nv; x++) dest[p++] = BT + Nk + x;
        for (long x = 0; x < na; x++) dest[p++] = BT + Nk + Nv + x;
        if (p != total) throw new InvalidDataException("collate: counts do not match the row count");

        var oTypes = new long[M];
        for (long i = 0; i < M; i++) oTypes[i] = types[i];
        var oRel = new long[M * 3];
        for (long i = 0; i < M; i++)
            for (int c = 0; c < 3; c++)
            {
                long r = rel[i * 3 + c], v;
                if (r < 0) v = N;
                else
                {
                    if (r > total) throw new InvalidDataException("collate: relation outside the batch rows");
                    v = r == total ? N : dest[r];
                }

                oRel[i * 3 + c] = v;
            }

        var oEdges = new long[Ne * 3];
        for (long k = 0; k < Ne; k++) { oEdges[3 * k] = N; oEdges[3 * k + 1] = N; }
        for (long k = 0; k < edges.Length / 3; k++)
        {
            long x0 = edges[3 * k], x1 = edges[3 * k + 1];
            if (x0 < -M || x0 >= M || x1 < -M || x1 >= M) throw new InvalidDataException("collate: edge outside the batch rows");
            if (x0 < 0) x0 += M;
            if (x1 < 0) x1 += M;
            oEdges[3 * k] = dest[x0];
            oEdges[3 * k + 1] = dest[x1];
            oEdges[3 * k + 2] = edges[3 * k + 2];
        }

        var tokMask = new bool[T];
        for (long t = 0; t < T; t++) tokMask[t] = t < nt;
        var actMask = new bool[A];
        for (long t = 0; t < A; t++) actMask[t] = t < na;
        var kidMask = new bool[Nk];
        for (long x = 0; x < Nk; x++) kidMask[x] = x < nk;
        var varMask = new bool[Nv];
        for (long x = 0; x < Nv; x++) varMask[x] = x < nv;
        var oCond = new long[6];
        for (int k = 0; k < 6; k++) oCond[k] = cond[k];

        return new BotInputs
        {
            Types = oTypes, Raw = raw, Rel = oRel, Dest = dest, Edges = oEdges, TokMask = tokMask, ActMask = actMask,
            KidMask = kidMask, VarMask = varMask, Cond = oCond, History = new short[HistoryWidth], Width = _width,
        };
    }
}
