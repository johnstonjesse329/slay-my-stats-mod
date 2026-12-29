using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One card on offer when the player asked for help: its id, how far it is upgraded and the colour the
/// suggestions gave it ("green", "yellow", "red"), null when they said nothing about it.</summary>
public sealed record HelpOption(string Id, int Upgrade, string? Mark);

/// <summary>The bot's pick as it was shown, for a help entry's "bot": its action identity, the first 12 hex of the network's manifest hash and open-to-shown milliseconds.</summary>
public sealed record BotShown(string Kind, string Id, int Slot, string Net, double Ms);

/// <summary>Whose call was SHOWN on a screen: <paramref name="Src"/> "bot" or "ours", and <paramref name="Pick"/>, the index into the entry's options (-1 = Skip).
/// <paramref name="Bot"/> is set for a bot pick. Recorded as "call": { src, pick } with no bars; the other side's call goes under "ours".
/// <paramref name="OursPick"/> is our own pick on a screen whose own call is not a Suggestion (the shop's best-valued card), kept under "ours".</summary>
public sealed record ShownCall(string Src, int Pick, BotShown? Bot = null, int? OursPick = null);

/// <summary>
/// What the suggestions said on each card, shop and grid screen, and each time the player asked for help on the map,
/// sent with the run as "help". A card, shop or grid entry is made when the screen opens, whether or not the player
/// clicks the question mark, and nothing is drawn for it; a map entry is made only by a click. Turning the suggestions
/// off or hovering makes none.
///
/// Every entry carries "clicks": how many times the player opened the suggestion with the question mark on that screen (0 when
/// never; a click that puts the words away is not counted), and "asked": clicks above 0 (kept for readers that predate "clicks").
/// A click on the same screen (same kind, floor and exact options) adds to the entry and makes no second one. A missing "asked" reads as true (older mods). The call (the options' marks, "skip" and
/// "call") is fixed when the screen opens and never rebuilt. When a click works the suggestions out again, its marks,
/// pick, bars and path are compared with the stored ones; if they differ the stored ones stay, the click's go in
/// "askedDiffers": { marks: [mark or null per option], pick, bars, path }, and an error is logged. When judging fails
/// at open (an exception, no deck, no data) the entry is still made, with the options and "error": the exception type
/// or a short reason.
///
/// A card entry (kind "card" for a card reward, "shop", "grid" for a choose-cards screen) is
/// { kind, floor, options: [id or { id, upgrade, mark }], skip, taken: [id] }. "skip" is there only on a reward
/// when a 3-bar Skip was the suggestion. "call" is there on a reward when a suggestion showed (one card or Skip,
/// with 1 to 3 confidence bars): { model: when the pick model file was built (epoch seconds), pick: index into
/// options (-1 = Skip), bars: 1 to 3, conf: the confidence behind the bars, take: the model's take chance per option,
/// skip: its skip chance, margin: how far skip had to beat the best card for a 1-2 bar Skip, path: what chose the suggestion
/// ("model", "owner-rule" when a card with a relic pairing led, "barred-fallback" when the model's choice was barred and the
/// next one stands), model_pick and model_bars: the model's own call before any barring or relic-pairing rule, barred: [[index, reason code]] for
/// each barred offered card ("copies", "unfed", "too-late", "barely-fed", "unplayable", "never", "owned-power", "no-costly", "unmet-job", "starved"),
/// rule: "size-skip", "late-bar" or "owner-rule" when one produced the final call, trigger: "relic-pair.&lt;relic id&gt;" or
/// "barred.&lt;reason code&gt;" for the rule that triggered a path other than the model's }, numbers to 3 decimals, kept so the confidence tiers can be tuned later.
/// A grid or shop entry has no "call" but, made at screen open when the pick model is loaded, "values": { model: the model file's build time, need: how many
/// cards the screen takes, take: the model's take chance per option, bars: 0 to 2 per option (<see cref="PickMarks.GridValues"/>, the shop's <see cref="PickMarks.ShopValues"/>; "need" is the cards kept there) }, the two arrays
/// index-aligned with "options". It is fixed at open and never compared or rewritten by a click. "taken" is the card taken (["SKIP"] on a reward when none was), or every
/// offered card the deck gained on a shop or grid screen (maybe none). The game says nothing about what was taken,
/// so it is worked out from the deck: each entry keeps how many of every offered card the deck held when it was
/// made ("_had"), and the next screen of cards asked about, or the next map node entered, compares that with the
/// deck then. A reward that gained nothing is only called skipped once the player has moved on, and only when it
/// was the last reward asked about on its floor: an earlier one may have been rerolled away, so it gets no
/// "taken". An entry not yet worked out is sent without "taken". "_had" is kept in the checkpoint and never sent.
///
/// A map entry is { kind: "map", floor, act, options: [[row, col]], elites, safe, shop, warned: [[row, col, tint]],
/// hp, maxHp, band, eliteChecks: [[row, col, restFree, restAny, tint]], taken }: the nodes the player could move to,
/// the first step of the aggressive route with the most elites
/// (left out when it is the same as the moderate one), of the moderate route ("safe", kept under that key so what is
/// sent stays the same; it was the fewest-fights route) and of the way to the nearest shop (each left out when there is none), the elites worth
/// a warning, the health the warnings were made at with its band ("fine", "risky" or "low"), one check per elite the
/// player could reach, outlined or not (restFree: some path gets to it with no rest site first, which is what outlines
/// it; restAny: some path has a rest site first; tint: "none", "yellow" or "red"), and the node moved to. "taken" is
/// filled by a move to one of the "options" only (the act's opening point is not one).
///
/// One entry per kind, floor and exact list of offered cards (asking again on the same cards adds nothing, a
/// reroll or a shop purchase changes the list and so adds one); one map entry per floor and act. At most
/// <see cref="MaxEntries"/> in a run. Every entry carries "build" (<see cref="AdviceIdentity.Build"/>, a fingerprint of the advice code) and "commit" (<see cref="BuildCommit.Value"/>, the git commit the mod was built from, for looking up the code; never used to match) beside "rules": the advice file the suggestions were read from
/// (<see cref="Advice.Rules"/>: <c>advice.&lt;hash&gt;.json</c> for a downloaded one, <c>built-in.&lt;rev&gt;</c>); it
/// is no part of what makes an entry the same as another. A card, grid or shop entry also carries "pick1" (true when the screen takes one card, where the rules draw no white outlines with no suggestion;). A long run logs about 25 reward screens, a few shops (one entry
/// each on opening, one more for each purchase a click is made after), grids and about 50 maps, so <see cref="MaxEntries"/>
/// is 400. No Godot or game code, so the probe can link it.
/// </summary>
public static class HelpLog
{
    public const int MaxEntries = 400;
    public const int MaxOptions = 12;
    private const string Had = "_had";

