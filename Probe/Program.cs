using SlayMyStats.SlayMyStatsCode;
using Steamworks;

namespace SlayMyStats.Probe;

/// <summary>
/// Tries the mod's upload path without the game: the same Uploader and SteamTicket code, run from a console.
///
///   SlayMyStatsProbe config <folder>
///       Read the upload settings (config.json) in the folder as the mod does, creating it if missing.
///
///   SlayMyStatsProbe storage
///       Self-test of where the mod keeps its files (ModFiles), against an in-memory stand-in for the game's ModStorage.
///       Needs no game or Steam.
///
///   SlayMyStatsProbe settings-cache
///       Self-test of the held display settings (SettingsCache) and of what one DisplaySettings.Read costs the mod's
///       storage. Needs no game or Steam.
///
///   SlayMyStatsProbe runlink
///       Self-test of the run-end screen's button for the player's run page (RunLink, RunLinkState): address, and its states on made-up uploader notes.
///       Needs no game, Steam or network.
///
///   SlayMyStatsProbe botgrid
///       The "add cards" grid (Brain Leech: choose 1 of 5 generated cards) asks the bot and shows its pick bound to its prompt; every suggestion screen
///       is counted in bot_health, "never asked" apart from "asked, no usable pick". No game; reads the mod's source for the screen kinds.
///   SlayMyStatsProbe chests [<out.jsonl>]
///       Self-test of the multiplayer chest log (ChestLog, ChestEntry) with the game's own relic picking code. Needs no game or Steam.
///       With a file, also writes every entry made from the game's awards to it, one {"seats":n,"chest":{...}} per line.
///
///   SlayMyStatsProbe shops
///       Self-test of the shop log (ShopLog, ShopShelf) on the game's shop objects: how often a shelf is read, what a reader
///       rebuilds, the checkpoint and the upload. The Harmony hooks are only checked against the game's method names. Needs no
///       game or Steam.
///
///   SlayMyStatsProbe health
///       Self-test of the debug health checks (RunHealth) on made-up event logs. Needs no game or Steam.
///
///   SlayMyStatsProbe ruler <fixture.json>
///       Check the mod's ruler against the site's: the fixture comes from the site repo's
///       tools/power_curve/ruler_fixture.py (Probe/ruler_fixture.json is the committed one).
///
///   SlayMyStatsProbe stats [<folder> <pack address>]
///       Self-test of the stats snapshot cache and display settings against a server on this computer. With a
///       folder and address, loads and downloads there as the mod does at launch.
///
///   SlayMyStatsProbe snapshot
///       Self-test of the snapshot health record, the fallback list, the retry schedule and the run health keys. Needs no network.
///
///   SlayMyStatsProbe help
///       Self-test of the help log (HelpLog), what the question mark asks are recorded as. Needs no game or Steam.
///
///   SlayMyStatsProbe unwind
///       Self-test of the replay's deck rebuild (DeckUnwind): gain and upgrade undo at exact levels, same-floor order, inexact and dropped runs.
///
///   SlayMyStatsProbe replaycover
///       Self-test that the replay judges an event card reward, a card grid and a shop as well as fight rewards, each with its screen kind and fight inputs.
///
///   SlayMyStatsProbe carry
///       Self-test of the carry-over's merge of the standard profile's progress into the modded one (CarryMerge, CarryFields), on the game's save
///       objects. Needs no game running or Steam. Fails when the game's save has a field the carry-over rulebook doesn't list.
///   SlayMyStatsProbe carry replay &lt;standard progress.save&gt; &lt;modded progress.save | -&gt;
///       What the carry-over would add from a real standard file into a real modded file (or an empty one), without writing either.
///
///   SlayMyStatsProbe hover-cache
///       Self-test of the hover tip's gated table cache (GateCache) against JobGate.Effective. Needs no game or Steam.
///
///   SlayMyStatsProbe adviceid
///       Guard: fails when advice code or rules changed without a new advice rev and fingerprint (AdviceIdentity).
///
///   SlayMyStatsProbe uploadresult
///       Self-test of the log line made from the site's result file for an upload (UploadResult). Needs no network.
///
///   SlayMyStatsProbe sitesafe
///       Self-test that every string and key the mod sends in a run's help log matches the site's ingest rule
///       (SAFE_STRING_RE), for a downloaded advice file name and the built-in one. Needs no game or Steam.
///
///   SlayMyStatsProbe warmup-race [loops] [processes] [picks.json.gz]
///       Stress of the warm-up thread beside a screen on two CPUs, with planted shared writes it must see.
///
///   SlayMyStatsProbe pagerate <site folder> <fight_demand.json> [saves folder] [run name ...]
///       Rates every local run file with the mod's code and with the site's run page code, and fails on a mismatch
///       no known difference explains. Needs the site repo, python and node.
///
///   SlayMyStatsProbe shop
///       Self-test of the shop's card removal advice (ShopRules) and of whole shop screens replayed with prices, sale flags
///       and gold (ShopBudget, the energy rule, the damage-cutting job). Needs no game or Steam.
///
///   SlayMyStatsProbe pathhints
///   SlayMyStatsProbe advice [<advice.json or solves.json>]
///       Self-test of the card suggestions words (PickReasons); with a file, checks it loads and counts its lists.
///
///   SlayMyStatsProbe advice <advice.json or solves.json> <synergy.json> <CHARACTER> <deck and relic ids> <offered ids> [act] [ascension] [card_data.json]
///       The tip's words for that deck and offer. Ids are comma separated; the synergy file is the site's, unzipped.
///
///   SlayMyStatsProbe replay <advice.json or solves.json> <synergy.json> <card_data.json> <pack.json.gz> <out.tsv> <history folder>... [--any] [--picks <picks.json or .gz>]
///       Replays the card suggestions over every combat reward of the won solo runs rated OP in the history folders
///       and counts where they disagree with the card taken. Every screen goes to the out file. It runs the same
///       rule code as the game (CardJudge); card targets and GainsBlock come from the decompiled card classes
///       (folder in the SMST_CARD_SOURCE environment variable, else the sibling dashboard repo's pck_recover_full).
///       --any replays every solo standard run, won or lost, whatever the ruler rates it.
///       --picks composes the marks with the pick model (PickMarks, as the game does) and adds columns to the out
///       file: composed offer, composed green, composed skip, overridden (a data green over a yellow or red mark).
///
///   SlayMyStatsProbe serve <advice.json> <synergy.json> <card_data.json> <pack.json.gz> <picks.json or .gz>
///       Long-running: what the mod would SHOW on a card reward screen, asked screen by screen. Reads one JSON object per line on
///       stdin, writes one JSON line per request on stdout (flushed), exits at end of input; logs go to stderr. Judging is the replay's
///       (the same fight inputs, CardJudge and PickMarks.Compose as the game); nothing is kept between requests.
///       Request: {"id":any, "character":"IRONCLAD", "ascension":10, "act":1, "floor":4, "screen":"fight_reward" (or "event_reward"),
///         "deck":[["CARD.BASH",1],...], "relics":["RELIC.X" or ["RELIC.X", floor added],...], "offered":[["CARD.TAUNT",0],...],
///         "fights":[{"encounter":"ENCOUNTER.X","act":1,"turns":3,"damageTaken":7,"floor":3 (optional),"kind":"elite" (optional),
///         "won":true (ignored)},...] (the fights so far this run, in order, this screen's own fight included; may be empty or left out),
///         "actStartFloor":N and "actLength":N (optional, both: floors before this act and its map rows, which the Act 2 late-bar stage reads)}.
///       Fight fields the rules read: encounter (the model id), act (1 to 3), turns (a fight with 0 turns is not read), damageTaken
///       (net of healing at that fight). A relic's floor only matters for Fur Coat (1-turn fights after it are left out); a bare id counts
///       as held from the start.
///       Answer: {"id", "ok":true, "show":"card"|"skip"|"rules"|"none", "cards":[offered indexes], "sure":[per card], "bars":[per card],
///         "skip":{bars,sure,glows}|null, "glows":[per offered: draws green], "outlines":[per offered: green|red|yellow|null],
///         "states":[per offered, composed], "rulesStates", "barred", "suggestion":{card,bars,confidence,rule,path}|null,
///         "inputs":{as the replay's state file, with present/absent and why, plus stage}}, or {"id","ok":false,"error"}.
///       show "card": the suggested card (cards[0]; sure true at 3 bars, which is the only one that glows); "skip": Skip is the suggestion;
///       "rules": no suggestion but the rules favour the cards listed (the tip says so, nothing glows on a pick-one screen); "none".
///
///   SlayMyStatsProbe strength <pack.json.gz> <file.run>
///       The stats tip's fight rows for that run's last act, solo: counted fights, then the fight it was lost in.
///
///   SlayMyStatsProbe ticket
///       Ask Steam for a ticket and say whether one came back. Sends nothing anywhere.
///
///   SlayMyStatsProbe upload &lt;endpoint&gt; &lt;file.run&gt;... [--as &lt;steamid&gt;]
///       Queue the given runs and upload them, exactly as the mod would at the end of a run.
///       --as skips Steam and claims that id with a made-up ticket, which only a local dev server accepts.
///
///   SlayMyStatsProbe backfill &lt;endpoint&gt; &lt;steam folder&gt;
///       Ask the site which runs it has, queue the rest from the history under the steam folder (the game's
///       %APPDATA%\SlayTheSpire2\steam), and upload them, as the mod does at launch. The queue and its record of
///       what was sent stay in %TEMP%\SlayMyStatsProbe\backfill-&lt;host&gt; between tries.
///
/// Anything that asks Steam for a ticket needs Steam running, and shows you as playing the game while it runs.
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args is ["config", var folder])
        {
            UploadSettings settings = UploadSettings.Read(folder, Console.WriteLine);
            Console.WriteLine($"enabled={settings.Enabled} profiles={(settings.Profiles == null ? "all" : string.Join(",", settings.Profiles))} " +
                              $"shareIds={settings.ShareMultiplayerIds} error={settings.Error ?? "none"} notice={UploadSettings.Notice ?? "none"}");
            return 0;
        }

        if (args is ["storage"]) return StorageTest.SelfTest();
        if (args is ["settings-cache"]) return SettingsCacheTest.SelfTest();
        if (args is ["runlink"]) return RunLinkTest.SelfTest();
        if (args is ["botnet-graph", var gChar]) return BotNetGraphTest.SelfTest(gChar, null);
        if (args is ["botnet-graph", var gChar2, var gSpike]) return BotNetGraphTest.SelfTest(gChar2, gSpike);
        if (args is ["botnet-engine", var eg1, var eg2, var eg3]) return BotNetGraphTest.EngineCheck(eg1, eg2, eg3);
        if (args is ["botnet-graph-prof", var pChar]) return BotNetGraphTest.Profile(pChar, 20);
        if (args is ["botnet-graph-nodes", var nChar, var nIdx]) return BotNetGraphTest.NodeCheck(nChar, int.Parse(nIdx), null, false);
        if (args is ["botnet-graph-nodes", var nChar2, var nIdx2, var nMode]) return BotNetGraphTest.NodeCheck(nChar2, int.Parse(nIdx2), null, nMode == "chained");
        if (args is ["botnet-tok", var tChar, var tFixture, var tParams]) return BotNetTokTest.SelfTest(tChar, tFixture, tParams);
        if (args is ["botnet-tok", var tChar2, var tFixture2, var tParams2, var tVocab]) return BotNetTokTest.SelfTest(tChar2, tFixture2, tParams2, tVocab);
        if (args is ["botnet-loop", var oChar, var oFixture, var oParams, var oVocab]) return BotNetTokTest.LoopTest(oChar, oFixture, oParams, oVocab);
        if (args is ["botnet-e2e", var eChar, var eFixture, var eParams, var eModel]) return BotNetTokTest.EndToEnd(eChar, eFixture, eParams, eModel);
        if (args is ["botnet-e2e", var eChar2, var eFixture2, var eParams2, var eModel2, var eVocab]) return BotNetTokTest.EndToEnd(eChar2, eFixture2, eParams2, eModel2, eVocab);
        if (args is ["botnet-coop", var kChar, var kFixture, var kParams, var kModel, var kVocab]) return BotNetCoopTest.SelfTest(kChar, kFixture, kParams, kModel, kVocab);
        if (args is ["botnet-coop", var kChar2, var kFixture2, var kParams2, var kModel2]) return BotNetCoopTest.SelfTest(kChar2, kFixture2, kParams2, kModel2);
        if (args is ["botnet-coop-gap", var cgChar, var cgParams, var cgModel, var cgFx1, var cgFx2]) return BotNetCoopGapTest.SelfTest(cgChar, [cgFx1, cgFx2], cgParams, cgModel);
        if (args is ["botnet-seats"]) return SeatSignalsTest.SelfTest();
        if (args is ["botnet-virtual"]) return BotNetVirtualTest.SelfTest();
        if (args is ["botnet-coopmask"]) return BotNetCoopMaskTest.SelfTest();
        if (args is ["botnet-coopmask", var cmDir]) return BotNetCoopMaskTest.SelfTest(cmDir);
        if (args is ["botnet-coopmask", var cmDir2, var cmLog]) return BotNetCoopMaskTest.SelfTest(cmDir2, cmLog);
        if (args is ["botnet-live", var lChar, var lFixture, var lSpike, var lVocab]) return BotNetLiveTest.SelfTest(lChar, lFixture, lSpike, lVocab);
        if (args is ["botnet-pick", var pkChar, var pkFrames, var pkPicks, var pkModel, var pkParams]) return BotNetPickTest.Run(pkChar, pkFrames, pkPicks, pkModel, pkParams);
        if (args is ["botnet-pick", var pkChar2, var pkFrames2, var pkPicks2, var pkModel2, var pkParams2, var pkVocab]) return BotNetPickTest.Run(pkChar2, pkFrames2, pkPicks2, pkModel2, pkParams2, pkVocab);
        if (args is ["botnet-vocab", var vPath]) return BotNetVocabTest.SelfTest(vPath, null);
        if (args is ["botnet-vocab", var vPath2, var cPath]) return BotNetVocabTest.SelfTest(vPath2, cPath);
        if (args is ["health"]) return Health();
        if (args is ["loghealth"]) return LogHealthTest.SelfTest();
        if (args is ["teamhelp"]) return TeamHelpTest.SelfTest();
        if (args is ["teamhelp", var thFile]) return TeamHelpTest.Show(thFile);
        if (args is ["teamhelp", var thFile2, var thJunk]) return TeamHelpTest.Show(thFile2, thJunk);

        if (args is ["configedit"]) return ConfigEdit();

        if (args is ["ruler", var fixture]) return Stats.Parity(fixture);
        if (args is ["strength", var sPack, var sRun]) return Stats.Show(sPack, sRun);

        if (args is ["runpanel"]) return RunPanelTest.SelfTest();
        if (args is ["coatlog"]) return CoatLogTest.Run();
        if (args is ["stats"]) return await Stats.SelfTest();
        if (args is ["snapshot"]) return await SnapshotTest.SelfTest();
        if (args is ["pathhints"]) return PathHintsTest.SelfTest();
        if (args is ["shop"]) return ShopTest.SelfTest() | ShopScreenTest.SelfTest(false);
        if (args is ["shop", "dump"]) return ShopScreenTest.SelfTest(true);
        if (args is ["help"]) return HelpTest.SelfTest();
        if (args is ["pagerate", var siteFolder, var demandFile, .. var pageArgs])
            return PageRatingTest.Run(siteFolder, demandFile,
                pageArgs.Length > 0 ? pageArgs[0]
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlayTheSpire2", "steam"),
                pageArgs.Skip(1).ToArray());
        if (args is ["warmup-race", .. var raceArgs]) return WarmupRaceTest.Run(raceArgs);
        if (args is ["warmup"]) return WarmupTest.SelfTest();
        if (args is ["warmup", var warmMode]) return WarmupTest.Time(warmMode);
        if (args is ["chests"]) return ChestTest.SelfTest();
        if (args is ["chests", var entriesFile]) return ChestTest.SelfTest(entriesFile);
        if (args is ["shops"]) return ShopLogTest.SelfTest();
        if (args is ["clicks"]) return ClickEvidenceTest.SelfTest();
        if (args is ["hover-cache"]) return HoverCacheTest.SelfTest();
        if (args is ["held"]) return HeldTest.SelfTest();
        if (args is ["ancients"]) return AncientsTest.SelfTest();
        if (args is ["mimic"]) return MimicTest.SelfTest();
        if (args is ["botpick"]) return BotPickTest.SelfTest();
        if (args is ["wingedboots"]) return WingedBootsPickTest.SelfTest(null);
        if (args is ["wingedboots", var wbDir]) return WingedBootsPickTest.SelfTest(wbDir);
        if (args is ["bothealth"]) return BotHealthTest.SelfTest();
        if (args is ["botgrid"]) return BotGridTest.SelfTest();
        if (args is ["unwind"]) return DeckUnwindTest.SelfTest();
        if (args is ["replaycover"]) return ReplayCoverTest.SelfTest();
        if (args is ["carry"]) return CarryTest.SelfTest();
        if (args is ["carry", "replay", var cSrc, var cDest]) return CarryTest.Replay(cSrc, cDest);
        if (args is ["adviceid"]) return AdviceIdentityTest.SelfTest();
        if (args is ["uploadresult"]) return UploadResultTest.Result();
        if (args is ["sitesafe"]) return UploadResultTest.SiteSafe_();
        if (args is ["replay", var rSolves, var rSynergy, var rCards, var rPack, var rOut, .. var rFolders])
            return Replay.Run(rSolves, rSynergy, rCards, rPack, rOut, rFolders.Where((f, i) => f != "--any" && f != "--no-late-bar" && f != "--picks" && !(i > 0 && rFolders[i - 1] == "--picks")).ToList(),
                any: rFolders.Contains("--any"),
                lateBarOff: rFolders.Contains("--no-late-bar"),
                picksFile: Array.IndexOf(rFolders, "--picks") is var at && at >= 0 && at + 1 < rFolders.Length ? rFolders[at + 1] : null);
        if (args is ["serve", var vSolves, var vSynergy, var vCards, var vPack, var vPicks])
            return Serve.Run(vSolves, vSynergy, vCards, vPack, vPicks);
        if (args is ["picks", var pModel, var pState, var pOut]) return Replay.Picks(pModel, pState, pOut);
        if (args is ["advice"]) return Advice.SelfTest();
        if (args is ["advice", var solves]) return Advice.Lists(solves);
        if (args is ["advice", var solveFile, var synergyFile, var who, var owned, var offered])
            return Advice.Preview(solveFile, synergyFile, who, owned, offered);
        if (args is ["advice", var solveFile2, var synergyFile2, var who2, var owned2, var offered2, var act])
            return Advice.Preview(solveFile2, synergyFile2, who2, owned2, offered2, int.Parse(act));
        if (args is ["advice", var solveFile3, var synergyFile3, var who3, var owned3, var offered3, var act3, var asc])
            return Advice.Preview(solveFile3, synergyFile3, who3, owned3, offered3, int.Parse(act3), int.Parse(asc));
        if (args is ["advice", var solveFile4, var synergyFile4, var who4, var owned4, var offered4, var act4, var asc4,
                var cardData])
            return Advice.Preview(solveFile4, synergyFile4, who4, owned4, offered4, int.Parse(act4), int.Parse(asc4),
                cardData);
        if (args is ["advice", var solveFile5, var synergyFile5, var who5, var owned5, var offered5, var act5, var asc5,
                var cardData5, var floor])
            return Advice.Preview(solveFile5, synergyFile5, who5, owned5, offered5, int.Parse(act5), int.Parse(asc5),
                cardData5, int.Parse(floor));
        if (args is ["advice", var solveFile6, var synergyFile6, var who6, var owned6, var offered6, var act6, var asc6,
                var cardData6, var floor6, var recent])
            return Advice.Preview(solveFile6, synergyFile6, who6, owned6, offered6, int.Parse(act6), int.Parse(asc6),
                cardData6, int.Parse(floor6), recent);

        if (args is ["stats", var cache, var packUrl]) return await Stats.Fetch(cache, new Uri(packUrl));

        if (args is ["ticket"])
        {
            return await WithSteam(async () =>
            {
                Uploader.Ticket ticket = await SteamTicket.GetAsync();
                Console.WriteLine($"Steam says the player is {ticket.SteamId}; ticket is {ticket.Hex.Length / 2} bytes.");
                ticket.Release();
                return 0;
            });
        }

        if (args.Length >= 3 && args[0] == "upload")
        {
            List<string> rest = args.Skip(2).ToList();
            string? claim = null;
            int flag = rest.IndexOf("--as");
            if (flag >= 0 && flag + 1 < rest.Count)
            {
                claim = rest[flag + 1];
                rest.RemoveRange(flag, 2);
            }

            Uri endpoint = new(args[1]);
            string? configDir = Take(rest, "--config");
            string? profile = Take(rest, "--profile");
            Func<UploadSettings>? settings = configDir == null ? null : () => UploadSettings.Read(configDir, Console.WriteLine);
            return claim != null
                ? await Upload(endpoint, rest, () => Task.FromResult(new Uploader.Ticket(claim, new string('0', 64), () => { })), settings, profile)
                : await WithSteam(() => Upload(endpoint, rest, SteamTicket.GetAsync, settings, profile));
        }

        if (args is ["backfill", var url, var steamDir])
        {
            Uri endpoint = new(url);
            return await WithSteam(() => Backfill(endpoint, steamDir));
        }

        Console.Error.WriteLine("usage: SlayMyStatsProbe ticket\n" +
                                "       SlayMyStatsProbe upload <endpoint> <file.run>... [--as <steamid>]\n" +
                                "       SlayMyStatsProbe backfill <endpoint> <steam folder>");
        return 2;
    }

    /// <summary>Changes keys in made-up config files and fails unless only the asked-for value moved, and a broken
    /// file stayed as it was.</summary>
    private static int ConfigEdit()
    {
        string folder = Directory.CreateTempSubdirectory("smst-configedit").FullName;
        string path = Path.Combine(folder, "config.json");
        bool ok = true;
        void Case(string name, string? before, string key, bool value, string? after)
        {
            if (before == null) File.Delete(path);
            else File.WriteAllText(path, before);
            bool wrote = ConfigEditor.SetFlag(path, key, value);
            // Decoded from the bytes, so a byte order mark shows.
            string got = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
            bool pass = wrote == (after != null) && got == (after ?? before);
            ok &= pass;
            Console.WriteLine($"{(pass ? "ok  " : "FAIL")} {name}{(pass ? "" : $": wrote={wrote} got={got}")}");
        }

        Case("change one value, keep comments and other keys",
            "{\r\n  // mine\r\n  \"a\": true, // note\r\n  \"profiles\": [\"profile1\"],\r\n}\r\n", "a", false,
            "{\r\n  // mine\r\n  \"a\": false, // note\r\n  \"profiles\": [\"profile1\"],\r\n}\r\n");
        Case("add a missing key", "{\n  \"a\": true\n}\n", "b", false, "{\n  \"b\": false,\n  \"a\": true\n}\n");
        Case("add to an empty object", "{}", "b", true, "{\n  \"b\": true}");
        Case("leave a nested key of the same name", "{\"x\":{\"a\":true},\"a\":true}", "a", false,
            "{\"x\":{\"a\":true},\"a\":false}");
        Case("replace a value of the wrong kind", "{\"a\": \"yes\", \"b\": 1}", "a", true, "{\"a\": true, \"b\": 1}");
        Case("make a missing file", null, "a", false, "{\n  \"a\": false\n}\n");
        Case("keep a byte order mark", "﻿{\"a\":true}", "a", false, "﻿{\"a\":false}");
        Case("never write a broken file", "{\"a\": true,, }", "a", false, null);
        Case("never write a file that is not an object", "[1]", "a", false, null);

        Directory.Delete(folder, recursive: true);
        Console.WriteLine(ok ? "config edits OK" : "config edits WRONG");
        return ok ? 0 : 1;
    }

    /// <summary>Feeds the debug self-check a clean run, then a save-and-resume that recorded a fight twice and one
    /// that never closed, and fails unless it flags exactly those.</summary>
    private static int Health()
    {
        static string[] Run(Action<Action<string>> script)
        {
            List<string> found = [];
            RunHealth.Enabled = true;
            RunHealth.Log = m => found.Add(m);
            EventLog.Reset();
            script(key =>
            {
                EventLog.NewFight();
                EventLog.Add("fight0", new() { ["key"] = key });
                EventLog.Add("play1");
            });
            return found.ToArray();
        }

        string[] clean = Run(fight => { fight("a"); EventLog.Add("fight1"); fight("b"); EventLog.Add("fight1"); EventLog.Verify(true); });
        string[] twice = Run(fight => { fight("a"); EventLog.Add("fight1"); fight("a"); EventLog.Add("fight1"); EventLog.Verify(true); });
        string[] open = Run(fight => { fight("a"); EventLog.Verify(true); });

        // Damage dealt: this player's hits on enemies, Block included; the biggest card hit counts its overkill.
        EventLog.Reset();
        EventLog.NewFight();
        EventLog.Add("fight0");
        void Hit(int slot, int total, int over, string? card, string by = "P", string target = "Nibbit") =>
            EventLog.Add("hit", new() { ["by"] = by, ["t"] = target, ["sourceSlot"] = slot, ["enemy"] = target != "P",
                ["card"] = card, ["total"] = total, ["ovk"] = over });
        Hit(0, 12, 9, "CARD.STRIKE");           // legacy log entry without an action
        void StartCard(int action)
        {
            EventLog.CurrentAction.Value = null;
            EventLog.Add("action0", new() { ["id"] = action, ["kind"] = "card",
                ["model"] = "CARD.MULTI", ["sourceSlot"] = 0 });
            EventLog.CurrentAction.Value = action;
        }
        StartCard(1);
        Hit(0, 10, 0, "CARD.MULTI");
        Hit(0, 10, 0, "CARD.MULTI", target: "Other enemy");
        Hit(0, 8, 2, "CARD.MULTI");
        Hit(0, 30, 0, null);                    // a Power's damage: in the total, not a card's hit
        StartCard(2);
        Hit(0, 10, 0, "CARD.MULTI");           // same card, separate play
        EventLog.CurrentAction.Value = null;
        Hit(1, 50, 0, "CARD.STRIKE");           // the other player's
        Hit(0, 40, 0, "CARD.STRIKE", target: "P");
        Hit(0, 40, 0, null, by: "Osty");
        void Play(int slot, int turn) => EventLog.Add("play1", new() { ["sourceSlot"] = slot, ["playerTurn"] = turn });
        void Energy(int slot, int amount, int? turn = null) =>
            EventLog.Add("energy+", new() { ["targetSlot"] = slot, ["n"] = amount, ["playerTurn"] = turn });
        void Draw(int slot, int? turn = null) =>
            EventLog.Add("draw1", new() { ["targetSlot"] = slot, ["playerTurn"] = turn });
        void Block(int slot, int amount, string target = "P") =>
            EventLog.Add("blk", new() { ["targetSlot"] = slot, ["n"] = amount, ["c"] = target });
        EventLog.Add("erese", new() { ["targetSlot"] = 0, ["turn"] = 1, ["energy"] = 3 });
        Energy(0, 2);                           // old log: use this player's last turn marker
        Play(0, 1);
        Play(0, 1);
        Energy(0, 3, 1);
        Draw(0);
        Draw(0);
        Draw(1);
        Block(0, 9);
        Block(0, 12);
        Block(1, 100);
        Block(0, 100, "Osty");
        Play(1, 2);
        Energy(1, 100, 2);                     // the other player's extra turn
        Play(0, 2);
        Energy(0, 4);
        Draw(0, 2);
        Block(0, 11);
        EventLog.NewFight();
        EventLog.Add("fight0");
        Play(0, 1);                            // turn one of a different fight
        StartCard(1);                          // IDs can be reused after save and resume
        Hit(0, 10, 0, "CARD.MULTI");
        EventLog.CurrentAction.Value = null;
        Energy(0, 4, 1);
        Draw(0, 1);
        Block(0, 13);
        var expected = new CombatRecords(90, 30, 2, 5, 21, 2, 80);
        bool records = EventLog.RecordsFor(0, 2) == expected && EventLog.RecordsFor(0, 3) == null;
        var checkpoint = EventLog.Take();
        EventLog.Reset();
        EventLog.Restore(checkpoint);
        records &= EventLog.RecordsFor(0, 2) == expected;
        Console.WriteLine($"combat records: {EventLog.RecordsFor(0, 2)}");

        // Added fields (instance, cost, caps) ride along: old readers ignore them and the log still serialises.
        EventLog.Reset();
        EventLog.NewFight();
        EventLog.Add("fight0", new() { ["caps"] = new System.Text.Json.Nodes.JsonArray("aff", "upg") });
        EventLog.Add("draw1", new() { ["targetSlot"] = 0, ["card"] = "CARD.X", ["instance"] = 7, ["cost"] = -1, ["x"] = true });
        string taken = EventLog.Take()?.ToJsonString() ?? "";
        bool newShape = taken.Contains("\"caps\":[\"aff\",\"upg\"]") && taken.Contains("\"instance\":7") && taken.Contains("\"v\":3");
        Console.WriteLine($"new-shape events serialise: {newShape}");

        // A fight started again after a quit: the first try stays, closed by a restart event; attempts count up;
        // the abandoned tries are skipped by the records and the health check.
        EventLog.Reset();
        RunHealth.Enabled = true;
        List<string> restartFindings = [];
        RunHealth.Log = m => restartFindings.Add(m);
        int first = EventLog.BeginFight(retry: false);
        EventLog.Add("fight0", new() { ["hp"] = 80, ["key"] = "k" });
        EventLog.SetTurn(3);
        EventLog.Add("hp", new() { ["c"] = "P", ["d"] = -9, ["targetSlot"] = 0, ["hp"] = 71 });
        EventLog.Add("play1", new() { ["sourceSlot"] = 0 });
        int second = EventLog.BeginFight(retry: true);
        EventLog.Add("fight0", new() { ["hp"] = 80, ["key"] = "k", ["attempt"] = second });
        EventLog.SetTurn(2);
        EventLog.Add("hp", new() { ["c"] = "P", ["d"] = -4, ["targetSlot"] = 0, ["hp"] = 76 });
        int third = EventLog.BeginFight(retry: true);
        EventLog.Add("fight0", new() { ["hp"] = 80, ["key"] = "k", ["attempt"] = third });
        EventLog.Add("hit", new() { ["by"] = "P", ["t"] = "Jaw", ["sourceSlot"] = 0, ["total"] = 7 });
        EventLog.Add("fight1");
        int next = EventLog.BeginFight(retry: false);    // a different fight: no restart, attempt 1
        EventLog.Add("fight0", new() { ["hp"] = 71, ["key"] = "j" });
        EventLog.Add("fight1");
        EventLog.Verify(true);
        string log = EventLog.Take()?.ToJsonString() ?? "";
        bool restartOk = first == 1 && second == 2 && third == 3 && next == 1
                         && log.Contains("\"k\":\"restart\",\"a\":{\"attempt\":1,\"next\":2,\"turn\":3,\"hp\":71,\"ended\":false,\"abandoned\":true}")
                         && log.Contains("\"k\":\"restart\",\"a\":{\"attempt\":2,\"next\":3,\"turn\":2,\"hp\":76,\"ended\":false,\"abandoned\":true}")
                         && log.Split("\"k\":\"restart\"").Length == 3
                         && restartFindings.Count(f => f.Contains("fight-unclosed") || f.Contains("duplicate-fight")) == 0
                         && EventLog.RecordsFor(0, 2) is { Damage: 7 };    // two real fights; only attempt 3's hit counts
        Console.WriteLine($"restart attempts: {restartOk} ({string.Join("|", restartFindings)})");

        bool ok = newShape && records && restartOk && clean.Length == 0
                  && twice.Length == 1 && twice[0].Contains("duplicate-fight")
                  && open.Length == 1 && open[0].Contains("fight-unclosed");
        Console.WriteLine($"clean: {clean.Length} findings; repeated fight: {string.Join("|", twice)}; unclosed: {string.Join("|", open)}");
        Console.WriteLine(ok ? "health checks OK" : "health checks WRONG");
        return ok ? 0 : 1;
    }

    private static string? Take(List<string> rest, string flag)
    {
        int i = rest.IndexOf(flag);
        if (i < 0 || i + 1 >= rest.Count) return null;
        string value = rest[i + 1];
        rest.RemoveRange(i, 2);
        return value;
    }

    private static async Task<int> Upload(Uri endpoint, List<string> runFiles, Func<Task<Uploader.Ticket>> getTicket,
        Func<UploadSettings>? settings = null, string? profile = null)
    {
        string queueDir = Path.Combine(Path.GetTempPath(), "SlayMyStatsProbe", Guid.NewGuid().ToString("N"));
        Uploader uploader = new(endpoint, queueDir, getTicket, Console.WriteLine, "probe", settings);
        foreach (string file in runFiles)
        {
            // as the run-end hook does: a run whose profile the config leaves out is never queued
            if (uploader.Wants(profile)) uploader.Enqueue(File.ReadAllText(file), mods: [], profile: profile);  // no game, so no mods to report
            else Console.WriteLine($"{Path.GetFileName(file)}: profile {profile ?? "unknown"} isn't on the list; not queued.");
        }

        await uploader.DrainAsync();

        int left = Directory.GetFiles(queueDir, "*.json").Length;
        Console.WriteLine(left == 0 ? "Queue is empty: everything was sent." : $"{left} run(s) still queued in {queueDir}.");
        return left == 0 ? 0 : 1;
    }

    private static async Task<int> Backfill(Uri endpoint, string steamDir)
    {
        string queueDir = Path.Combine(Path.GetTempPath(), "SlayMyStatsProbe", $"backfill-{endpoint.Host.Split('.')[0]}");
        Uploader uploader = new(endpoint, queueDir, SteamTicket.GetAsync, Console.WriteLine, "probe");
        uploader.Backfill(steamDir);
        await uploader.DrainAsync();

        int left = Directory.GetFiles(queueDir, "*.json").Length;
        Console.WriteLine(left == 0 ? "Queue is empty." : $"{left} run(s) still queued in {queueDir}.");
        return left == 0 ? 0 : 1;
    }

    /// <summary>Stand in for the game: start Steam, and keep its callbacks running while the work is done.</summary>
    private static async Task<int> WithSteam(Func<Task<int>> work)
    {
        if (!SteamAPI.Init())
        {
            Console.Error.WriteLine("Steam didn't start. Is the Steam client running, and signed in to an account that owns the game?");
            return 1;
        }

        using CancellationTokenSource done = new();
        Task pump = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                SteamAPI.RunCallbacks();
                await Task.Delay(50);
            }
        });

        try
        {
            return await work();
        }
        catch (Uploader.TicketException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        finally
        {
            done.Cancel();
            await pump;
            SteamAPI.Shutdown();
        }
    }
}
