using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the advice file (<see cref="AdviceFile"/>, <see cref="Rules"/>) and of how the pack store
/// picks one from its cache folder. The download path is in the stats self-test.</summary>
public static class AdviceFileTest
{
    /// <summary>The name a file's bytes give it: advice.&lt;first 10 hex of the SHA-256&gt;.json.</summary>
    public static string NameOf(byte[] json) =>
        $"advice.{Convert.ToHexString(SHA256.HashData(json))[..10].ToLowerInvariant()}.json";

    private static byte[] Zip(byte[] bytes)
    {
        MemoryStream into = new();
        using (GZipStream zip = new(into, CompressionLevel.Optimal, leaveOpen: true)) zip.Write(bytes);
        return into.ToArray();
    }

    public static bool Run(Action<string, bool> check)
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            check(what, passed);
            ok &= passed;
        }
        byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);
        AdviceFile File1(int rev, string body = "") =>
            AdviceFile.Parse(Bytes("{\"v\":1,\"rev\":" + rev + body + "}"), $"advice.{rev:D10}.json")!;
        Rules.Use(null);

        // The file built into the mod is the only default.
        Check("built-in: usable, with a revision", Rules.Builtin.Rev >= 1 && Rules.Builtin.Label == $"built-in.{Rules.Builtin.Rev}");
        Check("built-in: The Gambit and Panic Button are never suggested",
            PickReasons.NeverSuggested.SetEquals(["CARD.THE_GAMBIT", "CARD.PANIC_BUTTON", "CARD.GRAND_FINALE"]));
        Check("built-in: carries the solves lists", Rules.Solves is { } s && s.Count("damage") > 0 && s.StrongCount > 0);
        // Every name the rule code reads is in the built-in file: touch every list, line and number the code exposes.
        int touched = 0;
        foreach (Type type in new[] { typeof(SolveLists), typeof(PickReasons), typeof(PathHints), typeof(ShopRules), typeof(Synergy) })
            foreach (PropertyInfo p in type.GetProperties(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                         .Where(p => p.GetMethod != null && p.GetIndexParameters().Length == 0))
            {
                p.GetValue(null);
                touched++;
            }
        Check($"built-in: has every name the code reads ({touched} properties read)", touched > 100 && Rules.Missing.Count == 0);
        if (Rules.Missing.Count > 0) Console.WriteLine("  missing: " + string.Join(", ", Rules.Missing));

        // Reading a file.
        Check("parse: a v 1 file with a revision is usable", AdviceFile.Parse(Bytes("""{"v":1,"rev":3}""")) is { Rev: 3 });
        Check("parse: a downloaded file is labelled with its name",
            AdviceFile.Parse(Bytes("""{"v":1,"rev":3}"""), "advice.0123456789.json")?.Label == "advice.0123456789.json");
        Check("parse: wrong v, no rev, not JSON or null are unusable",
            AdviceFile.Parse(Bytes("""{"v":2,"rev":3}""")) == null && AdviceFile.Parse(Bytes("""{"v":1}""")) == null &&
            AdviceFile.Parse(Bytes("""{"v":1,"rev":"x"}""")) == null && AdviceFile.Parse(Bytes("nope")) == null &&
            AdviceFile.Parse(Bytes("[]")) == null && AdviceFile.Parse(null) == null);

        // Per-name fallback to the built-in file; the file in use wins where it has the name.
        Rules.Use(File1(7, """
            ,"sets":{"NeverSuggested":["CARD.X"],"Gambles":"not a list","Unknown":["CARD.Y"]},
            "lines":{"TooLateLine":"later than late"},"numbers":{"BlockCardsTarget":7},
            "cardLines":{"AlwaysGood":{"CARD.X":"line x"}},"hungry":{"CARD.X":{"key":"k","enough":2,"one":"TooLateLine","many":"NoSuchLine"}}
            """));
        Check("file in use: its list replaces the built-in one", PickReasons.NeverSuggested.SetEquals(["CARD.X"]));
        Check("file in use: its line, number and card lines replace the built-in ones",
            PickReasons.TooLateLine == "later than late" && SolveLists.BlockCardsTarget == 7 &&
            PickReasons.AlwaysGood.Count == 1 && PickReasons.AlwaysGood["CARD.X"] == "line x");
        Check("file in use: a name it lacks is read from the built-in file",
            PickReasons.Thinners.Contains("CARD.BEGONE") && PickReasons.BarelyFedLine == "only 1 card in your deck feeds it" &&
            SolveLists.EarlyAttackTarget == 3 && Rules.Solves is { } fromBuiltin && fromBuiltin.Count("damage") > 0);
        Check("file in use: a name of the wrong shape is read from the built-in file",
            PickReasons.Gambles.SetEquals(["CARD.HIDDEN_GEM"]));
        Check("file in use: an unknown name is ignored and the rest still works",
            PickReasons.SituationalLines.ContainsKey("CARD.NOT_YET"));
        Check("file in use: its own shapes, lines by name",
            PickReasons.Hungry.Count == 1 && PickReasons.Hungry["CARD.X"] is { Key: "k", Enough: 2 } h && h.One == "later than late" &&
            h.Many == "");
        Check("file in use: its rev is what the help log says", Rules.Rules == "advice.0000000007.json");
        Rules.Use(File1(8, ",\"solves\":{\"v\":2,\"damage\":[\"ONLY\"],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[]," +
            "\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"));
        Check("file in use: its own solves lists are used", Rules.Solves is { } own && own.OnList("damage", "ONLY"));
        Rules.Use(File1(9, ",\"solves\":{\"v\":3}"));
        Check("file in use: solves that do not parse fall back to the built-in lists",
            Rules.Solves is { } fallback && fallback.Count("damage") > 1);
        Rules.Use(null);
        Check("no file: the built-in one is in use", Rules.Rules == Rules.Builtin.Label && PickReasons.NeverSuggested.Count == 3);

        // Which file is used.
        AdviceFile built = File1(5);
        AdviceFile Rev(int rev) => File1(rev);
        Check("choose: a higher built-in revision wins", Rules.Choose(built, [Rev(4), Rev(3)]) == built);
        AdviceFile tie = Rev(5);
        Check("choose: on a tie the downloaded file is preferred", Rules.Choose(built, [tie]) == tie);
        AdviceFile above = Rev(6), alsoAbove = Rev(6);
        Check("choose: a higher downloaded revision wins, the first of equals", Rules.Choose(built, [Rev(2), above, alsoAbove]) == above);
        Check("choose: nothing downloaded leaves the built-in file", Rules.Choose(built, []) == built);

        // The cache folder: what the pack names, older files, hash and gzip.
        string folder = Directory.CreateTempSubdirectory("smst-advice").FullName;
        List<string> log = [];
        PackStore Store() => new(folder, _ => null, log.Add);
        byte[] Json(int rev, string? v = null) =>
            Bytes("{\"v\":" + (v ?? "1") + ",\"rev\":" + rev + ",\"sets\":{\"NeverSuggested\":[\"CARD.R" + rev + "\"]}}");
        string Put(byte[] json, bool zipped = false, string? named = null)
        {
            string name = named ?? NameOf(json);
            File.WriteAllBytes(Path.Combine(folder, name), zipped ? Zip(json) : json);
            return name;
        }
        int builtinRev = Rules.Builtin.Rev;
        Check("cache: nothing cached gives the built-in file", Store().ChooseAdvice(null).Label == Rules.Builtin.Label);
        string good = Put(Json(builtinRev + 2));
        Check("cache: the file the pack names is used", Store().ChooseAdvice(good).Label == good);
        Check("cache: so is an older one when the pack names none", Store().ChooseAdvice(null).Label == good);
        Check("cache: a name of the wrong shape is no name", Store().ChooseAdvice("advice.zz.json").Label == good);
        // The name comes from the bytes served after gunzip, not from the gzip file.
        string zippedName = Put(Json(builtinRev + 3), zipped: true);
        Check("cache: a gzip file is named by its content once unzipped", Store().ChooseAdvice(zippedName).Label == zippedName);
        Check("cache: the highest revision among the older files wins", Store().ChooseAdvice(null).Label == zippedName);
        Check("cache: the highest revision wins whether or not the pack names it",
            Store().ChooseAdvice(good).Label == zippedName);
        File.Delete(Path.Combine(folder, zippedName));
        string wrongHash = Put(Json(builtinRev + 50), named: "advice.0123456789.json");
        Check("cache: a file whose content is not what its name says is refused",
            Store().ChooseAdvice(wrongHash).Label == good && Store().ChooseAdvice(null).Label == good);
        string wrongV = Put(Json(builtinRev + 60, "2"));
        Check("cache: a file with v other than 1 is refused", Store().ChooseAdvice(wrongV).Label == good);
        File.Delete(Path.Combine(folder, good));
        File.Delete(Path.Combine(folder, wrongHash));
        File.Delete(Path.Combine(folder, wrongV));
        string tied = Put(Json(builtinRev));
        Check("cache: a tie with the built-in file prefers the downloaded one", Store().ChooseAdvice(tied).Label == tied);
        File.Delete(Path.Combine(folder, tied));
        string lower = Put(Json(builtinRev - 1));
        Check("cache: a lower revision than the built-in file loses to it", Store().ChooseAdvice(lower).Label == Rules.Builtin.Label);
        File.Delete(Path.Combine(folder, lower));
        string junk = Put(Bytes("not json"), named: "advice.0123456789.json");
        Check("cache: a damaged file is skipped", Store().ChooseAdvice(junk).Label == Rules.Builtin.Label);
        Directory.Delete(folder, true);
        Rules.Use(null);
        return ok;
    }
}