    private static readonly List<JsonObject> Entries = [];

    public static void Reset() => Entries.Clear();

    /// <summary>The entries as they are sent (no "_had"), or null when there are none.</summary>
    public static JsonArray? Take() => Strip(Entries);

    /// <summary>A saved copy of <paramref name="help"/> made fit to send, or null when it holds nothing.</summary>
    public static JsonArray? ForUpload(JsonArray? help) => help == null ? null : Strip(help.OfType<JsonObject>());

    /// <summary>The entries as the checkpoint keeps them, "_had" included, or null when there are none.</summary>
    public static JsonArray? Snapshot()
    {
        if (Entries.Count == 0) return null;
        JsonArray all = [];
        foreach (JsonObject e in Entries) all.Add(e.DeepClone());
        return all;
    }

    internal static void Restore(JsonArray? help)
    {
        if (help == null) return;
        foreach (JsonObject e in help.OfType<JsonObject>())
            if (Entries.Count < MaxEntries) Entries.Add((JsonObject)e.DeepClone());
    }

    private static JsonArray? Strip(IEnumerable<JsonObject> entries)
    {
        JsonArray all = [];
        foreach (JsonObject e in entries)
        {
            JsonObject copy = (JsonObject)e.DeepClone();
            copy.Remove(Had);
            all.Add(copy);
        }
        return all.Count == 0 ? null : all;
    }

    /// <summary>Notes a screen of cards: made at screen open (<paramref name="asked"/> false) or by a click on it
    /// (true, which flips an entry made at open and checks its call against the stored one). Returns false when it
    /// changes nothing (the same cards were noted already on this floor, or the run's entries are full).</summary>
    /// <param name="kind">"card", "shop" or "grid".</param>
    /// <param name="skip">Skipping was the suggestion; kept for "card" only.</param>
    /// <param name="deckCount">How many of a card the deck holds now.</param>
    /// <param name="call">The suggestion that showed, recorded as "call"; kept for "card" only.</param>
    /// <param name="party">How many players are in the run (1 solo), recorded as "party"; no suggestion changes with it.</param>
    /// <param name="asked">The player clicked the question mark; false for the entry made at screen open.</param>
    /// <param name="error">Why judging failed at open (an exception type or short reason); the entry then has no marks or call.</param>
    /// <param name="onDiffer">Called with a message when a click's call differs from the stored one.</param>
    /// <param name="pickOne">Whether the screen takes one card (the rules draw no white outlines there with no suggestion),
    /// recorded as "pick1"; null leaves it out (the probe's made-up entries).</param>
    /// <param name="values">The model's per-card values on a grid, recorded as "values" (kept for "grid" only; never "call").</param>
    public static bool Card(string kind, int floor, IReadOnlyList<HelpOption> options, bool skip,
        Func<string, int> deckCount, bool asked, Suggestion? call = null, int party = 1, string? error = null,
        Action<string>? onDiffer = null, bool? pickOne = null, GridCall? values = null, ShownCall? shownCall = null)
    {
        List<HelpOption> shown = options.Take(MaxOptions).ToList();
        string key = string.Join("|", shown.Select(o => o.Id));
        JsonObject? same = Entries.FirstOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor && Key(e) == key);
        if (same != null) return asked && Click(same, kind, shown, call, onDiffer, shownCall);
        if (Entries.Count >= MaxEntries) return false;
        Resolve(deckCount);

