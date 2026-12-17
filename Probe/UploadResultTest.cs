using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// Two self-tests on what the mod sends to the site and what it says back. Neither needs the game, Steam or the
/// network.
///   "uploadresult": the line the mod logs for the site's result file (<see cref="UploadResult"/>).
///   "sitesafe": every string the mod sends in a run's help log passes the site's own check.
/// </summary>
public static class UploadResultTest
{
    public static int Result()
    {
        bool ok = true;
        void Check(string what, string got, string want)
        {
            bool pass = got == want;
            Console.WriteLine(pass ? $"ok   {what}" : $"FAIL {what}\n       got:  {got}\n       want: {want}");
            ok &= pass;
        }

        const string id = "abc123";
        Check("fine: added only", UploadResult.Describe("""{"status":"done","added":3,"duplicates":0,"rejected":0,"total":900}""", id),
            "Site added 3 run(s).");
        Check("fine: with duplicates", UploadResult.Describe("""{"status":"done","added":1,"duplicates":2,"rejected":0}""", id),
            "Site added 1 run(s). 2 already there.");
        Check("rejected: with why (the one the site sent for a colon)",
            UploadResult.Describe("""{"status":"done","added":0,"duplicates":0,"rejected":1,"total":906,"rejectedWhy":["help[].rules"],"held":0}""", id),
            "Site added 0 run(s). Site rejected 1 run(s) because of: help[].rules.");
        Check("rejected: several reasons, some added",
            UploadResult.Describe("""{"status":"done","added":2,"duplicates":1,"rejected":2,"rejectedWhy":["a","b[].c"]}""", id),
            "Site added 2 run(s). 1 already there. Site rejected 2 run(s) because of: a, b[].c.");
        Check("rejected: no why given", UploadResult.Describe("""{"status":"done","added":0,"rejected":1}""", id),
            "Site added 0 run(s). Site rejected 1 run(s).");
        Check("held", UploadResult.Describe("""{"status":"done","added":1,"held":4}""", id),
            "Site added 1 run(s). 4 held.");
        Check("error state with a code", UploadResult.Describe("""{"status":"error","code":"too_big"}""", id),
            $"Site couldn't process upload {id}: too_big.");
        Check("unreadable: not JSON", UploadResult.Describe("<html>nope</html>", id), $"No result from the site for upload {id}.");
        Check("unreadable: nothing", UploadResult.Describe(null, id), $"No result from the site for upload {id}.");
        Check("unreadable: JSON of the wrong shape", UploadResult.Describe("[1,2]", id), $"No result from the site for upload {id}.");
        Check("unreadable: wrong types", UploadResult.Describe("""{"status":5,"added":"x"}""", id), $"No result from the site for upload {id}.");

        Console.WriteLine(ok ? "Upload result self-test passed." : "Upload result self-test FAILED.");
        return ok ? 0 : 1;
    }

    // The site's ingest rule: SAFE_STRING_RE in the site repo's infra/lambda/ingest/handler.py. Every string in an
    // uploaded run, and every key, must match it, and one that doesn't makes the site reject the whole run (a
    // "built-in:3" label did, three times, with only "Uploaded" in the log). If a help-log field ever has to be free
    // text, the site must handle it separately; do not loosen this pattern to make the test pass.
    private static readonly Regex SiteSafe = new(@"^[A-Za-z0-9_.\-]{0,80}$", RegexOptions.CultureInvariant);

