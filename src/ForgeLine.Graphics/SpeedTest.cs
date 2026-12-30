namespace ForgeLine.Graphics;

/// <summary>
/// Measures how fast the graphics card calculates, in the first pictures of the menu. Pictures with little and with much
/// work alternate, and only their difference counts, so that the menu itself and a waking card change nothing.
/// </summary>
public sealed class SpeedTest : IDisposable
{
    internal const int GroupsPerSide = 64, Pairs = 6, Share = 4;
    private const int FirstRounds = 64, MostRounds = 65_536;
    private const double OperationsPerRound = 64.0 * GroupsPerSide * GroupsPerSide * 4 * 4 * 2;
    // Long enough to measure and to wake the card, short enough to stay unnoticed.
    private const double WantedMilliseconds = 5, MostMilliseconds = 40;
    private const int MostPictures = 240;

    private readonly IGraphicsFrameObservation _frames;
    private readonly IGraphicsComputePipeline _pipeline;
    private readonly IGraphicsBuffer _result;
    private readonly List<(ulong Fence, int Rounds)> _running = [];
    private readonly List<double> _little = [], _much = [];
    private int _rounds = FirstRounds, _recorded, _sent, _pictures;
    private bool _searching = true;

    private SpeedTest(IGraphicsDevice graphics)
    {
        _frames = (IGraphicsFrameObservation)graphics;
        _pipeline = CreatePipeline(graphics);
        _result = graphics.CreateBuffer(new(16) { Writable = true });
    }

    /// <summary>Null where measuring says nothing: without a graphics card, or without its times.</summary>
    public static SpeedTest? TryCreate(IGraphicsDevice graphics, bool allowSoftware = false)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return graphics is IGraphicsFrameObservation && graphics.SupportsCompute && (allowSoftware || !graphics.Diagnostics.Device.IsSoftwareAdapter)
            ? new(graphics) : null;
    }

    public static IGraphicsComputePipeline CreatePipeline(IGraphicsPipelineFactory graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        return graphics.CreateComputePipeline(new(GraphicsShaders.Default.Compile(GraphicsShaderText.Read(typeof(SpeedTest).Assembly, "SpeedTest.cs.hlsl"),
            GraphicsShaderStage.Compute, "CSMain", "SpeedTest.cs.hlsl")) { ConstantCount = 1, WritableBufferCount = 1 });
    }

    /// <summary>True as soon as there is a result, or none can be expected any more.</summary>
    public bool Finished { get; private set; }
    /// <summary>Calculations per second in trillions, or null.</summary>
    public float? Teraflops { get; private set; }

    /// <summary>Adds the work to a picture, before anything is drawn.</summary>
    public void Record(IGraphicsCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _recorded = 0;
        // While searching, one picture is measured at a time.
        if (Finished || _searching && _running.Count > 0 || _sent == 2 * Pairs) return;
        _recorded = _searching || _sent % 2 == 1 ? _rounds : _rounds / Share;
        context.SetComputePipeline(_pipeline);
        context.SetComputeConstants([(uint)_recorded]);
        context.SetComputeWritableBuffer(0, _result);
        context.Dispatch(GroupsPerSide, GroupsPerSide);
    }

    /// <summary>Call after every picture.</summary>
    public void Submitted()
    {
        if (Finished) return;
        if (_recorded > 0)
        {
            _running.Add((_frames.LastSubmittedFence, _recorded));
            if (!_searching) _sent++;
            _recorded = 0;
        }
        for (int i = 0; i < _running.Count; i++)
        {
            if (!_frames.TryGetPassTimings(_running[i].Fence, out GraphicsPassTimings timings)) continue;
            Observe(_running[i].Rounds, timings.TotalMilliseconds);
            _running.RemoveAt(i--);
        }
        if (++_pictures >= MostPictures) Finished = true;
    }

    private void Observe(int rounds, double milliseconds)
    {
        if (_searching)
        {
            // The next amount takes at most four times as long.
            if (milliseconds >= WantedMilliseconds || rounds >= MostRounds || milliseconds * Share > MostMilliseconds) _searching = false;
            else _rounds = Math.Min(MostRounds, rounds * Share);
            return;
        }
        (rounds == _rounds ? _much : _little).Add(milliseconds);
        if (_much.Count + _little.Count < 2 * Pairs) return;
        Teraflops = Evaluate(_little, _much, _rounds);
        Finished = true;
    }

    /// <summary>The fastest picture of each kind counts, because everything that disturbs a picture makes it slower.</summary>
    internal static float? Evaluate(IEnumerable<double> little, IEnumerable<double> much, int rounds)
    {
        double milliseconds = much.Min() - little.Min();
        return milliseconds > 0 ? (float)((rounds - rounds / Share) * OperationsPerRound / milliseconds / 1e9) : null;
    }

    public void Dispose() { _pipeline.Dispose(); _result.Dispose(); }
}
