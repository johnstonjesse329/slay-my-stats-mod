using System;
using System.Collections.Generic;
using System.IO;
using MegaCrit.Sts2.Core.Models;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// Loads the vocabulary the network was trained on (the host's v0.114 export) from a file and refuses any other one: ids are looked up by
/// NAME in that file, never re-exported against the running game (a new export would renumber nothing, but a different file would).
/// The file is not shipped yet; the caller passes its path.
/// </summary>
public static class VocabLoader
{
    /// <summary>VOCAB_HASH (header word) of the vocabulary the shipped checkpoints were trained on.</summary>
    public const uint TrainedVocabHash = 0x82D83FD5;

    public sealed class Loaded
    {
        public VocabSet Vocab = null!;

        /// <summary>CATALOG_HASH header word; 0 when no catalog path was given (frames then differ from the host's in that word).</summary>
        public int CatalogHash;

        public Templates Templates = new Templates();
    }

    /// <summary>Reads vocab.json (and optionally catalog.json, for its hash only) and checks the vocabulary hash. Throws InvalidDataException on a different vocabulary.</summary>
    public static Loaded Load(string vocabPath, string? catalogPath = null, uint expectedVocabHash = TrainedVocabHash)
    {
        if (!SlayMyStats.SlayMyStatsCode.ModFiles.Exists(vocabPath))
        {
            throw new FileNotFoundException("vocabulary not found", vocabPath);
        }
        BotNetManifest.Current.RequireFile("vocab", vocabPath);
        if (catalogPath != null)
        {
            BotNetManifest.Current.RequireFile("catalog", catalogPath);
        }
        var l = new Loaded { Vocab = VocabSet.FromJson(CanonicalJson.ParseFile(vocabPath)) };
        uint got = unchecked((uint)l.Vocab.Hash);
        if (got != expectedVocabHash)
        {
            throw new InvalidDataException($"vocabulary {vocabPath} hashes to 0x{got:X8}, the network was trained on 0x{expectedVocabHash:X8}");
        }
        if (catalogPath != null)
        {
            l.CatalogHash = CanonicalJson.Hash(CanonicalJson.ParseFile(catalogPath));
        }
        return l;
    }

    public static ObsEncoder NewEncoder(Loaded l) => new ObsEncoder(l.Vocab, l.Templates) { CatalogHash = l.CatalogHash };

    /// <summary>The vocab category of each game model category (host VocabExport.ModelCategories).</summary>
    private static readonly (string Vocab, string Game)[] ModelCategories =
    {
        ("card", "CARD"), ("relic", "RELIC"), ("potion", "POTION"), ("power", "POWER"), ("monster", "MONSTER"),
        ("encounter", "ENCOUNTER"), ("event", "EVENT"), ("enchantment", "ENCHANTMENT"), ("affliction", "AFFLICTION"),
        ("orb", "ORB"), ("act", "ACT"), ("character", "CHARACTER"), ("modifier", "MODIFIER"), ("card_pool", "CARD_POOL"),
        ("relic_pool", "RELIC_POOL"), ("potion_pool", "POTION_POOL"),
    };

    /// <summary>
    /// Names of the RUNNING game (every non-mock ModelDb model, every enum of the vocabulary's enum categories) that the vocabulary lacks:
    /// they would encode as UNK. Localisation-derived categories (var_name, event_option_key, event_page, rest_option ...) are not counted here.
    /// </summary>
    public static List<string> MissingNames(VocabSet v)
    {
        var missing = new List<string>();
        foreach (AbstractModel m in ModelDb.All)
        {
            if (VocabExport.IsMock(m))
            {
                continue;
            }
            foreach ((string vc, string gc) in ModelCategories)
            {
                if (m.Id.Category != gc)
                {
                    continue;
                }
                if (!v.Has(vc) || !v[vc].Index.ContainsKey(m.Id.Entry))
                {
                    missing.Add(vc + ":" + m.Id.Entry);
                }
            }
        }
        foreach ((string name, System.Type type) in VocabExport.EnumCategories)
        {
            string cat = "enum:" + name;
            foreach (string n in System.Enum.GetNames(type))
            {
                if (!v.Has(cat) || !v[cat].Index.ContainsKey(n))
                {
                    missing.Add(cat + ":" + n);
                }
            }
        }
        return missing;
    }
}
