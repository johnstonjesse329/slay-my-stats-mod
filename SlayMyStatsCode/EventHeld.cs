namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// A value worked out once and held until the epoch moves, for code that runs every frame. Whoever owns the epoch
/// bumps it on every event that can change the value. There is no delegate here on purpose: the caller works the value
/// out itself, so the hot path gate still sees what it calls.
/// </summary>
public sealed class EventHeld<T>
{
    private T? _value;
    private long _epoch = -1;

    public bool TryGet(long epoch, out T value)
    {
        value = _value!;
        return _epoch == epoch;
    }

    public T Set(long epoch, T value)
    {
        _epoch = epoch;
        _value = value;
        return value;
    }
}
