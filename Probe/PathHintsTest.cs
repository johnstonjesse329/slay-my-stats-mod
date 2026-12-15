using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Path hints (PathHints), without the game.</summary>
public static class PathHintsTest
{
    private static HintNode N(string id, HintKind kind, params string[] to) => new(id, kind, to);

    // s -> r(est) -> e1 -> m;  s -> e0 -> m;  r -> o -> m;  m -> e2 -> boss.
    // e0 and e1 can be walked around (through o), e2 can't. Only e1 and e2 have a rest before them.
    private static readonly HintGraph Map = new(
    [
        N("s", HintKind.Other, "r", "e0"), N("r", HintKind.Rest, "e1", "o"), N("e0", HintKind.Elite, "m"),
        N("e1", HintKind.Elite, "m"), N("o", HintKind.Other, "m"), N("m", HintKind.Other, "e2"),
        N("e2", HintKind.Elite, "b"), N("b", HintKind.Boss),
    ], ["s"]);

    private static readonly HashSet<string> Multi = ["CARD.WHIRL"];
    private static readonly string[] Plain = ["CARD.STRIKE"], Whirl = ["CARD.STRIKE", "CARD.WHIRL"];
    private static readonly string[] None = [];

    private static HintResult Run(string? at, int hp = 100, int max = 100, int act = 3, int asc = 0, string[]? deck = null,
        string[]? relics = null, HintGraph? graph = null, int gold = 0) =>
        PathHints.Compute(act, asc, hp, max, deck ?? Plain, relics ?? None, Multi, graph ?? Map, at, gold: gold);

    private static string Ids(HintResult r) => string.Join(",", r.Elites.Select(e => e.Id).OrderBy(i => i));

