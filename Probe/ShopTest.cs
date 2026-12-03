using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>The shop's card removal advice (ShopRules), without the game.</summary>
public static class ShopTest
{
    private static ShopCard Strike(bool enchanted = false, bool removable = true) =>
        new("CARD.STRIKE_IRONCLAD", "Strike", false, false, removable, true, false, true, enchanted);
    private static ShopCard Defend() => new("CARD.DEFEND_IRONCLAD", "Defend", false, false, true, false, true, true, false);
    private static ShopCard Curse(string title = "Regret", bool ethereal = false, bool removable = true) =>
        new("CARD.CURSE", title, true, ethereal, removable, false, false, false, false);
    private static ShopCard Plain(string id) => new(id, id, false, false, true, false, false, false, false);

    private static ShopLine? Run(ShopCard[] deck, string[]? relics = null, int cost = 75, int gold = 200, int bought = 0,
        bool block = false) => ShopRules.Advise(new(deck, relics ?? [], cost, gold, bought, block));

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        ShopLine? r = Run([Strike(), Curse()]);
        Check("curse beats Strike", r is { Card: "Regret", Tint: ShopTint.Green } && r.Text == "Remove Regret: a Curse that stays in your deck");
        r = Run([Strike(), Curse(ethereal: true)]);
        Check("Ethereal curse skipped", r?.Text == ShopRules.StrikeLine);
        r = Run([Curse(removable: false)]);
        Check("unremovable curse skipped", r == null);
        r = Run([Strike(), Curse("A"), Curse("B")]);
        Check("first curse in deck order", r?.Card == "A");
        Check("Strike with Strike Dummy -> null", Run([Strike()], relics: ["RELIC.STRIKE_DUMMY"]) == null);
        Check("Strike with Fake Strike Dummy -> null", Run([Strike()], relics: ["RELIC.FAKE_STRIKE_DUMMY"]) == null);
        Check("Strike with Perfected Strike -> null", Run([Strike(), Plain("CARD.PERFECTED_STRIKE")]) == null);
        Check("Strike with Hellraiser -> null", Run([Strike(), Plain("CARD.HELLRAISER")]) == null);
        Check("payoff also blocks the Defend", Run([Strike(), Defend()], relics: ["RELIC.STRIKE_DUMMY"], block: true) == null);
        Check("curse still named with a payoff held", Run([Curse()], relics: ["RELIC.STRIKE_DUMMY"]) is { Card: "Regret" });
        Check("enchanted Strike skipped", Run([Strike(enchanted: true)]) == null);
        Check("unremovable Strike skipped", Run([Strike(removable: false)]) == null);
        r = Run([Strike()]);
        Check("plain Strike is green", r is { Tint: ShopTint.Green } && r.Text == "Remove a Strike: your weakest card");
        r = Run([Strike()], bought: 1);
        Check("1 removal bought stays green", r?.Tint == ShopTint.Green);
        r = Run([Strike()], bought: 2);
        Check("2 removals bought -> yellow line", r is { Tint: ShopTint.Yellow } && r.Text == ShopRules.StrikeCostlyLine);
        Check("curse stays green at 2+ removals", Run([Curse()], bought: 3)?.Tint == ShopTint.Green);
        Check("Defend needs block covered", Run([Defend()]) == null);
        r = Run([Defend()], block: true);
        Check("Defend when block covered", r is { Tint: ShopTint.Green } && r.Text == ShopRules.DefendLine);
        Check("Strike wins over Defend", Run([Defend(), Strike()], block: true)?.Text == ShopRules.StrikeLine);
        r = Run([Strike()], cost: 100, gold: 90);
        Check("10 gold short -> no tint + note", r is { Tint: ShopTint.None } && r.Text.EndsWith("(10 gold short)"));
        Check("25 gold short still told", Run([Strike()], cost: 100, gold: 75) is { Tint: ShopTint.None });
        Check("60 gold short -> null", Run([Strike()], cost: 100, gold: 40) == null);
        Check("exact gold keeps tint", Run([Strike()], cost: 100, gold: 100)?.Tint == ShopTint.Green);

        Console.WriteLine(ok ? "Shop rules self-test passed." : "FAIL");
        return ok ? 0 : 1;
    }
}