        JsonArray list = [];
        JsonObject had = [];
        foreach (HelpOption o in shown)
        {
            if (o.Upgrade <= 0 && o.Mark == null)
            {
                list.Add(o.Id);
            }
            else
            {
                JsonObject one = new() { ["id"] = o.Id };
                if (o.Upgrade > 0) one["upgrade"] = o.Upgrade;
                if (o.Mark != null) one["mark"] = o.Mark;
                list.Add(one);
            }
            had[o.Id] = deckCount(o.Id);
        }
        JsonObject entry = new() { ["kind"] = kind, ["floor"] = floor, ["options"] = list, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value, ["party"] = party, ["asked"] = asked, ["clicks"] = asked ? 1 : 0 };
        if (pickOne is { } one1) entry["pick1"] = one1;
        if (error != null) entry["error"] = Clean(error);
        if (skip && kind == "card") entry["skip"] = true;
        if (kind is "card" or "shop" or "grid" && shownCall != null)
        {
            // New style: "call" is the SHOWN call (src + pick, no bars). Ours goes under "ours" when the bot's was shown, else it is the call.
            JsonObject oursNode = call != null ? OursCall(call, shown.Count, bars: false)
                : shownCall.OursPick is { } oursPick ? new JsonObject { ["pick"] = oursPick } : [];
            JsonObject callNode = shownCall.Src == "ours" ? oursNode : [];
            callNode["src"] = shownCall.Src;
            callNode["pick"] = shownCall.Pick;
            entry["call"] = callNode;
            if (shownCall.Src == "bot" && shownCall.Bot is { } bot)
            {
                entry["bot"] = BotNode(bot);
                if (call != null || oursNode.Count > 0) entry["ours"] = oursNode;
            }
        }
        else if (call != null && kind == "card")
        {
            entry["call"] = OursCall(call, shown.Count, bars: true);
        }
        if (values != null && kind is "grid" or "shop")
        {
            static double R(double v) => Math.Round(v, 3);
            entry["values"] = new JsonObject
            {
                ["model"] = values.ModelBuilt, ["need"] = values.Need,
                ["take"] = new JsonArray(values.Take.Take(shown.Count).Select(t => (JsonNode)R(t)).ToArray()),
                ["bars"] = new JsonArray(values.Bars.Take(shown.Count).Select(b => (JsonNode)b).ToArray()),
            };
        }
        // A shop entry's "taken" is every purchase made there (ShopBought: cards, relics, potions, the removal), not a deck diff.
        if (kind != "shop") entry[Had] = had;
        Entries.Add(entry);
        return true;
    }

    private static double R3(double v) => Math.Round(v, 3);

    private static JsonObject BotNode(BotShown bot) => new()
        { ["kind"] = bot.Kind, ["id"] = Clean(bot.Id), ["slot"] = bot.Slot, ["net"] = Clean(bot.Net), ["ms"] = Math.Round(bot.Ms) };

    /// <summary>Our own call's fields, as they always were (<paramref name="bars"/> false leaves out "bars" and "model_bars": new entries carry none).</summary>
    private static JsonObject OursCall(Suggestion call, int count, bool bars)
    {
        JsonObject node = new() { ["model"] = call.ModelBuilt, ["pick"] = call.Card };
        if (bars) node["bars"] = call.Bars;
        node["conf"] = R3(call.Confidence);
        node["take"] = new JsonArray(call.Take.Take(count).Select(t => (JsonNode)R3(t)).ToArray());
        node["skip"] = R3(call.Skip);
        node["path"] = call.Path;
        node["model_pick"] = call.ModelCard ?? call.Card;
        if (bars) node["model_bars"] = call.ModelBars ?? call.Bars;
        node["barred"] = new JsonArray((call.BarredWhy ?? []).Select(b => (JsonNode)new JsonArray(b.Index, b.Why)).ToArray());
        if (call.SkipMargin > 0) node["margin"] = R3(call.SkipMargin);
        if (call.Rule != null) node["rule"] = call.Rule;
        if (call.Trigger != null) node["trigger"] = call.Trigger;
        return node;
    }

    /// <summary>The characters a site-safe string may hold; anything else becomes "_" and it is cut to 80.</summary>
    private static string Clean(string text)
    {
        string safe = new(text.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' ? c : '_').ToArray());
        return safe.Length > 80 ? safe[..80] : safe;
    }

    private static JsonNode? CallKeys(JsonObject? call) => call == null ? null : call["src"] != null
        ? new JsonObject { ["pick"] = call["pick"]?.DeepClone(), ["src"] = call["src"]?.DeepClone() }
        : new JsonObject { ["pick"] = call["pick"]?.DeepClone(), ["bars"] = call["bars"]?.DeepClone(), ["path"] = call["path"]?.DeepClone() };

    /// <summary>The one place an entry becomes "asked": one more click on the question mark. An entry from an older mod has no count and starts from what
    /// its writing proves: a "map" entry was made by a press (1); a "map_pick" one was marked asked when the screen opened, with no press (0); any other
    /// that was asked counts as one click. "asked" is true exactly when "clicks" is above 0; it stays in the entry for readers that predate "clicks".
    /// Always returns true (the entry changed).</summary>
    private static bool CountClick(JsonObject entry)
    {
        int clicks = entry["clicks"] is JsonValue c && c.TryGetValue(out int n) ? n : (string?)entry["kind"] switch
        {
            "map" => 1,
            "map_pick" => 0,
            _ => entry["asked"] is JsonValue a && a.TryGetValue(out bool was) && was ? 1 : 0,
        };
        entry["clicks"] = clicks + 1;
        entry["asked"] = true;
        return true;
    }

    /// <summary>A click on a screen already noted: flips "asked" and compares the click's marks and call with the
    /// stored ones. Returns whether the entry changed.</summary>
    private static bool Click(JsonObject entry, string kind, List<HelpOption> shown, Suggestion? call, Action<string>? onDiffer, ShownCall? shownCall = null)
    {
        // Every click on the question mark is counted, so a repeat changes the entry too.
        bool changed = CountClick(entry);
        JsonArray storedMarks = new((entry["options"] as JsonArray ?? []).Select(o => (JsonNode?)(o is JsonObject one ? one["mark"]?.DeepClone() : null)).ToArray());
        JsonArray clickMarks = new(shown.Select(o => o.Mark == null ? null : (JsonNode)o.Mark).ToArray());
        JsonObject? clickCall = kind is not ("card" or "shop" or "grid") ? null : shownCall != null ? new JsonObject { ["pick"] = shownCall.Pick, ["src"] = shownCall.Src }
            : call != null ? new JsonObject { ["pick"] = call.Card, ["bars"] = call.Bars, ["path"] = call.Path } : null;
        string stored = $"{storedMarks.ToJsonString()}{CallKeys(entry["call"] as JsonObject)?.ToJsonString()}";
        string clicked = $"{clickMarks.ToJsonString()}{clickCall?.ToJsonString()}";
        if (stored != clicked && entry["askedDiffers"] == null)
        {
            JsonObject differs = new() { ["marks"] = clickMarks };
            if (clickCall != null) foreach (var (k, n) in clickCall) differs[k] = n?.DeepClone();
            entry["askedDiffers"] = differs;
            onDiffer?.Invoke($"the {kind} call stored at screen open (floor {(int?)entry["floor"]}) {stored} differs from the click's {clicked}");
            changed = true;
        }
        return changed;
    }

    /// <summary>Notes a Neow or Ancient relic screen: made when the screen opens (<paramref name="asked"/> false), flipped to
    /// asked by a click on the question mark. "suggestion" is the relic id the bot would take, or null with the reason "unknown"
    /// (then "missing" lists the encounter or relic ids the table lacks); "belowCut" is true when the top weight is under the threshold; "taken" is filled by <see cref="AncientTaken"/> from the option the game confirmed, never from the suggestion.
    /// Returns whether the log changed.</summary>
    /// <param name="encounter">The Ancient's id, like "NEOW".</param>
    /// <param name="options">The offered relic ids, in the order offered.</param>
    /// <param name="suggestion">The relic id suggested; null for none.</param>
    /// <param name="reason">Why there is none: "unknown".</param>
    /// <param name="weight">The top option's softmax weight (0 when a relic is unknown).</param>
    public static bool Ancient(int floor, string encounter, IReadOnlyList<string> options, string? suggestion, string? reason,
        double weight, bool asked, bool belowCut = false, IReadOnlyList<string>? missing = null, IReadOnlyList<double>? weights = null,
        ShownCall? shownCall = null)
    {
        // The site rejects a whole run for any string outside [A-Za-z0-9_.-]{0,80}: ids are cleaned on the way in (and the same way on lookup).
        encounter = Clean(encounter);
        suggestion = suggestion == null ? null : Clean(suggestion);
        missing = missing?.Select(Clean).ToList();
        List<string> shown = options.Take(MaxOptions).Select(Clean).ToList();
        string key = string.Join("|", shown);
        JsonObject? same = Entries.FirstOrDefault(e => (string?)e["kind"] == "ancient" && (int?)e["floor"] == floor &&
            (string?)e["encounter"] == encounter && Key(e) == key);
        if (same != null)
        {
            return asked && CountClick(same);
        }
        if (Entries.Count >= MaxEntries) return false;
        JsonObject entry = new()
        {
            ["kind"] = "ancient", ["floor"] = floor, ["encounter"] = encounter,
            ["options"] = new JsonArray(shown.Select(o => (JsonNode)o).ToArray()),
            ["asked"] = asked, ["clicks"] = asked ? 1 : 0, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value,
        };
        // Our table's call: the fields the entry always had, minus the bars (a bot pick of ours was never a sure call).
        JsonObject oursNode = new() { ["suggestion"] = suggestion, ["weight"] = Math.Round(weight, 3) };
        if (suggestion == null && reason != null) oursNode["reason"] = reason;
        if (belowCut) oursNode["belowCut"] = true;
        if (missing is { Count: > 0 }) oursNode["missing"] = new JsonArray(missing.Select(o => (JsonNode)o).ToArray());
        if (weights is { Count: > 0 }) oursNode["weights"] = new JsonArray(weights.Take(MaxOptions).Select(w => (JsonNode)Math.Round(w, 3)).ToArray());
        if (shownCall == null)
        {
            entry["suggestion"] = suggestion;
            entry["weight"] = Math.Round(weight, 3);
            entry["bars"] = AncientPick.Bars;
            entry["source"] = "bot";
            foreach (string k in new[] { "reason", "belowCut", "missing", "weights" })
                if (oursNode[k] is { } n) entry[k] = n.DeepClone();
        }
        else if (shownCall.Src == "bot" && shownCall.Bot is { } bot)
        {
            entry["call"] = new JsonObject { ["src"] = "bot", ["pick"] = shownCall.Pick };
            entry["suggestion"] = Clean(bot.Id);
            entry["bot"] = BotNode(bot);
            entry["ours"] = oursNode;
        }
        else
        {
            entry["call"] = new JsonObject { ["src"] = shownCall.Src, ["pick"] = shownCall.Pick };
            foreach ((string k, JsonNode? n) in oursNode) entry[k] = n?.DeepClone();
        }
        Entries.Add(entry);
        return true;
    }

    /// <summary>A regular event's screen (a page with options), made when it opens: { kind: "event", floor, encounter: the event's id, options: [option text key or relic id],
    /// call: { src, pick }, bot, ours, asked, taken }. "ours" is kept only when the bot's pick was shown and ours had one (an event has no call of ours today, so none).
    /// Returns whether the log changed.</summary>
    public static bool Event(int floor, string eventId, IReadOnlyList<string> options, ShownCall? shownCall, bool asked)
    {
        if (PickMarks.SoleOption(options.Count)) return false; // no real choice: never an entry (the one shared rule, see PickMarks.SoleOption)
        eventId = Clean(eventId);
        List<string> shown = options.Take(MaxOptions).Select(Clean).ToList();
        string key = string.Join("|", shown);
        JsonObject? same = Entries.FirstOrDefault(e => (string?)e["kind"] == "event" && (int?)e["floor"] == floor &&
            (string?)e["encounter"] == eventId && Key(e) == key);
        if (same != null)
        {
            return asked && CountClick(same);
        }
        if (Entries.Count >= MaxEntries) return false;
        JsonObject entry = new()
        {
            ["kind"] = "event", ["floor"] = floor, ["encounter"] = eventId,
            ["options"] = new JsonArray(shown.Select(o => (JsonNode)o).ToArray()),
            ["asked"] = asked, ["clicks"] = asked ? 1 : 0, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value,
        };
        if (shownCall != null)
        {
            entry["call"] = new JsonObject { ["src"] = shownCall.Src, ["pick"] = shownCall.Pick };
            if (shownCall.Bot is { } bot) entry["bot"] = BotNode(bot);
        }
        Entries.Add(entry);
        return true;
    }

    /// <summary>The player bought something in the shop (a card, relic, potion as its id, or "CARD_REMOVAL"): added to "taken" of the latest shop entry of this floor.
    /// Returns whether an entry took it.</summary>
    public static bool ShopBought(int floor, string id)
    {
        JsonObject? entry = Entries.LastOrDefault(e => (string?)e["kind"] == "shop" && (int?)e["floor"] == floor);
        if (entry == null) return false;
        if (entry["taken"] is not JsonArray taken) entry["taken"] = taken = [];
        taken.Add(Clean(id));
        return true;
    }

    /// <summary>An out-of-combat card selection (upgrade, remove, transform, enchant, choose-a-card, generic deck pick), made when the prompt's screen opens:
    /// { kind: "card_select", floor, select: the prompt's kind, source: the model that asked (when known), options: [card id of each candidate class], call: { src, pick }, bot, ours, asked, taken }.
    /// "pick" is the index into options (-1 = nothing marked: skip or cancel). A second prompt with the same options on the same floor is its own entry once the first has its "taken".
    /// Returns whether the log changed.</summary>
    public static bool CardSelect(int floor, string select, string? source, IReadOnlyList<string> options, ShownCall? shownCall, bool asked)
    {
        if (PickMarks.SoleOption(options.Count)) return false; // no real choice: never an entry (the one shared rule, see PickMarks.SoleOption)
        select = Clean(select);
        List<string> shown = options.Take(MaxOptions).Select(Clean).ToList();
        string key = string.Join("|", shown);
        JsonObject? same = Entries.LastOrDefault(e => (string?)e["kind"] == "card_select" && (int?)e["floor"] == floor && Key(e) == key && e["taken"] == null);
        if (same != null)
        {
            return asked && CountClick(same);
        }
        if (Entries.Count >= MaxEntries) return false;
        JsonObject entry = new()
        {
            ["kind"] = "card_select", ["floor"] = floor, ["select"] = select,
            ["options"] = new JsonArray(shown.Select(o => (JsonNode)o).ToArray()),
            ["asked"] = asked, ["clicks"] = asked ? 1 : 0, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value,
        };
        if (source != null) entry["source"] = Clean(source);
        if (shownCall != null)
        {
            entry["call"] = new JsonObject { ["src"] = shownCall.Src, ["pick"] = shownCall.Pick };
            if (shownCall.Bot is { } bot) entry["bot"] = BotNode(bot);
        }
        Entries.Add(entry);
        return true;
    }

    /// <summary>The selection prompt finished: the card ids the player took (empty when none: skipped or cancelled) become "taken" of the matching entry that has none. Returns whether one did.</summary>
    public static bool CardSelectTaken(int floor, IReadOnlyList<string> options, IReadOnlyList<string> taken)
    {
        string key = string.Join("|", options.Take(MaxOptions).Select(Clean));
        JsonObject? entry = Entries.LastOrDefault(e => (string?)e["kind"] == "card_select" && (int?)e["floor"] == floor && Key(e) == key && e["taken"] == null);
        if (entry == null) return false;
        entry["taken"] = new JsonArray(taken.Select(t => (JsonNode)Clean(t)).ToArray());
        return true;
    }

    /// <summary>The player chose an option of a regular event screen noted for these options: records its text key or relic id as "taken". Returns whether it did.</summary>
    public static bool EventTaken(int floor, string eventId, IReadOnlyList<string> options, string taken) =>
        TakenOn("event", floor, eventId, options, taken);

    /// <summary>The game confirmed an option of the Ancient screen noted for these options: records the relic taken. Only the
    /// matching entry with no answer yet is filled. Returns whether it was.</summary>
    public static bool AncientTaken(int floor, string encounter, IReadOnlyList<string> options, string relic) =>
        TakenOn("ancient", floor, encounter, options, relic);

    private static bool TakenOn(string kind, int floor, string encounter, IReadOnlyList<string> options, string taken)
    {
        encounter = Clean(encounter);
        taken = Clean(taken);
        string key = string.Join("|", options.Take(MaxOptions).Select(Clean));
        JsonObject? entry = Entries.LastOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor &&
            (string?)e["encounter"] == encounter && Key(e) == key);
        if (entry == null || entry["taken"] != null) return false;
        entry["taken"] = taken;
        return true;
    }

    /// <summary>A map, rest, reward or treasure screen (kinds "map_pick", "rest", "reward", "treasure"), made when it opens: { kind, floor, options: [id], asked, call: { src, pick },
    /// bot, ours: { pick } (when the bot's pick was shown and ours had one), taken }. Options are the screen's choices in the bot's order (a map node is "col_row"; a
    /// skip or proceed button is not an option: pick -1 is it). "taken" is what the player chose (an option id, "SKIP" or "PROCEED"), set by <see cref="RoomTaken"/>;
    /// on a multiplayer treasure chest outside Blitz it is the final vote (<see cref="RoomFinal"/>).
    /// The same screen noted again with no choice made in between flips "asked" only; a screen that was left and opened again with the same options is a new entry.
    /// Returns whether the log changed.</summary>
    public static bool Room(string kind, int floor, IReadOnlyList<string> options, ShownCall? shownCall, int? oursPick, bool asked)
    {
        if (PickMarks.SoleOption(options.Count)) return false; // no real choice: never an entry (the one shared rule, see PickMarks.SoleOption)
        List<string> shown = options.Take(MaxOptions).Select(Clean).ToList();
        string key = string.Join("|", shown);
        JsonObject? same = Entries.LastOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor && Key(e) == key && e["taken"] == null);
        if (same != null)
        {
            return asked && CountClick(same);
        }
        // A press never adds a "map_pick" after the floor's move: the map stays up, and pressable, while the travel plays, so it counts on the entry the move closed.
        if (asked && kind == "map_pick" && Entries.LastOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor) is { } moved)
            return CountClick(moved);
        if (Entries.Count >= MaxEntries) return false;
        // A press before the bot answered reached the floor's "map" entry only: the floor's first "map_pick" entry starts from that count.
        int earlier = 0;
        if (kind == "map_pick" && !Entries.Any(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor) &&
            Entries.FirstOrDefault(e => (string?)e["kind"] == "map" && (int?)e["floor"] == floor) is { } map)
            earlier = map["clicks"] is JsonValue had && had.TryGetValue(out int pressed) ? pressed : 1; // no count: it was written by a press
        int clicks = earlier + (asked ? 1 : 0);
        JsonObject entry = new()
        {
            ["kind"] = kind, ["floor"] = floor,
            ["options"] = new JsonArray(shown.Select(o => (JsonNode)o).ToArray()),
            ["asked"] = clicks > 0, ["clicks"] = clicks, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value,
        };
        if (shownCall != null)
        {
            entry["call"] = new JsonObject { ["src"] = shownCall.Src, ["pick"] = shownCall.Pick };
            if (shownCall.Bot is { } bot)
            {
                entry["bot"] = BotNode(bot);
                if (oursPick is { } o) entry["ours"] = new JsonObject { ["pick"] = o };
            }
        }
        Entries.Add(entry);
        return true;
    }

    /// <summary>The player chose on a room screen: the latest entry of this kind and floor with no answer yet gets <paramref name="taken"/>. Returns whether it did.</summary>
    public static bool RoomTaken(string kind, int floor, string taken)
    {
        JsonObject? entry = Entries.LastOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor && e["taken"] == null);
        if (entry == null) return false;
        entry["taken"] = Clean(taken);
        return true;
    }

    /// <summary>The chest is settled: <paramref name="taken"/> (the player's final vote, a relic id or "SKIP") overwrites "taken" of the latest
    /// entry of this kind and floor that offered it (any entry of the kind and floor for "SKIP"). No-op with no such entry. Returns whether it did.</summary>
    public static bool RoomFinal(string kind, int floor, string taken)
    {
        taken = Clean(taken);
        JsonObject? entry = Entries.LastOrDefault(e => (string?)e["kind"] == kind && (int?)e["floor"] == floor &&
            (taken == "SKIP" || (e["options"] is JsonArray options && options.Any(o => o is JsonValue v && v.TryGetValue(out string? id) && id == taken))));
        if (entry == null) return false;
        entry["taken"] = taken;
        return true;
    }

    /// <summary>Notes that help was asked for on the map (one click). A floor of this act that has an entry already gets one more click;
    /// returns false only when the run's entries are full and nothing was counted.</summary>
    /// <param name="options">The nodes the player can move to, as (row, col).</param>
    /// <param name="elites">The first step of the aggressive (most elites) route, or null.</param>
    /// <param name="safe">The first step of the moderate route (stored as "safe"), or null.</param>
    /// <param name="warned">The elites worth a warning, with "red" or "yellow".</param>
    /// <param name="shop">The first step of the yellow way to the nearest shop, or null.</param>
    /// <param name="hp">Health when asked; with <paramref name="maxHp"/> and <paramref name="band"/> and
    /// <paramref name="eliteChecks"/> it is recorded only when given.</param>
    /// <param name="band">"fine", "risky" or "low".</param>
    /// <param name="eliteChecks">One row per reachable elite: row, col, whether a path reaches it with no rest site
    /// first, whether a path has a rest site first, and the tint ("none", "yellow", "red").</param>
    /// <param name="noCallback">The press had no click callback (the bot had not answered for this screen), so it also counts on the floor's open "map_pick" entry,
    /// if there is one (one restored with the run); a floor with none yet takes the count over when its entry is made.</param>
    public static bool Map(int floor, int act, IReadOnlyList<(int Row, int Col)> options, (int Row, int Col)? elites,
        (int Row, int Col)? safe, IReadOnlyList<(int Row, int Col, string Tint)> warned,
        (int Row, int Col)? shop = null, int? hp = null, int? maxHp = null, string? band = null,
        IReadOnlyList<(int Row, int Col, bool RestFree, bool RestAny, string Tint)>? eliteChecks = null, bool noCallback = false)
    {
        bool picked = noCallback && Entries.LastOrDefault(e => (string?)e["kind"] == "map_pick" && (int?)e["floor"] == floor && e["taken"] == null) is { } open &&
            CountClick(open);
        // A map entry exists only because of a click: a second click on the same floor adds to its count, a full log included.
        if (Entries.FirstOrDefault(e => (string?)e["kind"] == "map" && (int?)e["floor"] == floor && (int?)e["act"] == act) is { } same)
            return CountClick(same);
        if (Entries.Count >= MaxEntries) return picked;

        JsonArray next = [];
        foreach (var (row, col) in options) next.Add(new JsonArray(row, col));
        JsonArray warnings = [];
        foreach (var (row, col, tint) in warned) warnings.Add(new JsonArray(row, col, tint));
        JsonObject entry = new() { ["kind"] = "map", ["floor"] = floor, ["act"] = act, ["options"] = next, ["asked"] = true, ["clicks"] = 1, ["rules"] = Advice.Rules, ["build"] = AdviceIdentity.Build, ["commit"] = BuildCommit.Value };
        if (elites is { } e) entry["elites"] = new JsonArray(e.Row, e.Col);
        if (safe is { } s) entry["safe"] = new JsonArray(s.Row, s.Col);
        if (shop is { } p) entry["shop"] = new JsonArray(p.Row, p.Col);
        entry["warned"] = warnings;
        if (hp is { } h) entry["hp"] = h;
        if (maxHp is { } m) entry["maxHp"] = m;
        if (band != null) entry["band"] = band;
        if (eliteChecks != null)
        {
            JsonArray checks = [];
            foreach (var (row, col, free, any, tint) in eliteChecks) checks.Add(new JsonArray(row, col, free, any, tint));
            entry["eliteChecks"] = checks;
        }
        Entries.Add(entry);
        return true;
    }

    /// <summary>The player moved to a node: it is what the latest map entry led to, if that one is of this act, has
    /// no answer yet and the node is one of its options. A node that is not (the act's opening point, which the game
    /// visits before the first real move, when the map was asked about at the start of the act) fills nothing, so the
    /// real move still can. Returns whether it was filled.</summary>
    public static bool Moved(int act, int row, int col)
    {
        JsonObject? last = Entries.LastOrDefault(e => (string?)e["kind"] == "map");
        if (last == null || (int?)last["act"] != act || last["taken"] != null) return false;
        if (last["options"] is JsonArray options &&
            !options.Any(o => o is JsonArray at && (int?)at[0] == row && (int?)at[1] == col)) return false;
        last["taken"] = new JsonArray(row, col);
        return true;
    }

    /// <summary>Works out "taken" for the card entries that have none yet, from the cards the deck gained since
    /// each was made, and drops their "_had". A reward that gained nothing waits for the move.</summary>
    /// <param name="moved">The player entered the next map node, so every screen asked about is behind them.</param>
    public static void Resolve(Func<string, int> deckCount, bool moved = false)
    {
        for (int i = 0; i < Entries.Count; i++)
        {
            JsonObject e = Entries[i];
            // A shop entry has no deck diff: its purchases are added by ShopBought, so once resolved with none it is [] (bought nothing).
            if ((string?)e["kind"] == "shop" && e["taken"] == null) e["taken"] = new JsonArray();
            if (e[Had] is not JsonObject had) continue;
            JsonArray taken = [];
            foreach (var (id, was) in had)
                if (deckCount(id) > (int?)was) taken.Add(id);
            if (taken.Count == 0 && (string?)e["kind"] == "card")
            {
                if (!moved) continue;
                bool last = !Entries.Skip(i + 1).Any(o => (string?)o["kind"] == "card" && (int?)o["floor"] == (int?)e["floor"]);
                if (last) e["taken"] = new JsonArray("SKIP");
            }
            else
            {
                e["taken"] = taken;
            }
            e.Remove(Had);
        }
    }

    private static string Key(JsonObject e) => string.Join("|",
        (e["options"] as JsonArray ?? []).Select(o => o is JsonObject one ? (string?)one["id"] : (string?)o));
}
