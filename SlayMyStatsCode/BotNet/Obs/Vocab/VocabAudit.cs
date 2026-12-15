// Adapted from spirenet host/SpireHost.Obs/Vocab/VocabExport.cs (CurrentNames) and host/SpireHost.Obs/ObsRuntime.cs (Load). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// Every name of the running game that the loaded vocabulary lacks (each would encode as UNK and make the screen fall back with skipped_unknown_id).
/// Instrumentation only: the upstream host refuses to start on this; the mod just reports it. Models and enums are enumerated offline too; the
/// localisation-derived categories (var_name, event_option_key, event_page, rest_option, card_reward_alt, prompt_key) need the game's loaded text tables.
/// Not enumerated: confirm_key (the host driver's registry) and slot_name (an IL scan of the game), listed in <see cref="NotEnumerated"/>.
/// </summary>
public static class VocabAudit
{
    public static readonly string[] NotEnumerated = { "confirm_key", "slot_name" };

    private static readonly (string Vocab, string Game)[] ModelCategories =
    {
        ("card", "CARD"), ("relic", "RELIC"), ("potion", "POTION"), ("power", "POWER"), ("monster", "MONSTER"),
        ("encounter", "ENCOUNTER"), ("event", "EVENT"), ("enchantment", "ENCHANTMENT"), ("affliction", "AFFLICTION"),
        ("orb", "ORB"), ("act", "ACT"), ("character", "CHARACTER"), ("modifier", "MODIFIER"), ("card_pool", "CARD_POOL"),
        ("relic_pool", "RELIC_POOL"), ("potion_pool", "POTION_POOL"),
    };

    /// <summary>True for a vocabulary category of game models (card, relic, potion, power, monster, encounter, event, enchantment, affliction, orb, act, character,
    /// modifier and the pools). Every other category (enum:*, var_name, prompt_key, event_page, event_option_key, rest_option, card_reward_alt, confirm_key, slot_name,
    /// shop_section) only labels something the game already shows, so an unknown name in it is tolerated.</summary>
    public static bool IsModelCategory(string vocabCategory) => ModelCategories.Any(m => m.Vocab == vocabCategory);

    private static readonly Regex EventOptionKey = new Regex(@"^(\w+)\.pages\.(\w+)\.options\.(\w+)\.title$", RegexOptions.CultureInvariant);
    private static readonly Regex EventPageKey = new Regex(@"^(\w+)\.pages\.(\w+)\.description$", RegexOptions.CultureInvariant);
    private static readonly string[] ExtraEventPageKeys =
    {
        "GENERIC.youAreDead.description", "THE_LANTERN_KEY.pages.DONE.options.RETURN_THE_KEY.description", "TRIAL.trialFormat", "TRIAL.trialResult",
    };
    private static readonly string[] FixedPromptKeys = { "gameplay_ui/CHOOSE_CARD_HEADER", "gameplay_ui/CHOOSE_CARD_UPGRADE_HEADER" };
    private static readonly string[] ShopSections = { "CARD_REMOVAL", "CHARACTER_CARD", "COLORLESS_CARD", "POTION", "RELIC" };

    /// <summary>The names the vocabulary lacks, as (category, name), sorted. <paramref name="textTables"/> is false when the game's text tables are not loaded (the offline probe).</summary>
    public static List<(string Category, string Name)> Missing(VocabSet v, out bool textTables)
    {
        SortedDictionary<string, SortedSet<string>> current = new(StringComparer.Ordinal);
        foreach (AbstractModel m in ModelDb.All)
        {
            if (VocabExport.IsMock(m))
            {
                continue;
            }
            foreach ((string vc, string gc) in ModelCategories)
            {
                if (m.Id.Category == gc)
                {
                    Add(current, vc, m.Id.Entry);
                }
            }
        }
        foreach ((string name, Type type) in VocabExport.EnumCategories)
        {
            foreach (string n in Enum.GetNames(type))
            {
                Add(current, "enum:" + name, n);
            }
        }
        foreach (string s in ShopSections)
        {
            Add(current, "shop_section", s);
        }
        textTables = LocManager.Instance != null && Tables() != null;
        if (textTables)
        {
            TextNames(current);
        }
        List<(string, string)> missing = new();
        foreach (KeyValuePair<string, SortedSet<string>> kv in current)
        {
            if (!v.Has(kv.Key))
            {
                missing.AddRange(kv.Value.Select(n => (kv.Key + " (no such category)", n)));
                continue;
            }
            VocabSet.Category c = v[kv.Key];
            missing.AddRange(kv.Value.Where(n => !c.Index.ContainsKey(n) && !VocabSet.Aliases.ContainsKey((kv.Key, n))).Select(n => (kv.Key, n)));
        }
        return missing;
    }

