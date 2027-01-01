using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;
using ForgeLine.Graphics.RenderContracts;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct GroundCoverDiagnostics(int Cells, int MissingCells, int Patches, int SkippedPatches, long Triangles, long UploadBytes, double PreparationMilliseconds);

/// <summary>
/// Dense grass and crops around the camera. A background task builds the cover of 32 m cells. Each frame the visible
/// patches are sorted by distance and drawn with one call per distance step.
/// </summary>
public sealed class GroundCoverRenderer : IDisposable
{
    /// <summary>Nearest distance of each step. A step draws as many blades per patch as its nearest patch needs.</summary>
    internal static ReadOnlySpan<float> Steps => [0, 35, 55, 80, 120, 180, 260];
    private const int MiddleStep = 2, FarStep = 4;
    // Cells just outside of the range are built ahead, so that a moving camera finds them ready.
    private const float AheadMeters = 64;
    private const int MaximumCells = 1_500, MinimumPatches = 1_024;
    private const float WindStrength = .2f;

    private readonly IGraphicsDevice _graphics;
    private readonly TerrainWorld _terrain;
    private readonly TerrainPresentationProfile _materials;
    private readonly SceneLightingSettings _lighting;
    private readonly bool _windy;
    private readonly GroundCoverTraces _traces = new();
    private readonly Dictionary<(int X, int Z), Entry> _cells = [];
    private readonly List<GroundCoverPatch>[] _steps;
    private readonly Dictionary<int, Upload> _uploads = [];
    private readonly (IGraphicsBuffer Vertices, IGraphicsBuffer Indices, int IndicesPerBlade, int Blades)[] _meshes = [];
    private readonly IGraphicsPipeline? _pipeline;
    private ChunkDecorationSnapshot? _source;
    private Task<GroundCoverField>? _field;
    private Task<GroundCoverCell[]>? _building;
    private CancellationTokenSource _cancel = new();
    private (Matrix4x4 View, int Traces, int Cells, float Range) _sorted;
    private readonly Vehicles.Downwash _downwash;
    private int _generation, _cellVersion;
    private ulong _use;

    private sealed class Entry(GroundCoverCell cell)
    {
        internal readonly GroundCoverCell Cell = cell;
        internal GroundCoverPatch[] Patches = cell.Patches;
        internal int Traces;
        internal ulong Use;
    }

    private sealed class Upload { internal IGraphicsBuffer? Buffer; internal int Capacity, Generation; }

    public GroundCoverRenderer(IGraphicsDevice graphics, TerrainWorld terrain, TerrainPresentationProfile materials, SceneLightingSettings lighting,
        GroundCoverSettings settings, WorldEnvironmentSettings environment, bool wind)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(materials);
        settings.Validate();
        (_graphics, _terrain, _materials, _lighting, Settings, _windy) = (graphics, terrain, materials, lighting, settings, wind);
        _steps = new List<GroundCoverPatch>[Steps.Length];
        for (int i = 0; i < _steps.Length; i++) _steps[i] = [];
        _downwash = new(terrain);
        if (!settings.Enabled) return;
        _pipeline = GroundCoverPipeline.Create(graphics, environment with { ReceivesLocalLights = graphics.LocalLights.Enabled });
        _meshes = [Create(GroundCoverMesh.Near, 0), Create(GroundCoverMesh.Middle, MiddleStep), Create(GroundCoverMesh.Far, FarStep)];

