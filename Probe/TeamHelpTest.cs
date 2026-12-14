using System.IO.Compression;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// "teamhelp": what a player gave the others, read from small made-up logs with known totals (<see cref="EventLog.TeamHelpFor"/>).
/// "teamhelp &lt;file.json.gz&gt;": prints each seat's totals for a real log of the shape {v, log, truncated}, to compare with the
/// site's party_numbers.
/// </summary>
public static class TeamHelpTest
{
    private static JsonObject O(params (string, JsonNode?)[] pairs)
    {
        JsonObject o = [];
        foreach (var (k, v) in pairs) o[k] = v;
        return o;
    }

    private static void Fight(int seats, Action body, bool finish = true, int attempt = 1)
    {
        EventLog.BeginFight(retry: attempt > 1);
        EventLog.Add("fight0", O(("damageSlots", seats), ("support", 1)));
        body();
        if (finish) EventLog.Add("fight1");
    }

    private static void Act(int id, int source) => EventLog.Add("action0", O(("id", id), ("kind", "card"), ("sourceSlot", source)));

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, TeamHelp? got, TeamHelp? want)
        {
            bool pass = got == want;
            Console.WriteLine(pass ? $"ok   {what}" : $"FAIL {what}\n       got:  {got}\n       want: {want}");
            ok &= pass;
        }
        // (damage enabled, block, energy, draws, cards created)

        EventLog.Reset();
        Fight(3, () =>
        {
            Act(1, 0);
            EventLog.Add("blk", O(("targetSlot", 1), ("n", 5), ("action", 1)));                       // owner 0 -> 5 to seat 1
            EventLog.Add("blk", O(("targetSlot", 1), ("n", 7), ("sourceSlot", 2), ("action", 1)));    // explicit source 2 beats owner 0
            EventLog.Add("blk", O(("targetSlot", 0), ("n", 9), ("sourceSlot", 0), ("action", 1)));    // self: nobody
            EventLog.Add("blk", O(("targetSlot", 1), ("n", 4), ("action", 99)));                      // unknown action: nobody
            EventLog.Add("blk", O(("targetSlot", 1), ("n", 4), ("sourceSlot", 9)));                   // seat out of range, no action: nobody
            EventLog.Add("energy+", O(("targetSlot", 2), ("n", 2), ("action", 1)));
            EventLog.Add("energy+", O(("targetSlot", 0), ("n", 3), ("action", 1)));                   // self
            EventLog.Add("draw1", O(("targetSlot", 1), ("hand", false), ("action", 1)));
            EventLog.Add("draw1", O(("targetSlot", 1), ("hand", true), ("action", 1)));               // the hand's own draw: not help
            EventLog.Add("gen", O(("card", "CARD.SHIV"), ("sourceSlot", 0), ("targetSlot", 2)));
            EventLog.Add("gen", O(("card", "CARD.DAZED"), ("sourceSlot", 0), ("targetSlot", 2)));     // junk
            EventLog.Add("gen", O(("card", "CARD.SHIV"), ("sourceSlot", 0), ("targetSlot", 0)));      // self
        });
        Func<string, bool> junk = id => id == "CARD.DAZED";
        Check("seat 0 gave", EventLog.TeamHelpFor(0, junk), new TeamHelp(0, 5, 2, 1, 1));
        Check("seat 2 gave (an explicit source seat beats the action's first seat)", EventLog.TeamHelpFor(2, junk), new TeamHelp(0, 7, 0, 0, 0));
        Check("seat 1 gave nothing", EventLog.TeamHelpFor(1, junk), new TeamHelp(0, 0, 0, 0, 0));

        // An abandoned attempt then its replay: the replay counts once.
        EventLog.Reset();
        Fight(2, () => { Act(1, 0); EventLog.Add("blk", O(("targetSlot", 1), ("n", 10), ("action", 1))); }, finish: false);
        Fight(2, () => { Act(1, 0); EventLog.Add("blk", O(("targetSlot", 1), ("n", 6), ("action", 1))); }, attempt: 2);
        Check("abandoned then replayed counts once", EventLog.TeamHelpFor(0), new TeamHelp(0, 6, 0, 0, 0));

        // Action IDs restart with a new fight: the second fight's id 1 belongs to seat 1.
        EventLog.Reset();
        Fight(2, () => { Act(1, 0); EventLog.Add("blk", O(("targetSlot", 1), ("n", 3), ("action", 1))); });
        Fight(2, () => { Act(1, 1); EventLog.Add("blk", O(("targetSlot", 0), ("n", 8), ("action", 1))); });
        Check("action ids restart per fight (seat 0)", EventLog.TeamHelpFor(0), new TeamHelp(0, 3, 0, 0, 0));
        Check("action ids restart per fight (seat 1)", EventLog.TeamHelpFor(1), new TeamHelp(0, 8, 0, 0, 0));

        // The fight in progress is left out.
        Fight(2, () => { Act(1, 0); EventLog.Add("blk", O(("targetSlot", 1), ("n", 100), ("action", 1))); }, finish: false);
        Check("unfinished last fight excluded", EventLog.TeamHelpFor(0), new TeamHelp(0, 3, 0, 0, 0));

        // Solo: nobody to give to.
        EventLog.Reset();
        Fight(1, () => { Act(1, 0); EventLog.Add("blk", O(("targetSlot", 0), ("n", 5), ("action", 1))); EventLog.Add("gen", O(("card", "CARD.SHIV"), ("sourceSlot", 0), ("targetSlot", 0))); });
        Check("solo gives nothing", EventLog.TeamHelpFor(0), new TeamHelp(0, 0, 0, 0, 0));

        // Damage enabled: the calc just before the resolution, one seat behind its modifiers, credited when the hit arrives.
        EventLog.Reset();
        void Case(int damageId, string card, JsonArray? modifiers, int hpLost = 12)
        {
            EventLog.Add("damageCalc", O(("action", 1), ("sourceSlot", 0), ("targetId", 5), ("card", card), ("before", 6), ("after", 10), ("modifiers", modifiers)));
            EventLog.Add("damageResolved", O(("action", 1), ("sourceSlot", 0), ("targetId", 5), ("originalTargetId", 5), ("card", card),
                ("damageId", damageId), ("blocked", 2), ("intendedHpLoss", 8), ("hpLost", hpLost)));
            EventLog.Add("hit", O(("enemy", true), ("damageId", damageId), ("sourceSlot", 0)));
        }
        Fight(3, () =>
        {
            Act(1, 0);
            Case(1, "CARD.A", new JsonArray(O(("model", "POWER.VULNERABLE"), ("sourceSlot", 2))));                                     // credited: 12 - (8-4) = 8 to seat 2
            Case(2, "CARD.B", new JsonArray(O(("sourceSlot", 2)), O(("sourceSlot", 1))));                                              // mixed modifiers: nobody
            Case(3, "CARD.C", new JsonArray(O(("sourceSlot", 0))));                                                                    // own modifier: nobody
            // no hit event for damage id 4: never credited
            EventLog.Add("damageCalc", O(("action", 1), ("sourceSlot", 0), ("targetId", 5), ("card", "CARD.D"), ("before", 6), ("after", 10), ("modifiers", new JsonArray(O(("sourceSlot", 1))))));
            EventLog.Add("damageResolved", O(("action", 1), ("sourceSlot", 0), ("targetId", 5), ("originalTargetId", 5), ("card", "CARD.D"),
                ("damageId", 4), ("blocked", 2), ("intendedHpLoss", 8), ("hpLost", 12)));
        });
        Check("damage enabled: credited, mixed and own and unhit credit nobody", EventLog.TeamHelpFor(2), new TeamHelp(8, 0, 0, 0, 0));
        Check("damage enabled: the dealer gets none", EventLog.TeamHelpFor(0), new TeamHelp(0, 0, 0, 0, 0));

        EventLog.Reset();
        Console.WriteLine(ok ? "team help OK" : "team help WRONG");
        return ok ? 0 : 1;
    }

    /// <summary>Per-seat totals for a real log file, as the site's party_numbers sums them.</summary>
    public static int Show(string file, string? junkFile = null)
    {
        using GZipStream zip = new(File.OpenRead(file), CompressionMode.Decompress);
        JsonObject run = JsonNode.Parse(zip)!.AsObject();
        EventLog.Reset();
        EventLog.Restore(run);
        HashSet<string> junk = junkFile == null ? [] : File.ReadAllLines(junkFile).Where(l => l.Length > 0).ToHashSet();
        TeamHelp[]? all = EventLog.TeamHelpAll(junk.Contains);
        if (all == null) { Console.WriteLine("no reading (log incomplete)"); return 1; }
        Console.WriteLine("seat  dmgEnabled  block  energy  draws  cardsCreated");
        for (int i = 0; i < all.Length; i++)
            Console.WriteLine($"{i,4}  {all[i].DamageEnabled,10}  {all[i].Block,5}  {all[i].Energy,6}  {all[i].Draws,5}  {all[i].CardsCreated,12}");
        return 0;
    }
}