    private static void Add(SortedDictionary<string, SortedSet<string>> d, string cat, string name)
    {
        if (!d.TryGetValue(cat, out SortedSet<string>? set))
        {
            d[cat] = set = new SortedSet<string>(StringComparer.Ordinal);
        }
        set.Add(name);
    }

    private static IDictionary? Tables() =>
        typeof(LocManager).GetField("_tables", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(LocManager.Instance) as IDictionary;

    private static List<string> TableKeys(string table)
    {
        if (Tables() is not { } t || !t.Contains(table) || t[table] is not { } lt)
        {
            return new List<string>();
        }
        object? keys = lt.GetType().GetProperty("Keys")?.GetValue(lt);
        return (keys as IEnumerable)?.Cast<string>().OrderBy(x => x, StringComparer.Ordinal).ToList() ?? new List<string>();
    }

    private static List<string> PrefixedIds(string table, string prefix, string suffix) =>
        TableKeys(table).Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal))
            .Select(k => k.Substring(prefix.Length, k.Length - prefix.Length - suffix.Length)).ToList();

    private static DynamicVarSet? VarsOf(AbstractModel m) => m switch
    {
        CardModel c => c.DynamicVars,
        RelicModel r => r.DynamicVars,
        PotionModel p => p.DynamicVars,
        PowerModel w => w.DynamicVars,
        EnchantmentModel e => e.DynamicVars,
        EventModel ev => ev.DynamicVars,
        _ => null,
    };

    private static void TextNames(SortedDictionary<string, SortedSet<string>> cats)
    {
        foreach (string cat in new[] { "CARD", "RELIC", "POTION", "POWER", "ENCHANTMENT", "EVENT" })
        {
            foreach (AbstractModel m in ModelDb.All.Where(m => m.Id.Category == cat && !VocabExport.IsMock(m)))
            {
                if (VarsOf(m) is not { } set)
                {
                    continue;
                }
                foreach (string key in set.Keys)
                {
                    if (!LocText.ContextNames.Contains(key))
                    {
                        Add(cats, "var_name", key);
                    }
                }
            }
        }
        Add(cats, "var_name", Templates.PowerAmount);
        foreach (string table in new[] { "events", "ancients", "rest_site_ui", "card_reward_ui", "gameplay_ui" })
        {
            foreach (string key in TableKeys(table))
            {
                if (LocText.Raw(table, key) is { } raw)
                {
                    foreach (string n in LocText.Extract(raw))
                    {
                        Add(cats, "var_name", n);
                    }
                }
            }
        }
        foreach (string table in new[] { "events", "ancients" })
        {
            foreach (string key in TableKeys(table))
            {
                if (EventOptionKey.IsMatch(key))
                {
                    Add(cats, "event_option_key", key.Substring(0, key.Length - ".title".Length));
                }
                else if (EventPageKey.IsMatch(key) && !key.Contains(".options.", StringComparison.Ordinal))
                {
                    Add(cats, "event_page", key);
                }
            }
        }
        Add(cats, "event_option_key", VocabExport.RelicOptionKey);
        Add(cats, "event_option_key", VocabExport.ProceedOptionKey);
        Add(cats, "event_page", "PROCEED.description");
        foreach (string extra in ExtraEventPageKeys)
        {
            Add(cats, "event_page", extra);
        }
        foreach (AbstractModel m in ModelDb.All.Where(m => m.Id.Category == "EVENT" && !VocabExport.IsMock(m)))
        {
            if (m is AncientEventModel)
            {
                Add(cats, "event_page", m.Id.Entry + ".pages.INITIAL.description");
                Add(cats, "event_page", m.Id.Entry + ".pages.DONE.description");
            }
            if (m is AncientEventModel || m.Id.Entry == "THE_ARCHITECT")
            {
                Add(cats, "event_option_key", m.Id.Entry + VocabExport.DialogueSuffix);
            }
        }
        foreach (string id in PrefixedIds("rest_site_ui", "OPTION_", ".name"))
        {
            Add(cats, "rest_option", id);
        }
        foreach (string id in PrefixedIds("card_reward_ui", "OPTION_", ".name"))
        {
            Add(cats, "card_reward_alt", id);
        }
        foreach (string key in TableKeys("card_selection"))
        {
            Add(cats, "prompt_key", "card_selection/" + key);
        }
        foreach (string table in Tables()!.Keys.Cast<string>().OrderBy(x => x, StringComparer.Ordinal))
        {
            foreach (string key in TableKeys(table))
            {
                if (key.EndsWith(".selectionScreenPrompt", StringComparison.Ordinal) || key.EndsWith(".discardSelectionPrompt", StringComparison.Ordinal) || key.EndsWith(".selectionPrompt", StringComparison.Ordinal))
                {
                    Add(cats, "prompt_key", table + "/" + key);
                }
            }
        }
        foreach (string fixedKey in FixedPromptKeys)
        {
            Add(cats, "prompt_key", fixedKey);
        }
    }
}
