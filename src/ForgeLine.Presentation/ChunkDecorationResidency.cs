using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.RenderContracts;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct ChunkDecorationRenderSettings
{
    public ChunkDecorationRenderSettings() { }
    public int MaximumResidentChunks { get; init; } = 32;
    public int MaximumResidentInstances { get; init; } = 65_536;
    public int MaximumAdmissionsPerPrepare { get; init; } = 32;
    /// <summary>Holds every chunk of the largest map, for cameras that can show all of it at once.</summary>
    public static ChunkDecorationRenderSettings WholeMap => new()
    { MaximumResidentChunks = ChunkDecorationSnapshot.MaximumChunks, MaximumAdmissionsPerPrepare = ChunkDecorationSnapshot.MaximumChunks };
    /// <summary>Where this cover grows plants, the crop models become the low ground of the field.</summary>
    public GroundCoverSettings GroundCover { get; init; }
    public void Validate()
    {
        if (MaximumResidentChunks is < 1 or > ChunkDecorationSnapshot.MaximumChunks || MaximumResidentInstances is < 1 or > 65_536 ||
            MaximumAdmissionsPerPrepare is < 1 or > ChunkDecorationSnapshot.MaximumChunks)
            throw new ArgumentOutOfRangeException(nameof(MaximumResidentChunks));
    }
}

public readonly record struct ChunkDecorationDiagnostics(int SourceChunks, int SourceInstances, int RequiredChunks,
    int CandidateInstances, int ResidentChunks, int ResidentInstances, int Admissions, int Evictions,
    long ResidentInstanceBytes, double PreparationMilliseconds)
{
    public InstanceRenderDiagnostics Render { get; init; }
    public long UploadBytes { get; init; }
    /// <summary>All views of the picture together.</summary>
    public long FrameUploadBytes { get; init; }
    public long InstanceBufferBytes { get; init; }
    public double CullingAndAdmissionMilliseconds { get; init; }
    public double UploadPackingMilliseconds { get; init; }
    public long SnapshotInstanceBytes { get; init; }
    public double SubmissionMilliseconds { get; init; }
    public ForgeLine.Presentation.RenderSubmission.SubmissionWorkMetrics Work { get; init; }
    public InstanceRenderDiagnostics Shadow { get; init; }
    public RuntimeMaterialDiagnostics SharedAssets { get; init; }
    public int SettlementInstances { get; init; }
    public InstanceRenderDiagnostics SettlementRender { get; init; }
    public InstanceRenderDiagnostics SettlementShadow { get; init; }
    public long SettlementInstanceBufferBytes { get; init; }
    public RuntimeMaterialDiagnostics SettlementAssets { get; init; }
}

internal sealed class ChunkDecorationResidency
{
    private sealed record Entry(RenderInstance[] Instances, ulong Use, ulong BuildingRevision);
    private readonly Dictionary<ChunkCoordinate, Entry> _resident = [];
    private ChunkDecorationSnapshot? _snapshot;
    private object? _removed;
    private FactionId? _buildingFaction;
    private SimulationSessionId _session;
    private ulong _use;
    // The renderer sizes every item itself, so a resident set may hold more than the zoom needs.
    // Up to this many items the reserve is cheap, and most zoom steps do not rebuild the set.
    internal const int ReserveInstances = 20_000;
    internal RenderWorld World { get; } = new();
    internal bool HasShadowCasters { get; private set; }
    internal ChunkDecorationDiagnostics Diagnostics { get; private set; }
    internal bool Prepared { get; private set; }
    private Matrix4x4 _view;
    private GraphicsShadowCascades? _shadow;
    private int _width, _height;
    private int _level;

