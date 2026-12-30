namespace ForgeLine.Presentation;

/// <summary>Runs through a list without the enumerator that a list behind an interface puts on the heap.</summary>
internal static class ListWalk
{
    internal static Steps<T> Each<T>(this IReadOnlyList<T>? list) => new(list);

    internal struct Steps<T>(IReadOnlyList<T>? list)
    {
        private readonly int _count = list?.Count ?? 0;
        private int _index = -1;
        public readonly Steps<T> GetEnumerator() => this;
        public bool MoveNext() => ++_index < _count;
        public readonly T Current => list![_index];
    }
}