        (IGraphicsBuffer, IGraphicsBuffer, int, int) Create(Func<int, GroundCoverMesh> build, int step)
        {
            int blades = (int)MathF.Ceiling(settings.VisibleBlades(Steps[step]));
            GroundCoverMesh mesh = build(blades);
            return (Static<GroundCoverMesh.Vertex>(mesh.Vertices, StaticGraphicsBufferUsage.Vertex), Static<uint>(mesh.Indices, StaticGraphicsBufferUsage.Index), mesh.IndicesPerBlade, blades);
        }
        IGraphicsBuffer Static<T>(ReadOnlySpan<T> data, StaticGraphicsBufferUsage usage) where T : unmanaged
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data);
            return graphics.CreateInitializedStaticBuffer(new((ulong)bytes.Length, usage), bytes);
        }
    }

    public GroundCoverSettings Settings { get; private set; }

    /// <summary>Ends the cover at half the distance or at the full one again. It takes effect with the next picture.</summary>
    public bool Shortened { get => Settings.Shortened; set => Settings = Settings with { Shortened = value }; }
    public GroundCoverDiagnostics Diagnostics { get; private set; }

    /// <summary>Waits for every cell of the picture instead of drawing those that are ready.</summary>
    public bool Complete { get; set; }

    public void Render(IGraphicsCommandContext context, RtsCamera camera, RenderWorld world, double seconds)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(world);
        Diagnostics = default;
        if (_pipeline is null || world.CurrentSnapshot is not { ChunkDecorations: { } source } snapshot) return;
        long started = Stopwatch.GetTimestamp();
        _traces.Observe(snapshot);
        CameraMatrices matrices = camera.GetMatrices(context.Width, context.Height);
        int missing = Stream(source, camera);
        int skipped = Sort(camera.Position, matrices.ViewProjection, out int cells);
        int patches = _steps.Sum(step => step.Count);
        if (patches == 0) { Diagnostics = new(cells, missing, 0, skipped, 0, 0, Stopwatch.GetElapsedTime(started).TotalMilliseconds); return; }

        IGraphicsBuffer buffer = Fill(context.FrameIndex, patches, out long uploaded);
        Span<float> constants = stackalloc float[GroundCoverPipeline.RootConstantCount];
        constants.Clear();
        Matrix4x4 view = matrices.ViewProjection;
        MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref view, 1)).CopyTo(constants);
        _lighting.WriteShaderConstants(constants[16..]);
        constants[30] = constants[31] = 0;
        (constants[32], constants[33], constants[34]) = (camera.Position.X, camera.Position.Y, camera.Position.Z);
        constants[35] = _windy ? VegetationVisualMotion.Time(seconds) : 0;
        constants[36] = Settings.BladesPerPatch;
        constants[37] = GroundCoverSettings.ReferenceDistanceMeters;
        constants[38] = Settings.RangeMeters;
        constants[39] = _windy ? WindStrength : 0;
        context.MarkTiming(GraphicsTimingPass.Vegetation);
        context.SetPipeline(_pipeline);
        bool downwash = GroundCoverPipeline.HasDownwash(_graphics);
        if (downwash && _windy)
        {
            ReadOnlySpan<Vehicles.DownwashSource> sources = _downwash.Update(snapshot, camera.Target, seconds);
            for (int i = 0; i < sources.Length; i++)
                (constants[40 + 4 * i], constants[41 + 4 * i], constants[42 + 4 * i], constants[43 + 4 * i]) = (sources[i].Place.X, sources[i].Place.Y, sources[i].Radius, sources[i].Strength);
        }
        context.SetVertexConstants(downwash ? constants : constants[..GroundCoverPipeline.BaseConstantCount]);
        long triangles = 0;
        for (int step = 0, offset = 0; step < _steps.Length; offset += _steps[step++].Count)
        {
            if (_steps[step].Count == 0) continue;
            var mesh = _meshes[step < MiddleStep ? 0 : step < FarStep ? 1 : 2];
            int indices = mesh.IndicesPerBlade * Math.Min(mesh.Blades, (int)MathF.Ceiling(Settings.VisibleBlades(Steps[step])));
            context.SetVertexBuffer(mesh.Vertices, GroundCoverMesh.VertexStride);
            context.SetIndexBuffer(mesh.Indices, GraphicsIndexFormat.ThirtyTwoBit);
            context.SetVertexBuffer(buffer, GroundCoverPatch.Stride, offset * GroundCoverPatch.Stride, inputSlot: 1);
            context.DrawIndexedInstanced(indices, _steps[step].Count);
            triangles += (long)indices / 3 * _steps[step].Count;
        }
        Diagnostics = new(cells, missing, patches, skipped, triangles, uploaded, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>Takes finished cells over and orders the next ones, nearest first. Returns how many are still missing.</summary>
    private int Stream(ChunkDecorationSnapshot source, RtsCamera camera)
    {
        if (!ReferenceEquals(source, _source))
        {
            _cancel.Cancel(); _cancel = new();
            _building = null; _source = source;
            _cells.Clear(); _cellVersion++;
            _field = Task.Run(() => new GroundCoverField(_terrain, _materials, source.Settlement));
        }
        Take(wait: Complete);
        _use++;
        List<(int X, int Z)> missing = [];
        // The camera looks down on its target, so nothing on the ground behind it is needed.
        Vector2 center = new(camera.Position.X, camera.Position.Z);
        float size = GroundCoverCell.SizeMeters, reach = Settings.RangeMeters + AheadMeters;
        for (int z = (int)MathF.Floor((center.Y - reach) / size); z <= (int)MathF.Floor((center.Y + reach) / size); z++)
        for (int x = (int)MathF.Floor((center.X - reach) / size); x <= (int)MathF.Floor((center.X + reach) / size); x++)
        {
            if (Away((x, z)) > reach || !InMap(x, z)) continue;
            if (_cells.TryGetValue((x, z), out Entry? entry)) entry.Use = _use;
            else missing.Add((x, z));
        }
        if (missing.Count > 0 && _building is null)
        {
            (int X, int Z)[] order = [.. missing.OrderBy(Away).ThenBy(key => key.Z).ThenBy(key => key.X).Take(Complete ? int.MaxValue : 48)];
            Task<GroundCoverField> field = _field!;
            CancellationToken token = _cancel.Token;
            _building = Task.Run(() => order.AsParallel().AsOrdered().WithCancellation(token).WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 4, 1, 4))
                .Select(key => field.Result.Build(key.X, key.Z) ?? new GroundCoverCell(key.X, key.Z, [], 0, 0)).ToArray(), token);
            if (Complete) { Take(wait: true); missing.Clear(); }
        }
        return missing.Count;

        float Away((int X, int Z) key) => Vector2.Distance(center, Vector2.Clamp(center, new Vector2(key.X, key.Z) * size, new Vector2(key.X + 1, key.Z + 1) * size));
    }

    private void Take(bool wait)
    {
        if (_building is null || !wait && !_building.IsCompleted) return;
        GroundCoverCell[] built = _building.GetAwaiter().GetResult();
        _building = null;
        _cellVersion++;
        foreach (GroundCoverCell cell in built) _cells[(cell.X, cell.Z)] = new(cell) { Use = _use };
        if (_cells.Count <= MaximumCells) return;
        foreach (var key in _cells.OrderBy(pair => pair.Value.Use).ThenBy(pair => pair.Key).Take(_cells.Count - MaximumCells).Select(pair => pair.Key).ToArray())
            _cells.Remove(key);
    }

    private bool InMap(int x, int z)
    {
        float size = GroundCoverCell.SizeMeters;
        AxisAlignedBounds map = _terrain.WorldBounds;
        return (x + 1) * size > map.Minimum.X && x * size < map.Maximum.X && (z + 1) * size > map.Minimum.Z && z * size < map.Maximum.Z;
    }

    /// <summary>Puts the visible patches into the steps of their distance. Returns how many exceeded the limit.</summary>
    private int Sort(Vector3 camera, in Matrix4x4 view, out int visible)
    {
        visible = _visible;
        if (_generation > 0 && _sorted == (view, _traces.Version, _cellVersion, Settings.RangeMeters)) return _skipped;
        _sorted = (view, _traces.Version, _cellVersion, Settings.RangeMeters);
        _generation++;
        foreach (var step in _steps) step.Clear();
        ViewFrustum frustum = ViewFrustum.FromViewProjection(view);
        float range = Settings.RangeMeters;
        var near = new List<(float Distance, Entry Entry)>();
        foreach (Entry entry in _cells.Values)
        {
            AxisAlignedBounds bounds = entry.Cell.Bounds;
            float distance = Vector3.Distance(camera, Vector3.Clamp(camera, bounds.Minimum, bounds.Maximum));
            if (entry.Cell.Patches.Length > 0 && distance < range && frustum.Intersects(bounds)) near.Add((distance, entry));
        }
        near.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) :
            a.Entry.Cell.Z != b.Entry.Cell.Z ? a.Entry.Cell.Z.CompareTo(b.Entry.Cell.Z) : a.Entry.Cell.X.CompareTo(b.Entry.Cell.X));
        int count = 0;
        _skipped = 0;
        const float half = GroundCoverPatch.SizeMeters / 2, radius = 3.2f;
        foreach (var (_, entry) in near)
        {
            Refresh(entry);
            foreach (ref readonly GroundCoverPatch patch in entry.Patches.AsSpan())
            {
                var middle = new Vector3(patch.Origin.X + half, (patch.Heights.X + patch.Heights.W) / 2, patch.Origin.Y + half);
                float distance = Vector3.Distance(camera, middle) - radius;
                if (distance >= range) continue;
                if (count == Settings.MaximumPatches) { _skipped++; continue; }
                count++;
                _steps[Step(distance)].Add(patch);
            }
        }
        visible = _visible = near.Count;
        return _skipped;
    }

    private int _skipped, _visible;

    internal static int Step(float distance)
    {
        int step = Steps.Length - 1;
        while (step > 0 && distance < Steps[step]) step--;
        return step;
    }

    private void Refresh(Entry entry)
    {
        if (_traces.Find(entry.Cell.X, entry.Cell.Z) is not { } traces)
        {
            if (entry.Traces != 0) (entry.Patches, entry.Traces) = (entry.Cell.Patches, 0);
            return;
        }
        if (entry.Traces == traces.Version) return;
        entry.Traces = traces.Version;
        entry.Patches = Apply(entry.Cell, traces);
    }

    internal static GroundCoverPatch[] Apply(GroundCoverCell cell, GroundCoverTraces.Cell traces)
    {
        var patches = new List<GroundCoverPatch>(cell.Patches.Length);
        foreach (GroundCoverPatch original in cell.Patches)
        {
            GroundCoverPatch patch = original;
            int x = (int)MathF.Round(patch.Origin.X / GroundCoverPatch.SizeMeters) - cell.X * GroundCoverCell.Side;
            int z = (int)MathF.Round(patch.Origin.Y / GroundCoverPatch.SizeMeters) - cell.Z * GroundCoverCell.Side;
            patch.Present &= ~traces.Bare[z * GroundCoverCell.Side + x];
            patch.Flat = traces.Flat[z * GroundCoverCell.Side + x];
            if (patch.Present != 0) patches.Add(patch);
        }
        return [.. patches];
    }

    private IGraphicsBuffer Fill(int frame, int patches, out long uploaded)
    {
        uploaded = 0;
        if (!_uploads.TryGetValue(frame, out Upload? upload)) _uploads.Add(frame, upload = new());
        if (upload.Buffer is not null && upload.Generation == _generation) return upload.Buffer;
        if (upload.Capacity < patches)
        {
            int capacity = Math.Max(MinimumPatches, (int)BitOperations.RoundUpToPowerOf2((uint)patches));
            IGraphicsBuffer larger = _graphics.CreateBuffer(new((ulong)capacity * GroundCoverPatch.Stride, GraphicsBufferMemory.Upload));
            upload.Buffer?.Dispose();
            (upload.Buffer, upload.Capacity) = (larger, capacity);
        }
        int offset = 0;
        foreach (var step in _steps)
        {
            if (step.Count > 0) upload.Buffer!.SetData<GroundCoverPatch>(CollectionsMarshal.AsSpan(step), offset);
            offset += step.Count * GroundCoverPatch.Stride;
        }
        upload.Generation = _generation;
        uploaded = offset;
        return upload.Buffer!;
    }

    public void Dispose()
    {
        _cancel.Cancel();
        foreach (var upload in _uploads.Values) upload.Buffer?.Dispose();
        foreach (var mesh in _meshes) { mesh.Vertices.Dispose(); mesh.Indices.Dispose(); }
        _uploads.Clear();
        _pipeline?.Dispose();
    }
}
