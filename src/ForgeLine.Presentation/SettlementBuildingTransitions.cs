using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal readonly record struct SettlementBuildingTransition(int ObjectIndex, RenderInstance Standing, float AgeSeconds);

/// <summary>Camera-owned admission from immutable knowledge. Discovery, restore and observer recreation cannot restart effects.</summary>
internal sealed class SettlementBuildingTransitions
{
    internal const int MaximumCollapses = 16, MaximumFires = 8;
    internal const int MaximumParticleOverlays = MaximumCollapses * 4 + MaximumFires * 2;
    internal const float CollapseSeconds = 3.2f, FireSeconds = 18;
    private ChunkDecorationSnapshot? _source;
    private SimulationSessionId _session;
    private FactionId _faction;
    private ulong _firstTick, _lastTick;
    private readonly Dictionary<int, RenderInstance> _standing = [];
    private readonly PriorityQueue<Candidate, (float Distance, int Object)> _collapseCandidates = new(MaximumCollapses);
    private readonly PriorityQueue<Candidate, (float Distance, int Object)> _fireCandidates = new(MaximumFires);
    private readonly PriorityQueue<Candidate, (float Distance, int Object)> _scorchCandidates = new(32);
    private readonly HashSet<int> _kept = [];
    private readonly record struct Candidate(int Object, float Age, float Distance);

    internal SettlementBuildingTransition[] Collapses { get; private set; } = [];
    internal SettlementBuildingTransition[] Fires { get; private set; } = [];
    internal SettlementBuildingTransition[] Scorches { get; private set; } = [];

    internal void Prepare(PresentationSnapshot snapshot, Vector3 camera, bool animate)
    {
        SettlementBuildingKnowledgeSnapshot? knowledge = snapshot.SettlementDamage;
        ChunkDecorationSnapshot? source = snapshot.ChunkDecorations;
        if (knowledge is null || source is null)
        {
            Reset(); return;
        }
        if (!ReferenceEquals(source, _source) || snapshot.SessionId != _session || knowledge.Faction != _faction || snapshot.Tick.Value < _lastTick)
        {
            Reset(); _source = source; _session = snapshot.SessionId; _faction = knowledge.Faction; _firstTick = snapshot.Tick.Value;
        }
        _lastTick = snapshot.Tick.Value;
        _collapseCandidates.Clear(); _fireCandidates.Clear(); _scorchCandidates.Clear();
        if (!animate) { Collapses = []; Fires = []; Scorches = []; return; }
        for (int number = 0; number < knowledge.Buildings.Count; number++)
        {
            KnownSettlementBuilding building = knowledge.Buildings[number];
            if ((uint)building.ObjectIndex >= source.Settlement.Objects.Count) continue;
            SettlementObject item = source.Settlement.Objects[building.ObjectIndex];
            float distance = Vector3.DistanceSquared(new Vector3(item.X, item.Y, item.Z) / 1000, camera);
            if (building.Stage is SettlementBuildingStage.Ruined or SettlementBuildingStage.Rubble)
                Offer(_scorchCandidates, 32, new(building.ObjectIndex, 0, distance));
            if (building.WitnessedAtTick is not { } witnessed || witnessed <= _firstTick || witnessed > snapshot.Tick.Value) continue;
            float age = (float)((snapshot.Tick.Value - witnessed) * snapshot.TickDuration.TotalSeconds);
            bool collapse = building.Stage == SettlementBuildingStage.Rubble && age < CollapseSeconds;
            bool fire = building.Stage == SettlementBuildingStage.Ruined && age < FireSeconds;
            if (!collapse && !fire) continue;
            if (!CurrentlyVisible(snapshot, item)) continue;
            if (collapse) Offer(_collapseCandidates, MaximumCollapses, new(building.ObjectIndex, age, distance));
            if (fire) Offer(_fireCandidates, MaximumFires, new(building.ObjectIndex, age, distance));
        }
        Collapses = Nearest(_collapseCandidates);
        Fires = Nearest(_fireCandidates);
        Scorches = Nearest(_scorchCandidates);

        // Most pictures show no damage at all and must not allocate anything.
        if (_standing.Count == 0) return;
        _kept.Clear();
        foreach (var value in Collapses.Concat(Fires).Concat(Scorches)) _kept.Add(value.ObjectIndex);
        foreach (int key in _standing.Keys.Where(key => !_kept.Contains(key)).ToArray()) _standing.Remove(key);

        SettlementBuildingTransition[] Nearest(PriorityQueue<Candidate, (float Distance, int Object)> candidates)
        {
            if (candidates.Count == 0) return [];
            var result = new List<SettlementBuildingTransition>(candidates.Count);
            foreach (var value in candidates.UnorderedItems.Select(item => item.Element).OrderBy(value => value.Distance).ThenBy(value => value.Object))
                if (TryStanding(value.Object, out RenderInstance standing)) result.Add(new(value.Object, standing, value.Age));
            return [.. result];
        }
    }