    internal void Prepare(ChunkDecorationSnapshot snapshot, SimulationSessionId session, RtsCamera camera,
        in RenderPreparationRequest request, ChunkDecorationRenderSettings settings, SceneryRemovals? removals = null,
        SettlementBuildingKnowledgeSnapshot? buildings = null)
    {
        settings.Validate();
        if (request.Width < 1 || request.Height < 1) throw new ArgumentOutOfRangeException(nameof(request));
        var watch = Stopwatch.StartNew();
        Matrix4x4 view = camera.GetMatrices(request.Width, request.Height).ViewProjection;
        ViewFrustum frustum = ViewFrustum.FromViewProjection(view);
        GraphicsShadowCascades shadow = request.Shadow.GetValueOrDefault();
        var lightViews = new ViewFrustum[request.Shadow?.Count ?? 0];
        for (int i = 0; i < lightViews.Length; i++) lightViews[i] = ViewFrustum.FromViewProjection(shadow[i].ViewProjection);
        // Ground without scenery may lie a little lower.
        float lowestGround = lightViews.Length == 0 || snapshot.Chunks.Length == 0 ? 0 : snapshot.Chunks.Min(c => c.Bounds.Minimum.Y) - 20;
        int level = ChunkDecorationChunk.DetailLevel(snapshot.DetailShare(camera));
        var required = snapshot.Chunks.Where(c => c.Count(level) > 0 &&
            (frustum.Intersects(c.Bounds) || c.HasShadowCasters && lightViews.Any(light => light.Intersects(c.Bounds)) &&
                DirectionalShadowProjection.ShadowReaches(frustum, shadow[0].ViewProjection, c.Bounds, lowestGround))).ToArray();
        int candidates = Population(level);
        // Gameplay may look across a whole map. It thins scenery evenly rather than failing;
        // fixed reference views keep the strict budget.
        while (camera.Settings.Overview is not null && candidates > settings.MaximumResidentInstances && level > 1)
        {
            level--;
            candidates = Population(level);
        }
        if (camera.Settings.Overview is not null && candidates > settings.MaximumResidentInstances)
        {
            // Even the thinnest level of a very large map is too much. The chunks around the camera stay.
            Vector3 target = camera.Target;
            int left = settings.MaximumResidentInstances;
            required = [.. required.OrderBy(c => Vector3.DistanceSquared((c.Bounds.Minimum + c.Bounds.Maximum) * .5f, target))
                .TakeWhile(c => (left -= c.Count(level)) >= 0)];
            candidates = Population(level);
        }
        bool replaced = !ReferenceEquals(snapshot, _snapshot) || session != _session || !ReferenceEquals(removals?.State, _removed) ||
            buildings?.Faction != _buildingFaction;
        if (level > 0)
        {
            int reserve = Math.Min(ReserveInstances, settings.MaximumResidentInstances);
            if (!replaced && _level >= level && Population(_level) <= Math.Max(reserve, candidates)) level = _level;
            else while (level < ChunkDecorationChunk.DetailLevels && Population(level + 1) <= reserve) level++;
            candidates = Population(level);
        }
        bool changed = replaced || level != _level;
        int admissions = required.Count(c => changed || !_resident.TryGetValue(c.Coordinate, out var entry) ||
            entry.BuildingRevision != (buildings?.ChunkRevision(c.Coordinate) ?? 0));
        if (required.Length > settings.MaximumResidentChunks || candidates > settings.MaximumResidentInstances ||
            admissions > settings.MaximumAdmissionsPerPrepare)
            throw new InvalidOperationException("Visible decoration exceeds the chunk, instance or admission budget; increase the explicit budget before recording.");
        // Budget rejection leaves the prior generation/cache intact.
        Prepared = false;
        int evictions = changed ? _resident.Count : 0;
        if (changed) { _resident.Clear(); _snapshot = snapshot; _session = session; _level = level; _removed = removals?.State; _buildingFaction = buildings?.Faction; }
        // A stage change invalidates only its owning chunks, including chunks that are not currently visible.
        foreach (var pair in _resident.Where(p => p.Value.BuildingRevision != (buildings?.ChunkRevision(p.Key) ?? 0)).ToArray())
            _resident.Remove(pair.Key);
        _use++;
        var keys = required.Select(c => c.Coordinate).ToHashSet();
        int newInstances = required.Where(c => !_resident.ContainsKey(c.Coordinate)).Sum(c => c.Count(level));
        foreach (var pair in _resident.Where(p => !keys.Contains(p.Key)).OrderBy(p => p.Value.Use)
            .ThenBy(p => p.Key.Z).ThenBy(p => p.Key.X).ToArray())
        {
            if (_resident.Count + admissions <= settings.MaximumResidentChunks &&
                _resident.Values.Sum(e => e.Instances.Length) + newInstances <= settings.MaximumResidentInstances) break;
            _resident.Remove(pair.Key); evictions++;
        }
        foreach (var chunk in required)
        {
            if (_resident.TryGetValue(chunk.Coordinate, out var prior)) _resident[chunk.Coordinate] = prior with { Use = _use };
            else _resident.Add(chunk.Coordinate, new(Expand(snapshot, chunk, level, removals, buildings), _use,
                buildings?.ChunkRevision(chunk.Coordinate) ?? 0));
        }
        if (changed || admissions > 0 || evictions > 0)
        {
            // Never publish into the gameplay snapshot or its picking/intelligence indices.
            var instances = new RenderInstance[_resident.Values.Sum(e => e.Instances.Length)];
            int offset = 0;
            foreach (var pair in _resident.OrderBy(p => p.Key.Z).ThenBy(p => p.Key.X))
            {
                pair.Value.Instances.CopyTo(instances, offset);
                offset += pair.Value.Instances.Length;
            }
            World.Replace(new(new SimulationTick(_use), TimeSpan.Zero, 0, instances, sessionId: session));
            HasShadowCasters = instances.Any(ChunkDecorationChunk.CastsShadow);
        }
        _view = view; _width = request.Width; _height = request.Height;
        _shadow = request.Shadow;
        Prepared = true;
        int Population(int detail) => required.Sum(c => c.Count(detail));
        int residentCount = _resident.Values.Sum(e => e.Instances.Length);
        Diagnostics = new(snapshot.ChunkCount, snapshot.InstanceCount, required.Length, candidates, _resident.Count,
            residentCount, admissions, evictions, (long)residentCount * Unsafe.SizeOf<RenderInstance>(), watch.Elapsed.TotalMilliseconds)
            { SnapshotInstanceBytes = (long)(World.InstanceCount + (World.PreviousSnapshot?.InstanceCount ?? 0)) * Unsafe.SizeOf<RenderInstance>() };
    }

