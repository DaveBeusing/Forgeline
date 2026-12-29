using System.Collections;
using ForgeLine.Core;

namespace ForgeLine.Presentation;

/// <summary>
/// The instances of one snapshot. They never change. Sections and pages that stayed the same are the very objects of
/// the snapshot before, so a new tick only stores what is new, and an old snapshot can be kept as long as wanted.
/// </summary>
public sealed class RenderInstanceList : IReadOnlyList<RenderInstance>
{
    internal const int PageShift = 8, PageSize = 1 << PageShift, PageMask = PageSize - 1;
    public static RenderInstanceList Empty { get; } = new([], 0);
    private readonly Section[] _sections;

    internal RenderInstanceList(Section[] sections, double clockSeconds)
    {
        _sections = sections;
        ClockSeconds = clockSeconds;
        foreach (Section section in sections) Length += section.Count;
    }

    public int Length { get; }

    int IReadOnlyCollection<RenderInstance>.Count => Length;

    /// <summary>Time that poses follow which do not carry a time of their own.</summary>
    internal double ClockSeconds { get; }

    internal ReadOnlySpan<Section> Sections => _sections;

    public RenderInstance this[int index] => Core(index).ToInstance(ClockSeconds);

    internal ref readonly InstanceCore Core(int index)
    {
        if ((uint)index >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(index));
        int section = 0;
        while (index >= _sections[section].Count) index -= _sections[section++].Count;
        return ref _sections[section].Pages[index >> PageShift][index & PageMask];
    }

    /// <summary>For loops that look at a few fields of many instances: nothing is copied.</summary>
    internal CoreSequence Cores => new(_sections);

    public RenderInstance[] ToArray()
    {
        var copy = new RenderInstance[Length];
        int index = 0;
        foreach (ref readonly InstanceCore core in Cores) copy[index++] = core.ToInstance(ClockSeconds);
        return copy;
    }

    public Enumerator GetEnumerator() => new(this);

    IEnumerator<RenderInstance> IEnumerable<RenderInstance>.GetEnumerator() => ((IEnumerable<RenderInstance>)ToArray()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => ToArray().GetEnumerator();

    internal static RenderInstanceList From(ReadOnlySpan<RenderInstance> instances)
    {
        if (instances.IsEmpty) return Empty;
        var pages = new InstanceCore[(instances.Length + PageMask) >> PageShift][];
        var draft = new InstanceDraft();
        bool ascends = true;
        for (int i = 0; i < instances.Length; i++)
        {
            draft.Set(instances[i]);
            ascends &= i == 0 || instances[i - 1].Entity < instances[i].Entity;
            if ((i & PageMask) == 0) pages[i >> PageShift] = new InstanceCore[Math.Min(PageSize, instances.Length - i)];
            // No clock: every pose keeps the time it came with.
            pages[i >> PageShift][i & PageMask] = InstanceCore.Create(draft, default, double.NegativeInfinity);
        }
        return new([new(pages, instances.Length, ascends)], 0);
    }

    /// <summary>A bounded visual overlay shares original immutable pages instead of copying the gameplay picture.</summary>
    internal static RenderInstanceList WithOverlay(RenderInstanceList original, ReadOnlySpan<RenderInstance> overlay)
    {
        if (overlay.IsEmpty) return original;
        RenderInstanceList extra = From(overlay);
        return new([.. original.Sections, .. extra.Sections], original.ClockSeconds);
    }

    /// <summary>Instances of one origin, for example everything the simulation owns, or the scenery that never moves.</summary>
    internal readonly record struct Section(InstanceCore[][] Pages, int Count, bool Ascends = false)
    {
        internal static readonly Section Empty = new([], 0, true);
        internal ref readonly InstanceCore this[int index] => ref Pages[index >> PageShift][index & PageMask];
    }

    public struct Enumerator
    {
        private readonly double _clock;
        private CoreSequence.Enumerator _cores;

        internal Enumerator(RenderInstanceList list)
        {
            _clock = list.ClockSeconds;
            _cores = list.Cores.GetEnumerator();
        }

        public readonly RenderInstance Current => _cores.Current.ToInstance(_clock);

        public bool MoveNext() => _cores.MoveNext();
    }

    internal readonly struct CoreSequence(Section[] sections)
    {
        public Enumerator GetEnumerator() => new(sections);

        internal struct Enumerator(Section[] sections)
        {
            private InstanceCore[] _items = [];
            private int _section, _page, _index = -1;

            public readonly ref readonly InstanceCore Current => ref _items[_index];

            public bool MoveNext()
            {
                if (++_index < _items.Length) return true;
                while (_section < sections.Length)
                {
                    InstanceCore[][] pages = sections[_section].Pages;
                    if (_page < pages.Length)
                    {
                        _items = pages[_page++];
                        _index = 0;
                        return true;
                    }
                    _section++;
                    _page = 0;
                }
                return false;
            }
        }
    }
}
