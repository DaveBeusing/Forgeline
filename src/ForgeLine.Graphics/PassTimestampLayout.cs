namespace ForgeLine.Graphics;

/// <summary>
/// Hands out timestamp slots of one frame. Each mark ends the part before it, so a new part needs one more slot
/// and no change of the layout. One slot per frame is reserved for the end.
/// </summary>
internal sealed class PassTimestampLayout
{
    internal const int SlotsPerFrame = 48;
    private readonly GraphicsTimingPass[] _marks;
    private readonly int[] _counts;
    private readonly bool[] _closed;

    internal PassTimestampLayout(int frameCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frameCount, 1);
        _marks = new GraphicsTimingPass[checked(frameCount * SlotsPerFrame)];
        _counts = new int[frameCount];
        _closed = new bool[frameCount];
    }

    internal int FrameCount => _counts.Length;
    internal void Begin(int frame) { _counts[frame] = 0; _closed[frame] = false; }
    internal void Discard(int frame) => Begin(frame);
    internal bool IsClosed(int frame) => _closed[frame];
    internal int UsedSlots(int frame) => _counts[frame] + 1;
    internal static int FirstSlot(int frame) => checked(frame * SlotsPerFrame);

    /// <summary>Returns the slot to write, or -1 when the part already runs or no slot is left. Time then stays with the running part.</summary>
    internal int Mark(int frame, GraphicsTimingPass pass)
    {
        if (!Enum.IsDefined(pass)) throw new ArgumentOutOfRangeException(nameof(pass));
        int count = _counts[frame], first = FirstSlot(frame);
        if (_closed[frame] || count == SlotsPerFrame - 1 || (count > 0 && _marks[first + count - 1] == pass)) return -1;
        _marks[first + count] = pass;
        _counts[frame] = count + 1;
        return first + count;
    }

    internal int Close(int frame) { _closed[frame] = true; return FirstSlot(frame) + _counts[frame]; }

    internal bool TryResolve(int frame, ReadOnlySpan<ulong> ticks, ulong frequency, ulong fence, out GraphicsPassTimings timings)
    {
        timings = default;
        int count = _counts[frame];
        if (!_closed[frame] || count == 0 || ticks.Length < count + 1 || frequency == 0 || fence == 0) return false;
        var result = new GraphicsPassTimings { SubmissionFence = fence };
        for (int i = 0; i < count; i++)
        {
            if (ticks[i + 1] < ticks[i]) return false;
            result[_marks[FirstSlot(frame) + i]] += (ticks[i + 1] - ticks[i]) * 1000.0 / frequency;
        }
        timings = result;
        return true;
    }
}
