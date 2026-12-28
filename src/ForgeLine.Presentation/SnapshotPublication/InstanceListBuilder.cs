using ForgeLine.Core;

namespace ForgeLine.Presentation;

/// <summary>
/// Builds the instance list of every tick from the list of the tick before and notes what became different. Belongs
/// to the extractor and is used by the simulation thread only.
/// </summary>
internal sealed class InstanceListBuilder
{
    private readonly List<RenderInstanceList.Section> _sections = [];
    private readonly List<InstanceCore[]> _pages = [];
    private readonly List<InstanceChange> _changed = [];
    private readonly List<EntityId> _removed = [];
    private readonly List<InstanceRun> _runs = [];
    private InstanceCore[] _page = new InstanceCore[RenderInstanceList.PageSize];
    private RenderInstanceList.Section _before = RenderInstanceList.Section.Empty;
    private long _source = InstanceChanges.NewSource();
    private ulong _generation;
    private double _clock;
    private int _start, _previousStart, _count, _cursor;
    private EntityId _lastEntity;
    private bool _pageIsShared, _sameOrder, _ascends;

    /// <summary>Fill it, then call <see cref="AddDraft"/>. Details stay set until they are cleared.</summary>
    internal InstanceDraft Draft { get; } = new();

    /// <summary>The list of the last tick.</summary>
    internal RenderInstanceList Last { get; private set; } = RenderInstanceList.Empty;

    internal long RetainedBytes => (long)_page.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<InstanceCore>() +
        (long)_changed.Capacity * System.Runtime.CompilerServices.Unsafe.SizeOf<InstanceChange>();

    /// <summary>Another session: nothing that was published before may be compared with what comes next.</summary>
    internal void Restart()
    {
        Last = RenderInstanceList.Empty;
        _source = InstanceChanges.NewSource();
        _generation = 0;
    }

    internal void Begin(double clockSeconds)
    {
        _clock = clockSeconds;
        _sections.Clear();
        _changed.Clear();
        _removed.Clear();
        _runs.Clear();
        _start = _previousStart = 0;
        _sameOrder = true;
        BeginSection();
    }

    /// <summary>Within a section, entities ascend. Then finding the state before costs one step per entity.</summary>
    internal void Add(in RenderInstance instance)
    {
        Draft.Set(instance);
        AddDraft();
    }

    internal void AddDraft()
    {
        InstanceDraft instance = Draft;
        int slot = _count & RenderInstanceList.PageMask;
        if (slot == 0) _pageIsShared = true;
        _ascends &= _count == 0 || _lastEntity < instance.Entity;
        _lastEntity = instance.Entity;
        while (_cursor < _before.Count && _before[_cursor].Entity < instance.Entity) _removed.Add(_before[_cursor++].Entity);
        InstanceCore core;
        if (_cursor < _before.Count && _before[_cursor].Entity == instance.Entity)
        {
            ref readonly InstanceCore old = ref _before[_cursor];
            core = InstanceCore.Create(instance, old, _clock);
            InstanceChangeKind kind = InstanceChangeKind.None;
            if (!core.SameTransform(old)) kind |= InstanceChangeKind.Transform;
            if (!ReferenceEquals(core.Features, old.Features)) kind |= InstanceChangeKind.Features;
            if (!ReferenceEquals(core.Motion, old.Motion)) kind |= InstanceChangeKind.Motion;
            if (kind != InstanceChangeKind.None) _changed.Add(new(_start + _count, kind));
            _pageIsShared &= kind == InstanceChangeKind.None && _cursor == _count;
            _sameOrder &= _cursor == _count;
            Match(_start + _count, _previousStart + _cursor, 1);
            _cursor++;
        }
        else
        {
            core = InstanceCore.Create(instance, default, _clock);
            _changed.Add(new(_start + _count, InstanceChangeKind.Added));
            _pageIsShared = _sameOrder = false;
        }
        _page[slot] = core;
        _count++;
        if (slot == RenderInstanceList.PageMask) FinishPage(RenderInstanceList.PageSize);
    }

    /// <summary>Adds instances that are the same objects in every tick.</summary>
    internal void AddFixed(in RenderInstanceList.Section section)
    {
        EndSection();
        if (_before.Count == 0)
            for (int i = 0; i < section.Count; i++) _changed.Add(new(_start + i, InstanceChangeKind.Added));
        else if (!ReferenceEquals(_before.Pages, section.Pages))
            throw new InvalidOperationException("Fixed instances cannot be exchanged within a session.");
        else Match(_start, _previousStart, section.Count);
        _sections.Add(section);
        _start += section.Count;
        _previousStart += _before.Count;
        _before = SectionBefore(_sections.Count);
    }

    internal void EndSection()
    {
        int tail = _count & RenderInstanceList.PageMask;
        if (tail != 0) FinishPage(tail);
        while (_cursor < _before.Count) _removed.Add(_before[_cursor++].Entity);
        _sameOrder &= _count == _before.Count;
        // The page table itself is shared as well when every page is.
        bool same = _pages.Count == _before.Pages.Length;
        for (int i = 0; same && i < _pages.Count; i++) same = ReferenceEquals(_pages[i], _before.Pages[i]);
        _sections.Add(same ? _before : new(_pages.ToArray(), _count, _ascends));
        _start += _count;
        _previousStart += _before.Count;
        BeginSection();
    }

    internal (RenderInstanceList Instances, InstanceChanges Changes) Finish()
    {
        EndSection();
        Last = new(_sections.ToArray(), _clock);
        return (Last, new(_source, ++_generation, _changed.ToArray(), _removed.ToArray(), _runs.ToArray(), _sameOrder));
    }

    private void BeginSection()
    {
        _pages.Clear();
        _count = _cursor = 0;
        _ascends = true;
        _before = SectionBefore(_sections.Count);
    }

    private void Match(int index, int previousIndex, int length)
    {
        if (_runs.Count > 0 && _runs[^1] is var last && last.Index + last.Length == index && last.PreviousIndex + last.Length == previousIndex)
            _runs[^1] = last with { Length = last.Length + length };
        else _runs.Add(new(index, previousIndex, length));
    }

    private RenderInstanceList.Section SectionBefore(int index) =>
        index < Last.Sections.Length ? Last.Sections[index] : RenderInstanceList.Section.Empty;

    private void FinishPage(int length)
    {
        int index = _pages.Count;
        if (_pageIsShared && index < _before.Pages.Length && _before.Pages[index].Length == length)
        {
            _pages.Add(_before.Pages[index]);
            return;
        }
        if (length == _page.Length)
        {
            _pages.Add(_page);
            _page = new InstanceCore[RenderInstanceList.PageSize];
        }
        else _pages.Add(_page.AsSpan(0, length).ToArray());
    }
}
