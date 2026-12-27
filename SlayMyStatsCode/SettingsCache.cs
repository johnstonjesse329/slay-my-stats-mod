namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The player's <see cref="DisplaySettings"/>, held so that asking for them costs nothing: hover tips and per-frame
/// handlers ask. <see cref="Get"/> never reads the file; only <see cref="Refresh"/> does, at the moments the file
/// can have changed. No game types, so the probe tests it.
/// </summary>
public sealed class SettingsCache(Func<DisplaySettings> read)
{
    private readonly object _refreshing = new();
    private DisplaySettings? _held;
    private int _reads;

    /// <summary>How many times the reader has been called.</summary>
    public int Reads => Volatile.Read(ref _reads);

    /// <summary>The settings as of the last refresh; null before the first. Safe from any thread.</summary>
    public DisplaySettings? Get() => Volatile.Read(ref _held);

    /// <summary>Read now and hold the result. One refresh at a time, so an older read never replaces a newer one.
    /// A reader that throws leaves the held value as it was.</summary>
    public void Refresh()
    {
        lock (_refreshing)
        {
            Interlocked.Increment(ref _reads);
            Volatile.Write(ref _held, read());
        }
    }
}
