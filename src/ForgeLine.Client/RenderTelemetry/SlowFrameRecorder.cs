using System.Globalization;
using System.Text.Json;
using ForgeLine.Graphics;

namespace ForgeLine.Client;

/// <summary>
/// Keeps the last frames in memory and writes them to a local file when one of them took too long.
/// Belongs to the render thread; only the finished copy is written on another thread. Nothing is sent anywhere.
/// </summary>
internal sealed class SlowFrameRecorder : IDisposable
{
    internal const string ThresholdVariable = "FORGELINE_SLOW_FRAME_MS";
    internal const double DefaultThresholdMilliseconds = 50;
    internal const int MaximumRecords = 20;
    internal const int MaximumFiles = 40;
    // Later frames show whether the game recovered, and their arrival completes the graphics times.
    internal const int FollowingFrames = 8;
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly FrameHistory _history = new();
    private readonly IGraphicsFrameObservation _graphics;
    private readonly string _directory;
    private readonly double _threshold;
    private ulong? _slowFrame;
    private long _lastRecordAt;
    private int _records;
    private Task _writing = Task.CompletedTask;

    internal SlowFrameRecorder(IGraphicsFrameObservation graphics, double thresholdMilliseconds, string directory)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!double.IsFinite(thresholdMilliseconds) || thresholdMilliseconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(thresholdMilliseconds));
        _graphics = graphics;
        _threshold = thresholdMilliseconds;
        _directory = directory;
        Interrupt();
    }

    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FORGELINE", "Diagnostics", "slow-frames");

    /// <summary>Null when recording is switched off. Software rendering is always slow and only records on request.</summary>
    internal static double? ResolveThreshold(string? value, bool softwareAdapter)
    {
        if (string.IsNullOrWhiteSpace(value)) return softwareAdapter ? null : DefaultThresholdMilliseconds;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed) || parsed < 0)
        {
            Console.Error.WriteLine($"[render:slow-frame-setting] {ThresholdVariable} must be a number of milliseconds; using {DefaultThresholdMilliseconds}.");
            return DefaultThresholdMilliseconds;
        }
        return parsed == 0 ? null : parsed;
    }

    internal static SlowFrameRecorder? Create(IGraphicsDevice graphics) =>
        graphics is IGraphicsFrameObservation source &&
        ResolveThreshold(Environment.GetEnvironmentVariable(ThresholdVariable), graphics.Diagnostics.Device.IsSoftwareAdapter) is { } threshold
            ? new(source, threshold, DefaultDirectory) : null;

    internal FrameHistory History => _history;
    internal int Records => _records;
    /// <summary>Ends when all records are written.</summary>
    internal Task Writing => _writing;

    internal void Interrupt() => _history.Interrupt(System.Diagnostics.Stopwatch.GetTimestamp(), _graphics.WorkTotals);

    /// <summary>Adds a frame. Fence and work totals are read here, everything else comes from the render loop.</summary>
    internal void Add(FrameObservation observation, bool gameplay, bool submitted)
    {
        observation.Work = _graphics.WorkTotals;
        observation.SubmittedFence = submitted ? _graphics.LastSubmittedFence : 0;
        ref readonly FrameHistoryEntry entry = ref _history.Add(observation);
        _history.CollectGraphics(_graphics);
        if (_slowFrame is null)
        {
            if (gameplay && entry.IntervalMilliseconds > _threshold && _records < MaximumRecords &&
                (_records == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(_lastRecordAt, observation.EndTick) >= Cooldown))
            {
                _slowFrame = entry.Number;
                _lastRecordAt = observation.EndTick;
                _records++;
            }
        }
        else if (_history.Added - _slowFrame.Value > FollowingFrames) Save();
    }

    private void Save()
    {
        ulong number = _slowFrame!.Value;
        _slowFrame = null;
        FramePhase longest = _history.FindLongestPhase(number);
        FrameHistoryEntry[] frames = _history.Copy();
        GraphicsMemoryDiagnostics memory = _graphics.SampleMemoryBudget();
        GraphicsMemoryUse use = _graphics.MemoryUse;
        string path = Path.Combine(_directory, $"slow-frame-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss-fff}.json");
        _writing = _writing.ContinueWith(_ => Write(path, number, longest, frames, memory, use), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void Write(string path, ulong number, FramePhase longest, FrameHistoryEntry[] frames, GraphicsMemoryDiagnostics memory, GraphicsMemoryUse use)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                JsonSerializer.Serialize(stream, Document(number, longest, frames, memory, _threshold, use), JsonOptions);
            string[] files = Directory.GetFiles(_directory, "slow-frame-*.json");
            Array.Sort(files, StringComparer.Ordinal);
            foreach (string old in files.AsSpan(0, Math.Max(0, files.Length - MaximumFiles))) File.Delete(old);
            Console.WriteLine($"[render:slow-frame] frame={number} phase={longest} file={Path.GetFileName(path)}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine($"[render:slow-frame-not-saved] {exception.Message}");
        }
    }

    internal static object Document(ulong number, FramePhase longest, FrameHistoryEntry[] frames,
        GraphicsMemoryDiagnostics memory, double threshold, GraphicsMemoryUse use = default) => new
    {
        SchemaVersion = 1,
        Kind = "slow-frame",
        Version = ClientBuildIdentity.InformationalVersion,
        ThresholdMilliseconds = threshold,
        SlowFrame = number,
        LongestPhase = longest.ToString(),
        Memory = memory,
        MemoryUse = use,
        Frames = frames.Select(frame => new
        {
            frame.Number,
            frame.Observation.State,
            frame.Observation.SimulationTick,
            IntervalMilliseconds = Round(frame.IntervalMilliseconds),
            Phases = Enum.GetValues<FramePhase>().ToDictionary(phase => Name(phase.ToString()), phase => Round(frame.Observation.Phases[phase])),
            Simulation = new
            {
                ExtractMilliseconds = Round(frame.Observation.ExtractionMilliseconds),
                PrepareMilliseconds = Round(frame.Observation.PreparationMilliseconds),
                PublishMilliseconds = Round(frame.Observation.PublicationMilliseconds)
            },
            Graphics = frame.Graphics.Available ? GraphicsValues(frame.Graphics) : null,
            Events = frame.Observation.Events.ToString(),
            frame.Observation.VisibleObjects,
            GarbageCollections = new { frame.Gen0, frame.Gen1, frame.Gen2, PauseMilliseconds = Round(frame.GarbagePauseMilliseconds) },
            Work = new
            {
                frame.PipelinesCreated, PipelineMilliseconds = Round(frame.PipelineMilliseconds), frame.ShadersCompiled,
                frame.BuffersCreated, frame.TexturesUploaded,
                frame.MethodsCompiled, CompilationMilliseconds = Round(frame.CompilationMilliseconds)
            }
        }).ToArray()
    };

    private static Dictionary<string, double> GraphicsValues(GraphicsPassTimings timings)
    {
        var values = Enum.GetValues<GraphicsTimingPass>().ToDictionary(pass => Name(pass.ToString()), pass => Round(timings[pass]));
        values.Add("total", Round(timings.TotalMilliseconds));
        return values;
    }

    private static string Name(string value) => JsonNamingPolicy.CamelCase.ConvertName(value);
    private static double Round(double value) => Math.Round(value, 4);

    public void Dispose()
    {
        if (_slowFrame is not null) Save();
        // Closing the game must not hang on a slow disk.
        _writing.Wait(TimeSpan.FromSeconds(2));
    }
}