    /// <summary>The act 2 map of a real run (Probe/pathhints_map_act2.json), as the game builds the graph: the points,
    /// the boss, and the first row as the points a player can enter first.</summary>
    internal static HintGraph RealMap()
    {
        using Stream res = typeof(PathHintsTest).Assembly.GetManifestResourceStream("pathhints_map_act2.json")!;
        System.Text.Json.Nodes.JsonObject map = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(res)!;
        static string Id(System.Text.Json.Nodes.JsonNode? p) => $"{(int)p![0]!},{(int)p[1]!}";
        List<HintNode> nodes = [];
        foreach (System.Text.Json.Nodes.JsonNode? p in map["points"]!.AsArray())
        {
            HintKind kind = (string)p![2]! switch
            {
                "Elite" => HintKind.Elite, "Monster" => HintKind.Fight, "Unknown" => HintKind.Unknown,
                "RestSite" => HintKind.Rest, "Shop" => HintKind.Shop, _ => HintKind.Other,
            };
            nodes.Add(new HintNode(Id(p), kind, p[3]!.AsArray().Select(Id).ToList()));
        }
        nodes.Add(new HintNode(Id(map["boss"]), HintKind.Boss, []));
        return new HintGraph(nodes, nodes.Where(n => n.Id.StartsWith("1,")).Select(n => n.Id).ToList());
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        EliteHint Elite(HintResult r, string id) => r.Elites.Single(e => e.Id == id);

        Check("reach: from the start every elite", Ids(Run(null)) == "e0,e1,e2");
        Check("reach: from a mid-map node, elites behind are ignored", Ids(Run("r")) == "e1,e2" && Ids(Run("m")) == "e2");
        Check("reach: the current node itself is not ahead", Ids(Run("e1")) == "e2" && Ids(Run("e2")) == "");
        Check("reach: an unknown current node falls back to the start points", Ids(Run("zzz")) == "e0,e1,e2");

        HintResult start = Run(null);
        Check("rest: a rest site on some path before the elite", Elite(start, "e1").RestBefore && Elite(start, "e2").RestBefore);
        Check("rest: none on any path", !Elite(start, "e0").RestBefore);
        HintResult atRest = Run("r");
        Check("rest: the node you stand on doesn't count", !Elite(atRest, "e1").RestBefore && !Elite(atRest, "e2").RestBefore);
        Check("around: a path to the boss that skips the elite", Elite(start, "e0").WayAround && Elite(start, "e1").WayAround);
        Check("around: every path goes through it", !Elite(start, "e2").WayAround && !Elite(Run("m"), "e2").WayAround);
        Check("around: judged from where you stand", !Elite(Run("e1"), "e2").WayAround && Elite(atRest, "e1").WayAround);

        Check("band: low under 40%", PathHints.Band(39, 100, 0) == HpBand.Low && PathHints.Band(40, 100, 0) == HpBand.Risky);
        Check("band: risky up to 50% below Ascension 8",
            PathHints.Band(49, 100, 7) == HpBand.Risky && PathHints.Band(50, 100, 7) == HpBand.Fine);
        Check("band: risky up to 60% from Ascension 8",
            PathHints.Band(59, 100, 8) == HpBand.Risky && PathHints.Band(60, 100, 8) == HpBand.Fine &&
            PathHints.Band(39, 100, 8) == HpBand.Low && PathHints.Band(40, 100, 8) == HpBand.Risky);
        Check("band: no max health is fine", PathHints.Band(0, 0, 0) == HpBand.Fine);
        Check("rest free: a path gets there with no rest site first",
            Elite(start, "e0").RestFree && Elite(start, "e2").RestFree && !Elite(start, "e1").RestFree &&
            Elite(start, "e1").RestBefore && Elite(start, "e2").RestBefore);

        Check("gap: act 1 a multi card closes it, none leaves it",
            !Run(null, act: 1, deck: Whirl).Elites[0].DeckGap && Run(null, act: 1).Elites[0].DeckGap);
        foreach (string relic in PathHints.MultiRelics)
            Check($"gap: act 1 {relic} closes it", !Run(null, act: 1, relics: [relic]).Elites[0].DeckGap);
        Check("gap: act 1 another relic doesn't", Run(null, act: 1, relics: ["RELIC.VAJRA"]).Elites[0].DeckGap);
        Check("gap: act 2 a card closes it, a relic doesn't",
            !Run(null, act: 2, deck: Whirl).Elites[0].DeckGap && Run(null, act: 2).Elites[0].DeckGap &&
            Run(null, act: 2, relics: [PathHints.MultiRelics[0]]).Elites[0].DeckGap);
        Check("gap: act 3 never", !Run(null, act: 3).Elites[0].DeckGap);

        Check("colour: none when fine and no gap", Run(null).Elites.All(e => e.Tint == HintTint.None));
        Check("colour: a deck gap alone tints nothing", Run(null, act: 1).Elites.All(e => e.Tint == HintTint.None));
        Check("colour: yellow for risky alone", Run(null, hp: 45).Elites.Single(e => e.Id == "e0").Tint == HintTint.Yellow);
        Check("colour: risky stays yellow with a gap", Run(null, hp: 45, act: 1).Elites.Single(e => e.Id == "e0").Tint == HintTint.Yellow);
        Check("colour: red for low", Run(null, hp: 10).Elites.Single(e => e.Id == "e0").Tint == HintTint.Red);
        Check("colour: an elite with a rest site first on every path is not outlined, whatever the health",
            Elite(Run(null, hp: 30), "e1").Tint == HintTint.None && Elite(Run(null, hp: 45), "e1").Tint == HintTint.None &&
            Elite(Run(null, hp: 10), "e1").Tint == HintTint.None);
        Check("colour: a mixed elite keeps its band colour (no easing)",
            Elite(Run(null, hp: 30), "e2").Tint == HintTint.Red && Elite(Run(null, hp: 45), "e2").Tint == HintTint.Yellow &&
            Elite(Run(null, hp: 30), "e0").Tint == HintTint.Red);

        string[] Lines(HintResult r) => r.Words.Split('\n');
        Check("words: no elites ahead", Run("e2").Words == PathHints.NoElites && Run("e2").MostElites == 0);
        HintResult clearOfWorries = Run("o", graph: new HintGraph(
            [N("o", HintKind.Other, "e", "b"), N("e", HintKind.Elite, "b"), N("b", HintKind.Boss)], ["o"]));
        Check("words: elites ahead, none to warn about", clearOfWorries.Words == PathHints.AllClear + "\n[green]Green[/green] route: 1 elites, the most (rest sites: 0), safe\nForks to a rest site on the green route: 0");
        HintResult low1 = Run(null, hp: 30, max: 80, act: 1);
        Check("words: low, gap, rests and unavoidable, in that order",
            low1.Words == "HP 30/80: low for an elite\nNo card that hits all enemies\n" +
                          "2 of 3 elites ahead have a rest site before them\n1 elite ahead can't be avoided\n" +
                          "[red]Red[/red] route: 2 elites, the most (rest sites: 1), risky\nForks to a rest site on the red route: 0\n[green]Green[/green] route: 1 elites (rest sites: 1), safe");
        Check("words: risky line uses the un-eased band",
            Lines(Run(null, hp: 45, act: 3))[0] == "HP 45/100: risky for an elite" &&
            Lines(Run("r", hp: 30, act: 3))[0] == "HP 30/100: low for an elite");
        Check("words: no rest line without a health line",
            !Run(null, act: 3).Words.Contains("have a rest site") && !Run(null, act: 2).Words.Contains("have a rest site") &&
            Run(null, hp: 45, act: 3).Words.Contains("rest site"));
        Check("words: the route line shows whenever an elite is ahead",
            Run(null).Words.Contains("[red]Red[/red] route: 2 elites, the most") && !Run("e2").Words.Contains("the most"));
        HintGraph twoStuck = new(
        [
            N("a", HintKind.Other, "e1"), N("e1", HintKind.Elite, "e2"), N("e2", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("words: plural unavoidable",
            Run(null, graph: twoStuck).Words == "2 elites ahead can't be avoided\n[green]Green[/green] route: 2 elites, the most (rest sites: 0), risky\nForks to a rest site on the green route: 0");
        Check("words: a gap alone", Run("o", act: 2, graph: new HintGraph(
            [N("o", HintKind.Other, "e", "b"), N("e", HintKind.Elite, "b"), N("b", HintKind.Boss)], ["o"])).Words ==
            "No card that hits all enemies\n[green]Green[/green] route: 1 elites, the most (rest sites: 0), safe\nForks to a rest site on the green route: 0");

        string R(HintResult r) => string.Join(",", r.Route);
        string Shop(HintResult r) => string.Join(",", r.ShopRoute);
        string M(HintResult r) => string.Join(",", r.ModerateRoute);
        // From a: a far shop behind an enemy on the left, a nearer one behind a mystery room on the right.
        HintGraph shops = new(
        [
            N("a", HintKind.Other, "f", "q"), N("f", HintKind.Fight, "o"), N("o", HintKind.Other, "s2"),
            N("s2", HintKind.Shop, "b"), N("q", HintKind.Unknown, "s1"), N("s1", HintKind.Shop, "x"),
            N("x", HintKind.Other, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("shop: at 200 gold or more the way to the nearest shop is shown, from where you stand; at 199 it is not",
            Shop(Run(null, graph: shops, gold: 301)) == "a,q,s1" && Shop(Run("a", graph: shops, gold: 301)) == "a,q,s1" &&
            Shop(Run("f", graph: shops, gold: 301)) == "f,o,s2" && Shop(Run(null, act: 2, graph: shops, gold: 199)) == "" &&
            Shop(Run(null, graph: shops, gold: 200)) == "a,q,s1" && Shop(Run(null, graph: shops, gold: 261)) == "a,q,s1" &&
            Shop(Run("s1", graph: shops, gold: 999)) == "" &&
            Run("a", graph: shops, gold: 301).Words.EndsWith("[gold]Gold[/gold] route: shop in 2 steps for 301 gold, 0 elites (rest sites: 0), safe") &&
            Run("q", graph: shops, gold: 301).Words.EndsWith("[gold]Gold[/gold] route: shop next for 301 gold"));
        Check("shop: a held Foul Potion counts as 100 gold, so 120 gold and one reaches the shop and 120 alone does not",
            PathHints.FoulPotionGold == 100 &&
            PathHints.PlanningGold(120, ["POTION.FOUL_POTION"]) == 220 && PathHints.PlanningGold(120, []) == 120 &&
            PathHints.PlanningGold(120, ["POTION.FOUL_POTION"]) >= PathHints.ShopGold &&
            PathHints.PlanningGold(120, ["POTION.BLOCK_POTION"]) < PathHints.ShopGold &&
            Shop(Run(null, graph: shops, gold: PathHints.PlanningGold(120, ["POTION.FOUL_POTION"]))) == "a,q,s1" &&
            Shop(Run(null, act: 2, graph: shops, gold: PathHints.PlanningGold(120, []))) == "");
        // Below 400 gold the first of two close shops is skipped for the later one.
        HintGraph twoShops(bool detour) => new(
        [
            N("a", HintKind.Other, "f1", detour ? "p" : "f1"), N("f1", HintKind.Fight, "A"), N("A", HintKind.Shop, "u"),
            N("u", HintKind.Unknown, "B"), N("p", HintKind.Fight, "q"), N("q", HintKind.Fight, "r"),
            N("r", HintKind.Fight, "B"), N("B", HintKind.Shop, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        HintGraph oneShop = new(
        [
            N("a", HintKind.Other, "f1"), N("f1", HintKind.Fight, "A"), N("A", HintKind.Shop, "u"),
            N("u", HintKind.Unknown, "e1"), N("e1", HintKind.Fight, "e2"), N("e2", HintKind.Fight, "e3"),
            N("e3", HintKind.Fight, "e4"), N("e4", HintKind.Fight, "B"), N("B", HintKind.Shop, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        Check("shop pair: below 400 gold the route skips the first of two close shops by a way around it (h)",
            PathHints.ShopSpendGold == 400 && PathHints.ShopPairSteps == 3 &&
            Shop(Run(null, graph: twoShops(true), gold: 355)) == "a,p,q,r,B" &&
            Shop(Run(null, graph: twoShops(true), gold: 400)) == "a,f1,A" &&
            Shop(Run(null, graph: twoShops(true), gold: 450)) == "a,f1,A");
        Check("shop pair: when the only way to the later shop passes the first, it goes through it (i)",
            Shop(Run(null, graph: twoShops(false), gold: 355)) == "a,f1,A,u,B" &&
            Shop(Run(null, graph: twoShops(false), gold: 450)) == "a,f1,A");
        Check("shop pair: a single shop, or a second one too far on, is unchanged at 355 gold (j)",
            Shop(Run(null, graph: oneShop, gold: 355)) == "a,f1,A" &&
            Shop(Run(null, graph: shops, gold: 355)) == "a,q,s1");
        Check("shop pair: a Foul Potion counts toward the 400 (k)",
            Shop(Run(null, graph: twoShops(true), gold: PathHints.PlanningGold(310, ["POTION.FOUL_POTION"]))) == "a,f1,A" &&
            Shop(Run(null, graph: twoShops(true), gold: PathHints.PlanningGold(310, []))) == "a,p,q,r,B");
        // Green route: the nth shop on the route needs n * 200 gold, else it costs a fight; the mystery room costs 0.5.
        HintResult Green(HintGraph g, int gold, string? at = null, bool visited = true) =>
            PathHints.Compute(3, 0, 100, 100, Plain, None, Multi, g, at, mysteryFight: 0.5, gold: gold, shopVisited: visited);
        HintGraph pairNear = new(
        [
            N("a", HintKind.Other, "s1"), N("s1", HintKind.Shop, "x"), N("x", HintKind.Other, "s2", "u"),
            N("s2", HintKind.Shop, "end"), N("u", HintKind.Unknown, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        HintGraph pairFar = new(
        [
            N("a", HintKind.Other, "s1"), N("s1", HintKind.Shop, "x1"), N("x1", HintKind.Other, "x2"),
            N("x2", HintKind.Other, "x3"), N("x3", HintKind.Other, "u", "s2"),
            N("s2", HintKind.Shop, "end"), N("u", HintKind.Unknown, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        HintGraph lone = new(
        [
            N("a", HintKind.Other, "s", "u"), N("s", HintKind.Shop, "end"), N("u", HintKind.Unknown, "end"),
            N("end", HintKind.Boss),
        ], ["a"]);
        Check("moderate shops: after a shop visit a single shop needs 200 gold: 199 takes the mystery room, 200 the shop",
            PathHints.ShopPairGold == 200 && M(Green(lone, 199)) == "a,u,end" && M(Green(lone, 200)) == "a,s,end" &&
            M(Green(lone, PathHints.PlanningGold(100, ["POTION.FOUL_POTION"]))) == "a,s,end");
        Check("moderate shops: two shops need 400: 399 skips the second, 400 keeps both (2 steps apart and 4)",
            M(Green(pairNear, 399)) == "a,s1,x,u,end" && M(Green(pairNear, 400)) == "a,s1,x,s2,end" &&
            M(Green(pairFar, 399)) == "a,s1,x1,x2,x3,u,end" && M(Green(pairFar, 400)) == "a,s1,x1,x2,x3,s2,end" &&
            M(Green(pairNear, PathHints.PlanningGold(300, ["POTION.FOUL_POTION"]))) == "a,s1,x,s2,end" &&
            M(Green(pairNear, PathHints.PlanningGold(299, []))) == "a,s1,x,u,end");
        Check("moderate shops: standing on a shop counts as the first",
            M(Green(pairNear, 399, "s1")).Contains('u') && M(Green(pairNear, 400, "s1")).Contains("s2"));
        Check("moderate shops: before any shop visit the first shop is free whatever the gold, the second still needs 400",
            M(Green(lone, 50, visited: false)) == "a,s,end" && M(Green(lone, 50, visited: true)) == "a,u,end" &&
            M(Green(pairNear, 50, visited: false)) == "a,s1,x,u,end" && M(Green(pairNear, 399, visited: false)) == "a,s1,x,u,end" &&
            M(Green(pairNear, 400, visited: false)) == "a,s1,x,s2,end");
        HintGraph Near(int k) => new(
        [
            N("a", HintKind.Other, k > 1 ? "o1" : "s", "u"), .. Enumerable.Range(1, Math.Max(0, k - 1)).Select(i =>
                N($"o{i}", HintKind.Other, i < k - 1 ? $"o{i + 1}" : "s")),
            N("s", HintKind.Shop, "end"), N("u", HintKind.Unknown, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        Check("moderate broke: at 0 gold a shop within 5 steps costs a fight even with no shop visited; further, the usual rules",
            PathHints.BrokeShopFloors == 5 &&
            M(Green(Near(2), 0, "a", visited: false)) == "a,u,end" && M(Green(Near(5), 0, "a", visited: false)) == "a,u,end" &&
            M(Green(Near(6), 0, "a", visited: false)) == "a,o1,o2,o3,o4,o5,s,end" &&
            M(Green(Near(2), 1, "a", visited: false)) == "a,o1,s,end");
        // s3 is the third shop and s2 (unaffordable at 399) still counts as the second.
        HintGraph chain = new(
        [
            N("a", HintKind.Other, "s1"), N("s1", HintKind.Shop, "p"), N("p", HintKind.Other, "s2"),
            N("s2", HintKind.Shop, "y"), N("y", HintKind.Other, "s3", "u"), N("s3", HintKind.Shop, "end"),
            N("u", HintKind.Unknown, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        Check("moderate shops: the nth shop needs n * 200, a skipped-for-gold shop still counts",
            M(Green(chain, 399)) == "a,s1,p,s2,y,u,end" && M(Green(chain, 599)) == "a,s1,p,s2,y,u,end" &&
            M(Green(chain, 600)) == "a,s1,p,s2,y,s3,end");
        Check("moderate shops: the route is unchanged with a single shop on a lone way",
            M(Green(oneShop, 100)) == M(Green(oneShop, 400)) && M(Green(oneShop, 100)) == M(Green(oneShop, 100, visited: false)));
        // Two shops on one way, but the only such way meets two elites with no rest site between.
        HintGraph twoShopsDanger = new(
        [
            N("a", HintKind.Other, "A", "s"), N("A", HintKind.Shop, "e1"), N("e1", HintKind.Elite, "e2"),
            N("e2", HintKind.Elite, "B"), N("B", HintKind.Shop, "end"), N("s", HintKind.Shop, "end"), N("end", HintKind.Boss),
        ], ["a"]);
        Check("two shops: at 500 gold or more a safe way through 2 shops; at 499 the single-shop rules",
            PathHints.TwoShopGold == 500 &&
            Shop(Run(null, graph: twoShops(true), gold: 500)) == "a,f1,A,u,B" &&
            Shop(Run(null, graph: twoShops(true), gold: 499)) == "a,f1,A" &&
            Shop(Run(null, graph: oneShop, gold: 600)) == "a,f1,A,u,e1,e2,e3,e4,B" &&
            Run(null, graph: twoShops(true), gold: 500).Words.EndsWith(
                "[gold]Gold[/gold] route: 2 shops in 5 steps for 500 gold, 0 elites (rest sites: 0), safe"));
        Check("two shops: no 2 shops on one way, or only a dangerous one, falls back to one shop",
            Shop(Run(null, graph: shops, gold: 600)) == "a,q,s1" &&
            Shop(Run(null, graph: twoShopsDanger, gold: 600)) == "a,s");
        Check("last shop: act 3 under 200 gold, a safe way to the shop with none after it",
            Shop(Run(null, graph: twoShops(true), gold: 150)) == "a,f1,A,u,B" &&
            Shop(Run(null, graph: twoShops(true), gold: 0)) == "a,f1,A,u,B" &&
            Run(null, graph: twoShops(true), gold: 150).Words.EndsWith(
                "[gold]Gold[/gold] route: last shop in 5 steps for 150 gold, 0 elites (rest sites: 0), safe") &&
            Run("u", graph: twoShops(true), gold: 150).Words.EndsWith("[gold]Gold[/gold] route: shop next for 150 gold"));
        Check("last shop: not before act 3, and not when the only way is dangerous",
            Shop(Run(null, act: 2, graph: twoShops(true), gold: 150)) == "" &&
            Shop(Run("A", graph: twoShopsDanger, gold: 150)) == "");
        // The most-elites (red) route has two elites with no rest between, so the shop ways follow the green route.
        HintGraph OffRoute(int extra) => new(
        [
            N("a", HintKind.Other, "e1", "e2"), N("e2", HintKind.Elite, "f"), N("f", HintKind.Fight, "s1"),
            N("s1", HintKind.Shop, "b"), N("e1", HintKind.Elite, "q"), N("q", HintKind.Unknown, "f2"),
            N("f2", HintKind.Fight, extra == 0 ? "s2" : "p", "e3"), N("p", HintKind.Fight, "s2"),
            N("s2", HintKind.Shop, "b"), N("e3", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("shop: the ways follow the green route; red is the dangerous double elite",
            R(Run(null, graph: OffRoute(0))) == "a,e1,q,f2,e3,b" && M(Run(null, graph: OffRoute(0))) == "a,e2,f,s1,b" &&
            Shop(Run(null, graph: OffRoute(0), gold: 400)) == "a,e2,f,s1" &&
            Shop(Run(null, graph: OffRoute(1), gold: 400)) == "a,e2,f,s1");
        // The nearer shop is off the green route, the farther one (a step later) is on it.
        HintGraph greenShop = new(
        [
            N("a", HintKind.Other, "p", "q"), N("p", HintKind.Fight, "s1"), N("s1", HintKind.Shop, "b"),
            N("q", HintKind.Elite, "f"), N("f", HintKind.Fight, "s2"), N("s2", HintKind.Shop, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("shop: a shop one step later that keeps to the green route beats the nearest",
            Shop(Run(null, graph: greenShop, gold: 400)) == "a,q,f,s2");
        // Two elites in a row before the shop on one map, a rest site between them on the other.
        HintGraph twoElites = new(
        [
            N("a", HintKind.Other, "e1"), N("e1", HintKind.Elite, "e2"), N("e2", HintKind.Elite, "s"),
            N("s", HintKind.Shop, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        HintGraph restBetween = new(
        [
            N("a", HintKind.Other, "e1"), N("e1", HintKind.Elite, "r"), N("r", HintKind.Rest, "e2"),
            N("e2", HintKind.Elite, "s"), N("s", HintKind.Shop, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("shop: a dangerous way is the last choice, but when it is the only way to a shop it is still shown",
            Shop(Run("a", graph: twoElites, gold: 400)) == "a,e1,e2,s" && Shop(Run("a", graph: restBetween, gold: 400)) == "a,e1,r,e2,s" &&
            Shop(Run("e1", graph: twoElites, gold: 400)) == "e1,e2,s" && Shop(Run("e1", hp: 30, graph: twoElites, gold: 400)) == "e1,e2,s" &&
            Shop(Run("a", hp: 30, graph: restBetween, gold: 400)) == "a,e1,r,e2,s" && Shop(Run("a", hp: 45, graph: restBetween, gold: 400)) == "a,e1,r,e2,s");
        Check("shop: the gold route counts its elites and rest sites; two elites with no rest between is risky",
            Run("a", graph: twoElites, gold: 400) is { ShopElites: 2, ShopRests: 0, ShopRisky: true } &&
            Run("a", graph: restBetween, gold: 400) is { ShopElites: 2, ShopRests: 1, ShopRisky: false } &&
            Run("a", graph: restBetween, gold: 400).Words.EndsWith("2 elites (rest sites: 1), safe") &&
            Run("a", graph: twoElites, gold: 400).Words.EndsWith("2 elites (rest sites: 0), risky"));
        // Near shop only through two elites; a safe shop one floor farther than the slack allows, and a shop on the last floors.
        HintGraph farSafe = new(
        [
            N("a", HintKind.Other, "e1", "f1"), N("e1", HintKind.Elite, "e2"), N("e2", HintKind.Elite, "s1"),
            N("s1", HintKind.Shop, "b"), N("f1", HintKind.Fight, "f2"), N("f2", HintKind.Fight, "f3"),
            N("f3", HintKind.Fight, "s2"), N("s2", HintKind.Shop, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        HintGraph lateShop = new(
        [
            N("a", HintKind.Other, "f1"), N("f1", HintKind.Fight, "f2"), N("f2", HintKind.Fight, "f3"),
            N("f3", HintKind.Fight, "f4"), N("f4", HintKind.Fight, "s"), N("s", HintKind.Shop, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("shop: a safe shop farther on beats a dangerous near one; a shop only on the last floors is shown",
            Shop(Run("a", graph: farSafe, gold: 261)) == "a,f1,f2,f3,s2" &&
            Shop(Run("a", graph: lateShop, gold: 261)) == "a,f1,f2,f3,f4,s" && Shop(Run("a", act: 2, graph: lateShop, gold: 199)) == "");
        Check("route: from the start the most elites, ties go to more rest sites",
            Run(null).MostElites == 2 && R(Run(null)) == "s,r,e1,m,e2,b");
        Check("route: from a node it starts at that node and goes on to the boss",
            R(Run("r")) == "r,e1,m,e2,b" && Run("r").MostElites == 2 && M(Run("e0")) == "e0,m,e2,b" &&
            Run("e0").MostElites == 1);
        Check("route: the current node's own elite isn't counted", Run("e2").MostElites == 0 && M(Run("e2")) == "e2,b");
        Check("route: a current node outside the map falls back to the start points",
            R(Run("zzz")) == "s,r,e1,m,e2,b");
        HintGraph fork = new(
        [
            N("a", HintKind.Other, "x", "y", "z"), N("x", HintKind.Elite, "b"), N("y", HintKind.Elite, "b"),
            N("z", HintKind.Elite, "e", "r"), N("e", HintKind.Elite, "b"), N("r", HintKind.Rest, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("route: more elites beats one elite", R(Run(null, graph: fork)) == "a,z,e,b" && Run(null, graph: fork).MostElites == 2);
        HintGraph tie = new(
        [
            N("a", HintKind.Other, "x", "y"), N("x", HintKind.Elite, "b"), N("y", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("route: a full tie goes to the first in order", M(Run(null, graph: tie)) == "a,x,b");
        HintGraph starts = new(
        [
            N("p", HintKind.Elite, "b"), N("q", HintKind.Elite, "e"), N("e", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["p", "q"]);
        Check("route: the best of several start nodes", R(Run(null, graph: starts)) == "q,e,b");

        Check("moderate: the most elites that are not dangerous, from the start, with its elites and rest sites",
            M(Run(null, hp: 30)) == "s,r,o,m,e2,b" && Run(null, hp: 30).ModerateElites == 1 &&
            Run(null, hp: 30).ModerateRests == 1);
        Check("moderate: always shown, at any health",
            M(Run(null, hp: 45)) == "s,r,o,m,e2,b" && M(Run(null)) == "s,r,o,m,e2,b" &&
            Run(null).Words.EndsWith("[green]Green[/green] route: 1 elites (rest sites: 1), safe"));
        Check("moderate: from a node it starts at that node", M(Run("r", hp: 30)) == "r,o,m,e2,b");
        Check("moderate: one way on still shows", M(Run("m")) == "m,e2,b" && Run("m").Words.Contains("[green]Green[/green] route: 1 elites"));
        Check("moderate: no line when no elite is ahead", Run("e2").Words == PathHints.NoElites);
        // After a fight at 57% HP: up through an enemy to the boss, or right to a fire first.
        HintGraph fire = new(
        [
            N("a", HintKind.Fight, "q", "f"), N("q", HintKind.Other, "m"), N("m", HintKind.Fight, "r2"),
            N("f", HintKind.Rest, "o"), N("o", HintKind.Other, "r2"), N("r2", HintKind.Rest, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        HintResult pivot = Run("a", hp: 30, graph: fire);
        Check("moderate: with no elite ahead, more rest sites then fewer fights",
            M(pivot) == "a,f,o,r2,b" && pivot.ModerateRests == 2 && pivot.Words == PathHints.NoElites);
        HintGraph rests = new(
        [
            N("a", HintKind.Other, "x", "y"), N("x", HintKind.Fight, "b"), N("y", HintKind.Fight, "r"),
            N("r", HintKind.Rest, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("moderate: equal elites go to more rest sites", M(Run(null, hp: 30, graph: rests)) == "a,y,r,b");
        // The same elite and rest site either way: the first found is green, the sooner rest is red.
        HintGraph order = new(
        [
            N("a", HintKind.Other, "f1", "r2"), N("f1", HintKind.Fight, "r1"), N("r1", HintKind.Rest, "c"),
            N("r2", HintKind.Rest, "f2"), N("f2", HintKind.Fight, "c"), N("c", HintKind.Other, "e", "o"),
            N("e", HintKind.Elite, "b"), N("o", HintKind.Other, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("order: equal elites, rest sites and fights: green the first found, red the sooner rest",
            M(Run(null, hp: 30, graph: order)) == "a,f1,r1,c,e,b" && R(Run(null, hp: 30, graph: order)) == "a,r2,f2,c,e,b");
        // One elite and one rest site either way: an elite on the left, an enemy on the right.
        HintGraph eliteOrEnemy = new(
        [
            N("a", HintKind.Other, "e", "f"), N("e", HintKind.Elite, "r1"), N("f", HintKind.Fight, "r2"),
            N("r1", HintKind.Rest, "b"), N("r2", HintKind.Rest, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("danger (b): at low health green avoids an elite with no rest before it; otherwise it takes it",
            M(Run(null, hp: 30, graph: eliteOrEnemy)) == "a,f,r2,b" && M(Run("a", hp: 5, graph: eliteOrEnemy)) == "a,f,r2,b" &&
            M(Run(null, graph: eliteOrEnemy)) == "a,e,r1,b" && Run(null, hp: 30, graph: eliteOrEnemy).Route.Count == 4 &&
            R(Run(null, hp: 30, graph: eliteOrEnemy)) == "a,e,r1,b");
        // Two elites with no rest between on the left (the most), one elite then a fire on the right.
        HintGraph greedy = new(
        [
            N("a", HintKind.Other, "g1", "h1"), N("g1", HintKind.Elite, "g2"), N("g2", HintKind.Elite, "b"),
            N("h1", HintKind.Fight, "h2"), N("h2", HintKind.Rest, "h3"), N("h3", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("danger (a): green gives up an elite to rest between, red keeps the greedy route",
            R(Run(null, graph: greedy)) == "a,g1,g2,b" && Run(null, graph: greedy).MostElites == 2 &&
            M(Run(null, graph: greedy)) == "a,h1,h2,h3,b" && Run(null, graph: greedy).ModerateElites == 1);
        // Every route is dangerous: the fewest dangerous elites, whatever the elite count.
        HintGraph allBad = new(
        [
            N("a", HintKind.Other, "x1", "y1"), N("x1", HintKind.Elite, "x2"), N("x2", HintKind.Elite, "x3"),
            N("x3", HintKind.Elite, "b"), N("y1", HintKind.Elite, "y2"), N("y2", HintKind.Elite, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("danger (c): all routes dangerous falls back to the fewest dangerous stretches",
            R(Run(null, graph: allBad)) == "a,x1,x2,x3,b" && M(Run(null, graph: allBad)) == "a,y1,y2,b" &&
            Run(null, graph: allBad).ModerateElites == 2);
        Check("danger (c): a single dangerous route is still shown", M(Run(null, graph: twoStuck)) == "a,e1,e2,b");
        Check("same (d): identical routes draw only green",
            Run(null, graph: tie).Route.Count == 0 && M(Run(null, graph: tie)) == "a,x,b" &&
            Run(null, graph: twoStuck).Route.Count == 0 && R(Run("e2")) == "" &&
            R(Run(null, graph: eliteOrEnemy)) == "");
        // Two mystery rooms against one enemy.
        HintGraph mystery = new(
        [
            N("a", HintKind.Other, "u1", "f"), N("u1", HintKind.Unknown, "u2"), N("u2", HintKind.Unknown, "b"),
            N("f", HintKind.Fight, "o"), N("o", HintKind.Other, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        HintResult Odds(double odds) => PathHints.Compute(3, 0, 30, 100, Plain, None, Multi, mystery, "a", odds);
        Check("mystery: 1 in 10, then 2 in 10, is less than a fight", M(Odds(0.1)) == "a,u1,u2,b");
        Check("mystery: the run's own odds are used", M(Odds(0.6)) == "a,f,o,b");
        Check("mystery: odds below zero mean never a fight", M(Odds(-1)) == "a,u1,u2,b");
        Check("mystery: the default is the game's base odds", M(Run("a", hp: 30, graph: mystery)) == "a,u1,u2,b");

        HintGraph forked = new(
        [
            N("a", HintKind.Other, "x", "r"), N("x", HintKind.Elite, "y", "r2"), N("y", HintKind.Elite, "b"),
            N("r", HintKind.Rest, "b"), N("r2", HintKind.Rest, "b"), N("b", HintKind.Boss),
        ], ["a"]);
        Check("forks: each step on the elite route with a rest site as the other way on",
            R(Run("a", graph: forked)) == "a,x,y,b" && Run("a", graph: forked).RestForks == 2 &&
            Run("x", graph: forked).RestForks == 1 && Run("y", graph: forked).RestForks == 0 &&
            Run("a", graph: forked).Words.Contains("Forks to a rest site on the red route: 2"));

        // Outlines: only an elite some path reaches with no rest site before it, in the colour of the health band.
        static HintGraph Line(params HintNode[] n) => new(n, [n[0].Id]);
        string Outlined(HintResult r) => string.Join(" ", r.Elites.Where(e => e.Tint != HintTint.None)
            .OrderBy(e => e.Id).Select(e => $"{e.Id}:{e.Tint}"));
        HintGraph single = Line(N("a", HintKind.Other, "e"), N("e", HintKind.Elite, "b"), N("b", HintKind.Boss));
        string One(int hp, int asc) => Outlined(Run(null, hp: hp, asc: asc, graph: single));
        Check("bounds: 39/100 is red, 40 is yellow (below 40% is low)", One(39, 0) == "e:Red" && One(40, 0) == "e:Yellow");
        Check("bounds: 49/100 is yellow, 50 is none before Ascension 8", One(49, 7) == "e:Yellow" && One(50, 7) == "");
        Check("bounds: from Ascension 8, 59 is yellow and 60 none; 7 and 8 differ at 55",
            One(59, 8) == "e:Yellow" && One(60, 8) == "" && One(55, 7) == "" && One(55, 8) == "e:Yellow");
        Check("bounds: full health outlines nothing", One(100, 8) == "");
        HintGraph restAll = Line(N("a", HintKind.Other, "r1", "r2"), N("r1", HintKind.Rest, "e"), N("r2", HintKind.Rest, "e"),
            N("e", HintKind.Elite, "b"), N("b", HintKind.Boss));
        Check("outline: a rest site on every path first is none", Outlined(Run(null, hp: 10, graph: restAll)) == "" &&
            Run(null, hp: 10, graph: restAll).Elites.Single().RestBefore && !Run(null, hp: 10, graph: restAll).Elites.Single().RestFree);
        HintGraph mixed = Line(N("a", HintKind.Other, "r", "x"), N("r", HintKind.Rest, "e"), N("x", HintKind.Fight, "e"),
            N("e", HintKind.Elite, "b"), N("b", HintKind.Boss));
        Check("outline: one path with a rest first and one without keeps the band colour",
            Outlined(Run(null, hp: 10, graph: mixed)) == "e:Red" && Outlined(Run(null, hp: 45, graph: mixed)) == "e:Yellow");
        HintGraph noRestBetween = Line(N("a", HintKind.Other, "e1"), N("e1", HintKind.Elite, "e2"), N("e2", HintKind.Elite, "b"),
            N("b", HintKind.Boss));
        Check("outline: two elites with no rest between are both outlined",
            Outlined(Run(null, hp: 10, graph: noRestBetween)) == "e1:Red e2:Red");
        HintGraph afterRest = Line(N("a", HintKind.Other, "e1"), N("e1", HintKind.Elite, "r"), N("r", HintKind.Rest, "e2"),
            N("e2", HintKind.Elite, "b"), N("b", HintKind.Boss));
        Check("outline: an elite after a rest that follows an outlined one is none",
            Outlined(Run(null, hp: 10, graph: afterRest)) == "e1:Red");
        Check("outline: standing on the rest site, the elite after it has no rest before it from there, so it is outlined",
            Outlined(Run("r", hp: 10, graph: afterRest)) == "e2:Red");

        // The act 2 map of a real run (a Probe/ fixture), from the act start, before and after this change.
        HintGraph real = RealMap();
        HintResult Real(int hp, int gold = 0) => PathHints.Compute(2, 0, hp, 100, Plain, None, Multi, real, null, gold: gold);
        string oldLow = "6,3:Yellow 6,6:Red 9,1:Yellow 9,3:Yellow 11,0:Yellow 11,6:Yellow 12,2:Yellow 12,4:Yellow";
        Console.WriteLine($"info before, 30/100: {oldLow}");
        Console.WriteLine($"info after,  30/100: {Outlined(Real(30))}");
        Console.WriteLine($"info before, 45/100: 6,6:Yellow");
        Console.WriteLine($"info after,  45/100: {Outlined(Real(45))}");
        Console.WriteLine($"info before, 100/100: (none)");
        Console.WriteLine($"info after,  100/100: {Outlined(Real(100))}");
        Check("real map: Low HP outlines exactly the elites with a rest-free path", Outlined(Real(30)) == "11,0:Red 12,2:Red 12,4:Red 6,6:Red 9,1:Red 9,3:Red");
        Check("real map: Risky HP outlines the same ones in yellow (not 6,3 or 11,6, which have a rest site first on every path)", Outlined(Real(45)) == "11,0:Yellow 12,2:Yellow 12,4:Yellow 6,6:Yellow 9,1:Yellow 9,3:Yellow");
        Check("real map: Fine HP outlines none", Outlined(Real(100)) == "");
        Check("real map: the tip's rest count still counts every elite with a rest on some path",
            Real(30).Elites.Count == 8 && Real(30).Elites.Count(e => e.RestBefore) == 7 &&
            Real(30).Words.Contains("7 of 8 elites ahead have a rest site before them"));
        string Way(IReadOnlyList<string> r) => string.Join(">", r);
        // Values the code gave before this change, worked out by running the unchanged code on the fixture.
        const string OldRoute = "1,3>2,2>3,2>4,3>5,3>6,3>7,2>8,2>9,3>10,2>11,2>12,2>13,2>14,3";
        const string OldModerate = "1,4>2,4>3,4>4,3>5,4>6,4>7,4>8,4>9,3>10,2>11,2>12,2>13,2>14,3";
        const string Routes = "\n[red]Red[/red] route: 3 elites, the most (rest sites: 3), risky\nForks to a rest site on the red route: 0\n[green]Green[/green] route: 2 elites (rest sites: 4), safe";
        string Gold(int g) => g == 0 ? "" : $"\n[gold]Gold[/gold] route: shop in 3 steps for {g} gold, 0 elites (rest sites: 0), safe";
        string OldWords(int hp, int g) => (hp == 30 ? "HP 30/100: low for an elite\nNo card that hits all enemies\n7 of 8 elites ahead have a rest site before them"
            : hp == 45 ? "HP 45/100: risky for an elite\nNo card that hits all enemies\n7 of 8 elites ahead have a rest site before them"
            : "No card that hits all enemies") + Routes + Gold(g);
        bool same = true;
        foreach (int hp in new[] { 30, 45, 100 })
            foreach (int gold in new[] { 0, 250, 600 })
            {
                HintResult r = Real(hp, gold);
                same &= Way(r.Route) == OldRoute && Way(r.ModerateRoute) == OldModerate && r.Words == OldWords(hp, gold) &&
                        Way(r.ShopRoute) == (gold == 0 ? "" : "1,4>2,4>3,4");
            }
        Check("real map: Words and the red, green and shop routes are what they were, at 3 healths and 3 gold amounts", same);

        // Winged Boots: the game lets the player travel to the whole next row, not only the current node's children; hints start from that set.
        {
            HintGraph one = new([N("s", HintKind.Other, "a"), N("a", HintKind.Elite), N("b", HintKind.Elite), N("c", HintKind.Fight)], ["s"]);
            HintResult kids = PathHints.Compute(3, 0, 100, 100, Plain, None, Multi, one, "s");
            HintResult free = PathHints.Compute(3, 0, 100, 100, Plain, None, Multi, one, "s", travelable: ["a", "b", "c"]);
            Check("Winged Boots: one connected path plus free travel gives several options, so no sole-option screen, and every flown-to node is judged",
                Ids(kids) == "a" && Ids(free) == "a,b" && PickMarks.SoleOption(1) && !PickMarks.SoleOption(3));
        }

        Console.WriteLine(ok ? "Path hints self-test passed." : "Path hints self-test FAILED.");
        return ok ? 0 : 1;
    }
}
