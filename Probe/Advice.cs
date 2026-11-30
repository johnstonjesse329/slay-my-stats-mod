using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Card suggestions (PickReasons and SolveLists), without the game.</summary>
public static class Advice
{
    /// <summary>Loads a solves.json as the mod does and prints how many cards each list holds.</summary>
    public static int Lists(string file)
    {
        if (SolveLists.Parse(File.ReadAllBytes(file)) is not { } lists)
        {
            Console.WriteLine($"FAIL {file} isn't a usable solves file");
            return 1;
        }
        Console.WriteLine(string.Join(", ", SolveLists.Gaps.Select(g => $"{g} {lists.Count(g)}")));
        bool ok = SolveLists.Gaps.All(g => lists.Count(g) > 0);
        Console.WriteLine(ok ? "Solves file is usable." : "FAIL a list is empty");
        return ok ? 0 : 1;
    }

    /// <summary>The tip's words for a deck and an offer, against a real solves file and the site's synergy file
    /// (unzipped). Ids are comma separated, "RELIC." ones are relics and a trailing + is an upgraded card; names are
    /// the ids, as there is no game here to ask.</summary>
    public static int Preview(string solvesFile, string synergyFile, string character, string owned, string offered)
    {
        SolveLists? lists = SolveLists.Parse(File.ReadAllBytes(solvesFile));
        JsonObject table = JsonNode.Parse(File.ReadAllText(synergyFile))!.AsObject();
        SynergyItem Item(string id) => new(id.TrimEnd('+'), id[(id.IndexOf('.') + 1)..],
            Relic: id.StartsWith("RELIC.", StringComparison.Ordinal), Upgraded: id.EndsWith('+'));
        List<SynergyItem> have = owned.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Item).ToList();
        List<string> deck = have.Where(i => !i.Relic).Select(i => i.Id).ToList();
        Console.WriteLine(PickReasons.Words(offered.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Item)
            .Select(card => new CardReasons(card.Name,
                PickReasons.With(Synergy.Of(table, character, card, have, PickReasons.NotALink)),
                lists?.Solved(character, card.Id, deck) ?? []))));
        return 0;
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        SolveLists lists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":1,"damage":["INFLAME","PROWESS"],"block":["PROWESS","PLATE"],"energy":["PYRE"],
             "draw":["TRANCE"],"stars":["GENESIS"]}
            """))!;
        string Solved(string card, string who = "IRONCLAD", params string[] deck) =>
            string.Join(",", lists.Solved(who, card, deck));
        Check("solves: a listed card solves the gap an empty deck has", Solved("INFLAME") == "damage");
        Check("solves: one card can solve two gaps", Solved("PROWESS") == "damage,block");
        Check("solves: a deck that has a card from the list has no gap",
            Solved("PROWESS", "IRONCLAD", "INFLAME") == "block" && Solved("INFLAME", "IRONCLAD", "INFLAME") == "");
        Check("solves: a card on no list solves nothing", Solved("STRIKE") == "");
        Check("solves: Stars are only the Regent's",
            Solved("GENESIS") == "" && Solved("GENESIS", "REGENT") == "stars" &&
            Solved("GENESIS", "CHARACTER.REGENT") == "stars" && Solved("GENESIS", "REGENT", "GENESIS") == "");
        Check("solves: rubbish, another version or a missing list gives null",
            SolveLists.Parse(Encoding.UTF8.GetBytes("nope")) == null && SolveLists.Parse(null) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes("""{"v":2}""")) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes("""{"v":1,"damage":[]}""")) == null);

        JsonObject links = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"INFLAME":[["power:Strength"],[]],"WHIRL":[["zero-cost"],["power:Strength"]],
                          "BLEED":[["HP loss"],[]],"RUPTURE":[["power:Strength"],["HP loss","zero-cost"]]},
                        "relics":{"VAJRA":[["power:Strength"],[]]}}}
            """)!.AsObject();
        SynergyItem Card(string id) => new(id, id.ToLowerInvariant());
        IReadOnlyList<string> With(string id, IReadOnlySet<string>? leaveOut, params SynergyItem[] owned) =>
            PickReasons.With(Synergy.Of(links, "IRONCLAD", Card(id), owned, leaveOut));
        SynergyItem vajra = new("VAJRA", "vajra", Relic: true);
        Check("links: what feeds the card first, then what it feeds, each name once",
            string.Join(",", With("RUPTURE", null, Card("WHIRL"), Card("BLEED"), Card("BLEED"))) == "bleed,whirl");
        Check("links: relics count",
            string.Join(",", With("WHIRL", null, vajra, Card("INFLAME"))) == "vajra,inflame");
        Check("links: a key left out makes no link",
            string.Join(",", With("RUPTURE", PickReasons.NotALink, Card("WHIRL"))) == "whirl" &&
            With("RUPTURE", new HashSet<string> { "power:Strength", "zero-cost" }, Card("WHIRL")).Count == 0);
        Check("links: no connection gives no names", With("BLEED", null, Card("INFLAME")).Count == 0);

        string Words(params CardReasons[] cards) => PickReasons.Words(cards);
        Check("words: nothing to say",
            Words(new CardReasons("A", [], []), new CardReasons("B", [], [])) == PickReasons.Nothing);
        Check("words: a card with no reason gets no line, and the most reasons come first",
            Words(new CardReasons("A", [], []), new CardReasons("B", ["x"], []), new CardReasons("C", ["x", "y"], ["damage"])) ==
            "[gold]C[/gold]: synergizes with x, y; solves a damage scaling issue\n[gold]B[/gold]: synergizes with x");
        Check("words: three names, then how many more",
            Words(new CardReasons("A", ["w", "x", "y", "z"], [])) == "[gold]A[/gold]: synergizes with w, x, y +1");
        Check("words: every gap has its line",
            Words(new CardReasons("A", [], ["damage", "block", "energy", "draw", "stars"])) ==
            "[gold]A[/gold]: solves a damage scaling issue; solves a Block scaling issue; solves an energy issue; " +
            "solves a card draw issue; solves a Stars issue");
        Check("words: cards with as many reasons keep the order they were offered in",
            Words(new CardReasons("A", [], ["draw"]), new CardReasons("B", ["x"], [])) ==
            "[gold]A[/gold]: solves a card draw issue\n[gold]B[/gold]: synergizes with x");

        Console.WriteLine(ok ? "Advice self-test passed." : "Advice self-test FAILED.");
        return ok ? 0 : 1;
    }
}
