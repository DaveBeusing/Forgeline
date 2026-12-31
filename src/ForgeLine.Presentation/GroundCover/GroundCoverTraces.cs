using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>
/// What a match does to the ground cover. Buildings, roads and craters remove it, vehicles press it down. Traces stay
/// for the whole match and only come from things that the player has been shown. Nothing here affects the simulation.
/// </summary>
internal sealed class GroundCoverTraces
{
    /// <summary>Bounds the memory to about 9 MB. Later traces on untouched ground are then ignored.</summary>
    internal const int MaximumCells = 8_192;
    private const int Side = GroundCoverCell.Side, Squares = GroundCoverPatch.Squares;
    private const float StepMeters = .75f, MarginMeters = .4f, CraterShare = .6f, BurntShare = .85f;

    internal sealed class Cell
    {
        internal readonly ulong[] Bare = new ulong[Side * Side], Flat = new ulong[Side * Side];
        internal int Version;
    }

    private readonly Dictionary<(int X, int Z), Cell> _cells = [];
    private readonly Dictionary<EntityId, RenderTransform> _known = [];
    private readonly Dictionary<(int, int), GroundMarkChunk> _marks = [];
    private PresentationSnapshot? _snapshot;

    /// <summary>Changes whenever any trace is added.</summary>
    internal int Version { get; private set; }

    internal Cell? Find(int x, int z) => _cells.GetValueOrDefault((x, z));

    internal void Observe(PresentationSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, _snapshot)) return;
        if (_snapshot is not null && _snapshot.SessionId != snapshot.SessionId)
        {
            _cells.Clear(); _known.Clear(); _marks.Clear(); Version++;
        }
        _snapshot = snapshot;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            bool vehicle = IsVehicle(instance);
            if (!vehicle && !IsBare(instance)) continue;
            if (_known.TryGetValue(instance.Entity, out RenderTransform known) && (vehicle
                ? Vector3.DistanceSquared(known.Position, instance.Transform.Position) < StepMeters * StepMeters
                : known == instance.Transform)) continue;
            _known[instance.Entity] = instance.Transform;
            Add(Footprint(instance.Transform, vehicle ? 0 : MarginMeters), vehicle);
        }
        foreach (GroundMarkChunk chunk in snapshot.GroundMarks.Chunks)
        {
            if (_marks.TryGetValue((chunk.X, chunk.Z), out GroundMarkChunk? seen) && ReferenceEquals(seen, chunk)) continue;
            _marks[(chunk.X, chunk.Z)] = chunk;
            foreach (ref readonly GroundMark mark in chunk.Marks) Add(mark);
        }
    }

    internal static GroundFootprint Footprint(in RenderTransform transform, float margin)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, transform.Rotation);
        return new(new(transform.Position.X, transform.Position.Z), MathF.Abs(transform.Scale.X) / 2 + margin,
            MathF.Abs(transform.Scale.Z) / 2 + margin, MathF.Atan2(ahead.X, ahead.Z));
    }

    internal void Add(GroundFootprint footprint, bool flat) => Add(footprint.Center, footprint.Extent, footprint.Contains, flat);

    private void Add(in GroundMark mark)
    {
        for (int bowl = mark.IsDouble ? 1 : 0; bowl >= 0; bowl--)
        {
            Vector2 center = mark.Bowl(bowl);
            float radius = mark.RadiusMeters;
            Add(center, new(radius), point => Vector2.DistanceSquared(point, center) <= radius * radius, flat: true);
            if (mark.Kind is not (GroundMarkKind.Crater or GroundMarkKind.Burnt)) return;
            float bare = radius * (mark.Kind == GroundMarkKind.Burnt ? BurntShare : CraterShare);
            Add(center, new(bare), point => Vector2.DistanceSquared(point, center) <= bare * bare, flat: false);
        }
    }

    private void Add(Vector2 center, Vector2 extent, Func<Vector2, bool> contains, bool flat)
    {
        const float square = GroundCoverPatch.SquareMeters;
        const int cellSquares = Side * Squares;
        int minX = (int)MathF.Floor((center.X - extent.X) / square), maxX = (int)MathF.Floor((center.X + extent.X) / square);
        int minZ = (int)MathF.Floor((center.Y - extent.Y) / square), maxZ = (int)MathF.Floor((center.Y + extent.Y) / square);
        for (int cellZ = Floor(minZ, cellSquares); cellZ <= Floor(maxZ, cellSquares); cellZ++)
        for (int cellX = Floor(minX, cellSquares); cellX <= Floor(maxX, cellSquares); cellX++)
        {
            _cells.TryGetValue((cellX, cellZ), out Cell? cell);
            if (cell is null && _cells.Count == MaximumCells) continue;
            bool changed = false;
            for (int z = Math.Max(minZ, cellZ * cellSquares); z <= Math.Min(maxZ, cellZ * cellSquares + cellSquares - 1); z++)
            for (int x = Math.Max(minX, cellX * cellSquares); x <= Math.Min(maxX, cellX * cellSquares + cellSquares - 1); x++)
            {
                if (!contains(new((x + .5f) * square, (z + .5f) * square))) continue;
                if (cell is null) _cells.Add((cellX, cellZ), cell = new());
                int localX = x - cellX * cellSquares, localZ = z - cellZ * cellSquares;
                ref ulong bits = ref (flat ? cell.Flat : cell.Bare)[localZ / Squares * Side + localX / Squares];
                ulong bit = 1UL << localZ % Squares * Squares + localX % Squares;
                changed |= (bits & bit) == 0;
                bits |= bit;
            }
            if (changed) { cell!.Version++; Version++; }
        }
    }

    private static int Floor(int value, int size) => value >= 0 ? value / size : -((size - 1 - value) / size);

    internal static bool IsVehicle(in InstanceCore instance) =>
        instance.UnitFeature is { IsSpecified: true, IsAirborne: false } && !UnitRoles.IsInfantry(instance.UnitFeature.Unit);

    internal static bool IsBare(in InstanceCore instance) => instance.BuildingFeature.IsSpecified || instance.InfrastructureFeature.IsSpecified ||
        instance.ConveyorFeature.State is not null || instance.WorldFeature.Kind == WorldPresentationKind.ResourceDeposit;
}