    public static int SiteSafe_()
    {
        bool ok = true;
        List<string> bad = [];

        void Walk(JsonNode? node, string path)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach ((string key, JsonNode? value) in obj)
                    {
                        if (!SiteSafe.IsMatch(key)) bad.Add($"key {path}.{key}");
                        Walk(value, $"{path}.{key}");
                    }
                    break;
                case JsonArray list:
                    for (int i = 0; i < list.Count; i++) Walk(list[i], $"{path}[{i}]");
                    break;
                case JsonValue value when value.TryGetValue(out string? text):
                    if (!SiteSafe.IsMatch(text)) bad.Add($"{path} = \"{text}\"");
                    break;
            }
        }

        static HelpOption O(string id, int up = 0, string? mark = null) => new(id, up, mark);
        Func<string, int> deck = _ => 1;

        // Both kinds of label, through the real path: HelpLog's entries, then Uploader.Enqueue's note on the run.
        foreach ((string kind, AdviceFile? file) in new (string, AdviceFile?)[]
                 {
                     ("downloaded", AdviceFile.Parse("""{"v":1,"rev":9}"""u8.ToArray(), "advice.0123abcdef.json")),
                     ("bundled", null),
                 })
        {
            Rules.Use(file);
            HelpLog.Reset();
            Suggestion call = new(-1, 2, 0.51234, [0.1, 0.20055], 0.51234, 1700000000, 0.15);
            HelpLog.Card("card", 12, [O("CARD.A"), O("CARD.B", 1, "green"), O("CARD.C", 0, "yellow")], true, deck, asked: true, call: call);
            HelpLog.Card("card", 15, [O("CARD.A"), O("CARD.B")], false, deck, asked: true, call: call with
            {
                Card = 1, Bars = 2, RulesLed = true, Rule = PickMarks.OwnerRule, Path = PickMarks.PathOwnerRule, ModelCard = -1, ModelBars = 2,
                Trigger = "relic-pair.RELIC.ICE_CREAM", BarredWhy = [(0, "copies")],
            });
            HelpLog.Card("shop", 12, [O("CARD.A"), O("CARD.D")], false, deck, asked: true);
            HelpLog.Card("grid", 13, [O("CARD.E")], false, deck, asked: true);
            HelpLog.Card("shop", 16, [O("CARD.F")], false, deck, asked: false, call: null, party: 1, error: "NullReferenceException");
            HelpLog.Card("card", 17, [O("CARD.A", 0, "green"), O("CARD.B")], false, deck, asked: false, call: call with { Card = 0, Bars = 3 }, party: 1);
            HelpLog.Card("card", 17, [O("CARD.A", 0, "green"), O("CARD.B")], false, deck, asked: true, call: call with { Card = 1, Bars = 1 });
            HelpLog.Map(14, 1, [(5, 2), (5, 4)], (5, 4), (5, 2), [(7, 3, "red"), (8, 3, "yellow")], shop: (5, 2));
            HelpLog.Moved(1, 5, 2);
            HelpLog.Resolve(deck, moved: true);
            JsonArray? help = HelpLog.Take();
            Rules.Use(null);

            string queue = Directory.CreateTempSubdirectory("smst-sitesafe").FullName;
            try
            {
                Uploader uploader = new(new Uri("https://example.invalid/mod"), queue,
                    () => throw new InvalidOperationException("no network"), _ => { }, "0.0.9");
                uploader.Enqueue("""{"start_time":1700000000,"win":true}""", mods: [], help: help);
                JsonObject sent = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(queue, "*.json").Single()))!.AsObject();
                JsonNode? note = sent["slay_my_stats_mod"];
                bool hasHelp = note?["help"] is JsonArray { Count: > 0 };
                string label = note?["help"]?[0]?["rules"]?.ToString() ?? "(none)";

                bad.Clear();
                Walk(note, "slay_my_stats_mod");
                string sentHelp = note?["help"]?.ToJsonString() ?? "";
                bool pass = hasHelp && bad.Count == 0 && !sentHelp.Contains("_had") && sentHelp.Contains("\"asked\":false") &&
                    sentHelp.Contains("\"askedDiffers\"") && sentHelp.Contains("\"error\":\"NullReferenceException\"");
                Console.WriteLine(pass
                    ? $"ok   {kind} advice (rules \"{label}\"): every string and key in the help log matches the site's rule"
                    : $"FAIL {kind} advice (rules \"{label}\"): help log written: {hasHelp}; not accepted by the site: {string.Join("; ", bad.Distinct())}");
                ok &= pass;
            }
            finally
            {
                Directory.Delete(queue, recursive: true);
            }
        }

        // The check itself must be able to fail: the old label is caught.
        Check_(SiteSafe.IsMatch("built-in:3") == false && SiteSafe.IsMatch("built-in.3") && SiteSafe.IsMatch("advice.0123abcdef.json"),
            "the pattern rejects built-in:3 and takes built-in.3 and advice.0123abcdef.json");
        void Check_(bool pass, string what)
        {
            Console.WriteLine($"{(pass ? "ok  " : "FAIL")} {what}");
            ok &= pass;
        }

        Console.WriteLine(ok ? "Site-safe help log self-test passed." : "Site-safe help log self-test FAILED.");
        return ok ? 0 : 1;
    }
}
