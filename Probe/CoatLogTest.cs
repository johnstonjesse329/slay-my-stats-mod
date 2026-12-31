using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

/// <summary>What each logged fight removed from its enemies, with Fur Coat setting enemies to 1 HP between fights.</summary>
internal static class CoatLogTest
{
    public static int Run()
    {
        JsonArray log = [];
        int q = 0, fight = -1;
        void Add(string kind, JsonObject args) =>
            log.Add(new JsonObject { ["q"] = ++q, ["f"] = Math.Max(fight, 0), ["t"] = 1, ["k"] = kind, ["a"] = args });
        void Start(string enc) { fight++; Add("fight0", new() { ["enc"] = enc }); }
        void Hp(int id, int delta, int left) =>
            Add("hp", new() { ["c"] = "Enemy", ["targetId"] = id, ["d"] = delta, ["hp"] = left });
        void Hit(int id, int unblocked) => Add("hit", new() { ["t"] = "Enemy", ["targetId"] = id, ["unb"] = unblocked });

        // The coat's drop lands before its fight starts, so inside the one before; two marked rooms in a row.
        Start("A"); Hp(1, -20, 0); Hit(1, 20);
        Hp(2, -231, 1);
        Start("B"); Hp(2, -1, 0); Hit(2, 1);
        Hp(3, -299, 1);
        Start("C"); Hp(3, -1, 0); Hit(3, 1);
        // A real hit that leaves 1 HP still counts.
        Start("D"); Hp(4, -40, 1); Hit(4, 40); Hp(4, -1, 0); Hit(4, 1);
        // A later fight reuses a creature ID: its hit must not claim the coat's drop from the fight before.
        Hp(5, -7, 1);
        Start("E"); Hp(5, -7, 3); Hit(5, 7);

        EventLog.Reset();
        EventLog.Restore(new JsonObject { ["log"] = JsonNode.Parse(log.ToJsonString()) });
        string got = string.Join(" ", EventLog.RemovedByFight().Select(f => $"{f.Encounter}={f.Removed}"));
        bool same = ReferenceEquals(EventLog.RemovedByFight(), EventLog.RemovedByFight());
        EventLog.Reset();
        const string want = "A=20 B=1 C=1 D=41 E=7";
        bool ok = got == want && same;
        Console.WriteLine($"{(ok ? "OK" : "FAIL")} coatlog: {got} (want {want}), unchanged log reread: {!same}");
        // An abandoned run that gained gold on its last floor had won that fight, unless it is Maw Bank's 12.
        bool Died(int gold, string relic) => Ruler.RunFights(new RunRecord
        {
            WasAbandoned = true,
            Players = [new RunPlayer { Id = 1, Relics = [new RunRelic { Id = relic }] }],
            Acts = [[new RunPoint
            {
                Stats = [new PointStats { PlayerId = 1, GoldGained = gold }],
                Rooms = [new RunRoom { ModelId = "ENCOUNTER.X", MonsterIds = ["MONSTER.X"], Turns = 3 }],
            }]],
        }, 0).Single().Died;
        bool gold = Died(12, "RELIC.MAW_BANK") && !Died(13, "RELIC.MAW_BANK") && !Died(12, "RELIC.ANCHOR");
        Console.WriteLine($"{(gold ? "OK" : "FAIL")} abandoned-run gold: Maw Bank's 12 is not a reward");
        return ok && gold ? 0 : 1;
    }
}
