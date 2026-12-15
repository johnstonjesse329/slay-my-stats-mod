using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.Probe;

/// <summary>The bot's vocabulary loader: accepts the trained vocabulary (hash 0x82D83FD5), refuses any other hash, and reports how many
/// names of the running game (models and enums) it lacks.</summary>
public static class BotNetVocabTest
{
    public static int SelfTest(string vocabPath, string? catalogPath)
    {
        VocabLoader.Loaded l = VocabLoader.Load(vocabPath, catalogPath);
        Console.WriteLine($"vocab ok: hash 0x{unchecked((uint)l.Vocab.Hash):X8}, game_version {l.Vocab.GameVersion}, categories {l.Vocab.Categories.Count()}, catalog hash 0x{unchecked((uint)l.CatalogHash):X8}");
        try
        {
            VocabLoader.Load(vocabPath, catalogPath, 0xDEADBEEF);
            Console.WriteLine("FAIL: a wrong expected hash was accepted");
            return 1;
        }
        catch (InvalidDataException e)
        {
            Console.WriteLine("wrong hash refused: " + e.Message);
        }

        List<(string Category, string Name)> missing = VocabAudit.Missing(l.Vocab, out bool text);
        Console.WriteLine($"BOT VOCAB MISSING count={missing.Count} (models and enums{(text ? " and text categories" : "; text categories need the running game, not checked")}; not enumerated: {string.Join(",", VocabAudit.NotEnumerated)})");
        foreach ((string c, string n) in missing) Console.WriteLine($"BOT VOCAB MISSING {c}/{n}");

        return 0;
    }
}
