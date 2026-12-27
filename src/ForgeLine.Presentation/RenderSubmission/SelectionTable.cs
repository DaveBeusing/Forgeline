namespace ForgeLine.Presentation.RenderSubmission;

/// <summary>
/// What one selection has looked up. Workers read it at the same time, only the render thread adds to it, and never
/// while workers read. The next selection begins with everything that this one has used, so workers find it at once.
/// </summary>
internal sealed class SelectionTable<TKey, TValue>(IEqualityComparer<TKey>? comparer = null) where TKey : notnull
{
    private readonly Dictionary<TKey, int> _lookup = new(comparer);
    private List<TKey> _keys = [], _before = [];
    private readonly List<TValue> _values = [];
    // Several workers may set the same mark. They all write the same value.
    private bool[] _used = [];

    /// <summary>Forgets all values. Returns the keys that were used, which the caller looks up again.</summary>
    internal IReadOnlyList<TKey> Restart()
    {
        int kept = 0;
        for (int i = 0; i < _keys.Count; i++) if (_used[i]) _keys[kept++] = _keys[i];
        _keys.RemoveRange(kept, _keys.Count - kept);
        (_before, _keys) = (_keys, _before);
        _keys.Clear(); _lookup.Clear(); _values.Clear();
        Array.Clear(_used);
        return _before;
    }

    internal bool TryGet(TKey key, out TValue value)
    {
        if (!_lookup.TryGetValue(key, out int index)) { value = default!; return false; }
        _used[index] = true;
        value = _values[index];
        return true;
    }

    internal bool Contains(TKey key) => _lookup.ContainsKey(key);

    internal TValue Add(TKey key, TValue value)
    {
        if (_keys.Count == _used.Length) Array.Resize(ref _used, Math.Max(64, _used.Length * 2));
        _lookup.Add(key, _keys.Count);
        _keys.Add(key); _values.Add(value);
        return value;
    }

    internal void Clear() { _lookup.Clear(); _keys.Clear(); _before.Clear(); _values.Clear(); Array.Clear(_used); }
}