    internal void AssertPrepared(RtsCamera camera, int width, int height, GraphicsDirectionalShadowFrame? shadow)
    {
        if (!Prepared || width != _width || height != _height || camera.GetMatrices(width, height).ViewProjection != _view ||
            shadow is { } frame && !(_shadow is { } prepared && prepared.Shows(frame.ViewProjection)))
            throw new InvalidOperationException("Prepare decoration for this camera, viewport and shadow before recording.");
    }

    private static RenderInstance[] Expand(ChunkDecorationSnapshot snapshot, ChunkDecorationChunk chunk, int level, SceneryRemovals? removals,
        SettlementBuildingKnowledgeSnapshot? buildings)
    {
        var result = new RenderInstance[chunk.Count(level)];
        int written = 0, number = chunk.Number;
        for (int index = 0; index < chunk.Instances.Length; index++)
        {
            ref readonly var item = ref chunk.Instances[index];
            if (!ChunkDecorationChunk.IncludedAt(level, item) || removals?.Contains(number, index) == true) continue;
            RenderInstance original = Describe(chunk, item, chunk.FirstOrdinal + (uint)index, snapshot.Season);
            if (removals?.RestOf(number, index) is { Fate: not SceneryFate.Stands } rest)
                original = SceneryRuins.Lay(SceneryRuins.Replace(original, rest.Fate, item.ScalePermille / 1000f), rest);
            result[written++] = SettlementBuildingDamageRendering.Project(original, snapshot.Settlement, buildings);
        }
        if (written < result.Length) Array.Resize(ref result, written);
        return result;
    }

    /// <summary>What one item of a chunk looks like.</summary>
    internal static RenderInstance Describe(ChunkDecorationChunk chunk, in ScatterInstance item, uint ordinal, ForestSeason season)
    {
        var species = chunk.Species[item.SpeciesIndex]; var transform = chunk.Transform(item);
        string asset = species.AssetId;
        float pivot = species.PivotHeightPermille / 1000f;
        if (ForestPalette.Replacement(asset, VegetationRenderSettings.Rank(item.StableId), out bool planted) is { } plant) { asset = plant; if (planted && season == ForestSeason.Summer) season = ForestSeason.Autumn; }
        float height = transform.SizeMeters.Y;
        if (season == ForestSeason.Dry)
        {
            (asset, float share) = ForestPalette.InDryLand(asset, VegetationRenderSettings.Rank(item.StableId));
            height *= share;
        }
        if (ForestCatalog.Find(asset) is { } model)
        {
            transform = transform with { SizeMeters = ForestPalette.Size(model, height) };
            pivot = ForestPalette.PivotHeight(model);
        }
        WorldVisualId visual = species.Classification switch
        {
            ScatterClassification.Tree => species.AssetId.Contains("broadleaf", StringComparison.Ordinal) ? WorldVisualId.VegetationBroadleaf : WorldVisualId.VegetationConifer,
            ScatterClassification.Shrub => WorldVisualId.VegetationScrub,
            ScatterClassification.Grass => WorldVisualId.VegetationGrassClump,
            _ => WorldVisualId.PropRock
        };
        WorldPresentationKind kind = ForestCatalog.Find(asset)?.Plant != ForestPlant.Stump && species.Classification is ScatterClassification.Tree or ScatterClassification.Shrub or ScatterClassification.Grass
            ? WorldPresentationKind.Vegetation : WorldPresentationKind.Prop;
        return new(default, new(transform.PositionMeters,
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, transform.YawDegrees * MathF.PI / 180), transform.SizeMeters),
            new(5000u + (uint)visual), RenderMaterialHandle.Default, RenderVisibilityMask.World, ordinal,
            WorldFeature: new(visual, kind, default, Inspectable: false))
            { Decoration = new(item.StableId, asset, pivot, transform.TintMultiplier,
                item.Classification == ScatterClassification.Landmark) { Season = season, IsCrop = SettlementDecoration.IsCrop(species.AssetId), IsField = SettlementDecoration.IsField(species.AssetId),
                IsSettlement = species.AssetId.StartsWith(SettlementCatalog.AssetPrefix, StringComparison.Ordinal) } };
    }
}
