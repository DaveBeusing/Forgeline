using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Shows what lies around after a fight as small models, a fixed number of them around the place that the camera looks at.
/// The match says where they lie. build/Author-BattleLitter.py builds the models.
/// </summary>
internal sealed class BattleLitter
{
    internal const int MaximumParts = 96;
    internal const float ReachMeters = 400;
    // The choice follows the camera in steps of this length.
    private const float StepMeters = 32;
    private const uint FirstIdentity = 0xDB00_0000u;

    /// <summary>Models and their sizes in metres, in the order of <see cref="GroundMark.Variant"/>.</summary>
    internal static readonly (string AssetId, Vector3 Size)[] Models =
    [
        ("mesh.world.litter.casings", new(2.119f, 0.200f, 2.162f)),
        ("mesh.world.litter.crates", new(1.970f, 0.485f, 2.155f)),
        ("mesh.world.litter.equipment", new(1.833f, 0.322f, 1.874f)),
        ("mesh.world.litter.fittings", new(2.109f, 0.289f, 2.199f))
    ];

    private GroundMarkSnapshot? _marks;
    private (int X, int Z) _place;

    /// <summary>The same array until something changes.</summary>
    internal RenderInstance[] Parts { get; private set; } = [];

    internal void Prepare(GroundMarkSnapshot? marks, Vector3 target)
    {
        (int, int) place = ((int)MathF.Floor(target.X / StepMeters), (int)MathF.Floor(target.Z / StepMeters));
        if (ReferenceEquals(marks, _marks) && place == _place) return;
        (_marks, _place) = (marks, place);
        if (marks is null || marks.Count == 0) { Parts = []; return; }
        Vector2 middle = (new Vector2(_place.X, _place.Z) + new Vector2(.5f)) * StepMeters;
        var near = new List<(float Distance, GroundMark Mark)>();
        foreach (GroundMarkChunk chunk in marks.Chunks)
        {
            Vector2 low = new Vector2(chunk.X, chunk.Z) * GroundMarkField.ChunkSizeMeters;
            if (Vector2.Distance(Vector2.Clamp(middle, low, low + new Vector2(GroundMarkField.ChunkSizeMeters)), middle) > ReachMeters) continue;
            foreach (ref readonly GroundMark mark in chunk.Marks)
                if (mark.Kind == GroundMarkKind.Litter && Vector2.Distance(middle, new(mark.Position.X, mark.Position.Z)) is var distance && distance <= ReachMeters)
                    near.Add((distance, mark));
        }
        RenderInstance[] parts = [.. near.OrderBy(static item => item.Distance).ThenBy(static item => item.Mark.Position.X).ThenBy(static item => item.Mark.Position.Z)
            .Take(MaximumParts).Select(static item => Place(item.Mark)).DistinctBy(static part => part.Entity).OrderBy(static part => part.DebugIdentity)];
        if (!parts.AsSpan().SequenceEqual(Parts)) Parts = parts;
    }

    internal void Clear() { _marks = null; Parts = []; }

    private static RenderInstance Place(in GroundMark mark)
    {
        (string asset, Vector3 size) = Models[mark.Variant % Models.Length];
        // The number belongs to the place, so the same things keep it when others come or go.
        uint place = ((uint)(int)MathF.Floor(mark.Position.X * 4) * 73_856_093u) ^ ((uint)(int)MathF.Floor(mark.Position.Z * 4) * 19_349_663u);
        place ^= place >> 13; place *= 0x5bd1e995; place ^= place >> 15;
        uint identity = FirstIdentity + (place & 0xFF_FFFF);
        Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (place >> 8 & 255) / 256f * MathF.Tau);
        Vector3 axis = Vector3.Cross(Vector3.UnitY, mark.Normal);
        // Lies along the slope.
        Quaternion lean = axis.LengthSquared() < 1e-8f ? Quaternion.Identity
            : Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(mark.Normal.Y, -1, 1)));
        return new(new EntityId(identity, 1), new(mark.Position, lean * turn, size), new(5000u + (uint)WorldVisualId.PropRock),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, identity,
            WorldFeature: new(WorldVisualId.PropRock, WorldPresentationKind.Prop, default, Inspectable: false))
            { Decoration = new(0x5E00_0000_0000_0000UL + identity, asset, 0, 1) };
    }
}
