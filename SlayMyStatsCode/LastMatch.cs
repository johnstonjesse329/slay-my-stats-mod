namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The last item of a list that matches, asked from the end and stopping there, without allocating: LINQ's
/// LastOrDefault for code that runs every frame.</summary>
public static class LastMatch
{
    public static T? Of<T>(List<T> items, Func<T, bool> matches) where T : class
    {
        for (int i = items.Count - 1; i >= 0; i--)
            if (matches(items[i])) return items[i];
        return null;
    }
}
