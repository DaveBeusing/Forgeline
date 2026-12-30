using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;

namespace ForgeLine.Presentation;

public readonly record struct TargetMarkView(EntityId Target, Vector3 Position);

/// <summary>The enemies that own observers mark. The other side never learns about it.</summary>
public sealed record TargetMarkSnapshot(IReadOnlyList<TargetMarkView> Targets)
{
    private const float RadiusMeters = 7.0f;
    private const float LiftMeters = 0.6f;
    internal static readonly Vector4 Color = new(1.0f, .62f, .16f, .95f);

    public static TargetMarkSnapshot Empty { get; } = new([]);

    internal static TargetMarkSnapshot Capture(FactionIntelligenceStore intelligence, PlayerId player)
    {
        List<TargetMarkView>? targets = null;
        foreach (TargetMark mark in intelligence.Marks)
            if (mark.Faction.Value == player.Value) (targets ??= []).Add(new(mark.Target, mark.Position));
        return targets is null ? Empty : new(targets);
    }

    /// <summary>Whether shots at this place come down closer because of a mark.</summary>
    public bool Covers(Vector3 place) => Targets.Any(target =>
        Vector2.DistanceSquared(new(target.Position.X, target.Position.Z), new(place.X, place.Z)) <= TargetMarker.RadiusMeters * TargetMarker.RadiusMeters);

    /// <summary>A cross-hair on the ground: a circle that four short lines cut.</summary>
    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (TargetMarkView target in Targets)
        {
            Vector3 middle = target.Position + Vector3.UnitY * LiftMeters;
            draw.Circle(middle, RadiusMeters, Color, 28);
            foreach (Vector3 way in (ReadOnlySpan<Vector3>)[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ])
                draw.Line(middle + way * (RadiusMeters * .6f), middle + way * (RadiusMeters * 1.4f), Color);
        }
    }
}
