namespace ForgeLine.UI;

public enum LoadGameEntryState : byte
{
    Available = 1,
    Corrupt = 2,
    Incompatible = 3
}

public readonly record struct LoadGameEntry(
    string Id,
    string DisplayName,
    string Path,
    ulong SavedTick,
    LoadGameEntryState State,
    string? Detail = null)
{
    /// <summary>The map of the match. A generated map is found by its manifest.</summary>
    public string? CompositionKey { get; init; }
    public string? ManifestSha256 { get; init; }
    /// <summary>The name of the map for the player, or empty if the save cannot be read.</summary>
    public string Place { get; init; } = string.Empty;
    public DateTime? SavedAt { get; init; }
    /// <summary>What the player had. Older saves do not say it.</summary>
    public ForgeLine.Game.MatchSaveSummary? Situation { get; init; }
    public bool CanLoad =>
        State == LoadGameEntryState.Available;
}

public sealed class LoadGameModel
{
    private int _focusedIndex;
    private readonly LoadGameEntry[] _entries;

    public LoadGameModel(IEnumerable<LoadGameEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries = entries.ToArray();
    }

    public IReadOnlyList<LoadGameEntry> Entries => _entries;

    public bool HasSaves => _entries.Length > 0;

    public LoadGameEntry? ContinueTarget =>
        _entries
            .Where(static entry => entry.CanLoad)
            .OrderByDescending(static entry => entry.SavedTick)
            .Cast<LoadGameEntry?>()
            .FirstOrDefault();

    public bool CanContinue =>
        ContinueTarget.HasValue;

    public int FocusedIndex => _focusedIndex;

    public LoadGameEntry? FocusedEntry =>
        _entries.Length == 0
            ? null
            : _entries[_focusedIndex];

    public int VisibleStartIndex(int visibleCount)
    {
        if (visibleCount <= 0 ||
            _entries.Length <= visibleCount)
        {
            return 0;
        }

        return Math.Clamp(
            _focusedIndex - visibleCount / 2,
            0,
            _entries.Length - visibleCount);
    }

    public LoadGameEntry? FocusVisible(
        int visibleIndex,
        int visibleCount) =>
        Focus(
            VisibleStartIndex(visibleCount) +
            visibleIndex);

    public LoadGameEntry? Focus(int index)
    {
        if ((uint)index >= (uint)_entries.Length)
        {
            return null;
        }

        _focusedIndex = index;
        return FocusedEntry;
    }

    public LoadGameEntry? MoveNext()
    {
        if (_entries.Length == 0)
        {
            return null;
        }

        _focusedIndex =
            (_focusedIndex + 1) %
            _entries.Length;
        return FocusedEntry;
    }

    public LoadGameEntry? MovePrevious()
    {
        if (_entries.Length == 0)
        {
            return null;
        }

        _focusedIndex =
            (_focusedIndex - 1 + _entries.Length) %
            _entries.Length;
        return FocusedEntry;
    }

    public bool TryGetFocusedLoadTarget(
        out LoadGameEntry entry)
    {
        if (FocusedEntry is LoadGameEntry focused &&
            focused.CanLoad)
        {
            entry = focused;
            return true;
        }

        entry = default;
        return false;
    }

    public bool TryGetLoadTarget(
        string id,
        out LoadGameEntry entry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        for (int index = 0; index < _entries.Length; index++)
        {
            LoadGameEntry candidate = _entries[index];

            if (candidate.CanLoad &&
                string.Equals(
                    candidate.Id,
                    id,
                    StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }
        }

        entry = default;
        return false;
    }

    public static GameFrontendAction Back() =>
        GameFrontendAction.Back;
}