    private static void Offer(PriorityQueue<Candidate, (float Distance, int Object)> candidates, int maximum, Candidate value)
    {
        // The smallest priority is the farthest candidate, with larger identities losing equal-distance ties.
        var priority = (-value.Distance, -value.Object);
        if (candidates.Count < maximum) candidates.Enqueue(value, priority);
        else candidates.EnqueueDequeue(value, priority);
    }

    private bool TryStanding(int objectIndex, out RenderInstance standing)
    {
        if (_standing.TryGetValue(objectIndex, out standing)) return true;
        if ((uint)objectIndex >= _source!.Settlement.Objects.Count) return false;
        SettlementObject item = _source.Settlement.Objects[objectIndex];
        var coordinate = new ChunkCoordinate(item.X / 256_000, item.Z / 256_000);
        foreach (var chunk in _source.Chunks)
        {
            if (chunk.Coordinate != coordinate) continue;
            for (int index = 0; index < chunk.Instances.Length; index++)
            {
                ref readonly ScatterInstance instance = ref chunk.Instances[index];
                if (instance.StableId != SettlementDecoration.BuildingIdentity(objectIndex)) continue;
                standing = ChunkDecorationResidency.Describe(chunk, instance, chunk.FirstOrdinal + (uint)index, _source.Season);
                _standing.Add(objectIndex, standing); return true;
            }
        }
        return false;
    }

    private void Reset()
    {
        _source = null; _standing.Clear(); Collapses = []; Fires = []; Scorches = []; _firstTick = _lastTick = 0;
        _collapseCandidates.Clear(); _fireCandidates.Clear(); _scorchCandidates.Clear(); _kept.Clear();
    }

    internal void Clear() => Reset();

    private static bool CurrentlyVisible(PresentationSnapshot snapshot, SettlementObject item)
    {
        FactionIntelligenceSnapshot? sight = snapshot.Intelligence;
        if (sight is null || sight.Faction != snapshot.SettlementDamage!.Faction || sight.Tick != snapshot.Tick) return false;
        SettlementModel model = SettlementCatalog.Models[item.Model];
        float angle = item.YawCentidegrees * MathF.PI / 18000;
        float c = MathF.Abs(MathF.Cos(angle)), s = MathF.Abs(MathF.Sin(angle));
        float u = model.Width * item.ScalePermille / 2_000_000f, v = model.Depth * item.ScalePermille / 2_000_000f;
        float x = item.X / 1000f, z = item.Z / 1000f;
        int minX = (int)MathF.Floor((x - u * c - v * s) / sight.CellSizeMeters);
        int maxX = (int)MathF.Floor(MathF.BitDecrement(x + u * c + v * s) / sight.CellSizeMeters);
        int minZ = (int)MathF.Floor((z - u * s - v * c) / sight.CellSizeMeters);
        int maxZ = (int)MathF.Floor(MathF.BitDecrement(z + u * s + v * c) / sight.CellSizeMeters);
        // Both dense and sparse captures are ordered by cell. Read the immutable values directly: no extra grid owner.
        for (int row = minZ; row <= maxZ; row++) for (int column = minX; column <= maxX; column++)
        {
            var cell = new VisibilityCellCoordinate(column, row);
            int low = 0, high = sight.Cells.Count - 1;
            bool visible = false;
            while (low <= high)
            {
                int middle = (low + high) >> 1;
                VisibilityCellSnapshot candidate = sight.Cells[middle];
                int order = candidate.Cell.CompareTo(cell);
                if (order == 0) { visible = candidate.State == IntelligenceState.Visible; break; }
                if (order < 0) low = middle + 1; else high = middle - 1;
            }
            if (!visible) return false;
        }
        return true;
    }

