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

        List<string> missing = VocabLoader.MissingNames(l.Vocab);
        Console.WriteLine($"names of the running game missing from the vocabulary: {missing.Count}");
        foreach (IGrouping<string, string> g in missing.GroupBy(m => m.Split(':')[0]).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {g.Key}: {g.Count()}  {string.Join(", ", g.Take(12).Select(x => x[(x.IndexOf(':') + 1)..]))}");
        }

        return 0;
    }
}
