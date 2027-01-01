using ForgeLine.Game;

namespace ForgeLine.UI;

/// <summary>The list of all units in the main menu, in the order of the groups. A new unit appears without an entry of its own.</summary>
public sealed class UnitLibraryModel
{
    private readonly UnitDefinition[] _entries;
    private int _focused;

    public UnitLibraryModel(IEnumerable<UnitDefinition> units)
    {
        ArgumentNullException.ThrowIfNull(units);
        _entries = [.. units.OrderBy(UnitGroups.Of).ThenBy(static unit => unit.Id.Value)];
        if (_entries.Length == 0) throw new ArgumentException("The list needs at least one unit.", nameof(units));
    }

    public IReadOnlyList<UnitDefinition> Entries => _entries;

    public UnitDefinition Focused => _entries[_focused];

    public int VisibleStartIndex(int visibleCount) =>
        visibleCount <= 0 || _entries.Length <= visibleCount ? 0 : Math.Clamp(_focused - visibleCount / 2, 0, _entries.Length - visibleCount);

    public void FocusVisible(int row, int visibleCount)
    {
        int index = VisibleStartIndex(visibleCount) + row;
        if ((uint)index < (uint)_entries.Length) _focused = index;
    }

    public void Move(int step) => _focused = (_focused + step % _entries.Length + _entries.Length) % _entries.Length;

    /// <summary>Goes to the first unit of the next group, or to that of the group before.</summary>
    public void MoveGroup(int direction)
    {
        UnitGroup[] groups = [.. _entries.Select(UnitGroups.Of).Distinct()];
        UnitGroup next = groups[(Array.IndexOf(groups, UnitGroups.Of(Focused)) + Math.Sign(direction) + groups.Length) % groups.Length];
        _focused = Array.FindIndex(_entries, unit => UnitGroups.Of(unit) == next);
    }
}