    internal RenderInstance[] CaptureCollapseParts()
    {
        if (Collapses.Length == 0 && Scorches.Length == 0) return [];
        var result = new List<RenderInstance>(MaximumCollapses * 4);
        foreach (var collapse in Collapses)
        {
            RenderInstance standing = collapse.Standing;
            string originalAsset = standing.Decoration.MeshAssetId!;
            int count = SettlementBuildingDamageCatalog.CollapseSections(originalAsset);
            for (int section = 0; section < count; section++)
            {
                uint identity = 0xD900_0000u + (uint)collapse.ObjectIndex * 4 + (uint)section;
                result.Add(standing with { Transform = SectionPose(standing.Transform, section, count, collapse.AgeSeconds),
                    Entity = new EntityId(identity, 1),
                    DebugIdentity = identity,
                    Decoration = standing.Decoration with { StableId = 0x5F00_0000_0000_0000UL + identity,
                        MeshAssetId = SettlementBuildingDamageCatalog.SectionAssetFor(originalAsset, section),
                        Tint = standing.Decoration.Tint * .72f, HasTransformMotion = true } });
            }
        }
        foreach (var scorch in Scorches)
        {
            RenderInstance standing = scorch.Standing;
            uint identity = 0xDA00_0000u + (uint)scorch.ObjectIndex;
            float width = Math.Clamp(standing.Transform.Scale.X * 1.3f, 4, 32), depth = Math.Clamp(standing.Transform.Scale.Z * 1.3f, 4, 32);
            result.Add(new(new EntityId(identity, 1), new(standing.Transform.Position + Vector3.UnitY * .035f, standing.Transform.Rotation, new(width, .05f, depth)),
                new(5000u + (uint)WorldVisualId.DecalScorchMark), RenderMaterialHandle.Default, RenderVisibilityMask.World, identity,
                WorldFeature: new(WorldVisualId.DecalScorchMark, WorldPresentationKind.Decal, default, false),
                DecalFeature: new(DecalKind.Scorch, .45f)));
        }
        return [.. result];
    }

    internal RenderInstance[] CaptureParticleEffects(PresentationSnapshot snapshot, bool reduced = false)
    {
        if (Collapses.Length == 0 && Fires.Length == 0) return [];
        var result = new List<RenderInstance>(MaximumParticleOverlays);
        foreach (var collapse in Collapses.Take(reduced ? 4 : MaximumCollapses))
            for (int edge = 0; edge < (reduced ? 1 : 4); edge++)
            {
                Vector3 size = collapse.Standing.Transform.Scale;
                Vector3 local = edge switch { 0 => new(-size.X * .45f, .3f, 0), 1 => new(size.X * .45f, .3f, 0),
                    2 => new(0, .3f, -size.Z * .45f), _ => new(0, .3f, size.Z * .45f) };
                Add(collapse, VfxEffectKind.DestructionDustCloud, (uint)edge, Vector3.Transform(local, collapse.Standing.Transform.Rotation));
            }
        foreach (var fire in Fires.Take(reduced ? 2 : MaximumFires))
        {
            Add(fire, VfxEffectKind.DestructionPersistentFire, 1, Vector3.UnitY);
            Add(fire, VfxEffectKind.DestructionSmokePlume, 2, Vector3.UnitY * MathF.Max(2, fire.Standing.Transform.Scale.Y * .4f));
        }
        return [.. result];

        void Add(SettlementBuildingTransition value, VfxEffectKind kind, uint layer, Vector3 offset)
        {
            VfxPresentationDefinition definition = VfxPresentationCatalog.Get(kind);
            uint identity = 0xDB00_0000u + (uint)value.ObjectIndex * 4 + layer;
            ulong witnessed = snapshot.SettlementDamage!.Get(value.ObjectIndex).WitnessedAtTick!.Value;
            float extent = Math.Clamp(MathF.Max(value.Standing.Transform.Scale.X, value.Standing.Transform.Scale.Z) * .22f, 2, 8);
            Vector3 scale = definition.BaseScale * (extent / 3);
            result.Add(new(new EntityId(identity, 1), new(value.Standing.Transform.Position + offset, Quaternion.Identity, scale),
                new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, identity,
                VfxFeature: new(kind, identity, 1, true, witnessed)));
        }
    }

    internal static RenderTransform SectionPose(in RenderTransform original, int section, int count, float ageSeconds)
    {
        float delay = count > 1 ? section * .35f : 0;
        float progress = Math.Clamp((ageSeconds - delay) / (CollapseSeconds - (count - 1) * .35f), 0, 1);
        float fall = progress * progress;
        float reach = MathF.Max(MathF.Abs(original.Scale.X), MathF.Abs(original.Scale.Z)) * .1f;
        return original with { Position = original.Position - Vector3.UnitY * (MathF.Abs(original.Scale.Y) + 2 + reach) * fall,
            Rotation = Quaternion.Normalize(original.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .08f * fall)) };
    }
}
