namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// A found object (a screen's node) kept for as long as it is still usable, for code that runs every frame. As in
/// <see cref="EventHeld{T}"/>, the caller does the finding, so the hot path gate sees what it calls. A search that
/// found nothing is not kept: it is made again on the next ask.
/// </summary>
public sealed class RefHeld<T> where T : class
{
    private T? _value;

    public bool TryGet(Predicate<T> usable, out T value)
    {
        value = _value!;
        return _value != null && usable(_value);
    }

    public T? Set(T? value) => _value = value;

    /// <summary>Forget it: what it was found from has changed.</summary>
    public void Clear() => _value = null;
}
