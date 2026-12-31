using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own unit that breaks radio links.</summary>
public readonly record struct JammerView(EntityId Unit, Vector3 Place, float RadiusMeters, JammerStatus Status, bool Selected);

/// <summary>Something in the air or a team whose link is broken.</summary>
/// <param name="Own">It belongs to the player. The others are drones of the enemy that the player sees.</param>
public readonly record struct JammedView(EntityId Unit, Vector3 Place, bool Own);

/// <summary>How far the own jammers reach and whose links they break. Of a hostile jammer the player only sees the effect on own units.</summary>
public sealed record JammingSnapshot(IReadOnlyList<JammerView> Jammers, IReadOnlyList<JammedView> Jammed)
{
    private const int Segments = 72;
    private const float LiftMeters = 0.6f;
    private const float MarkHeightMeters = 3.0f;
    private const float MarkSizeMeters = 1.8f;
    internal static readonly Vector4 FieldColor = new(.78f, .52f, .96f, .8f), WaitingColor = new(.78f, .52f, .96f, .35f), BrokenColor = new(.95f, .72f, .3f, .95f);

    public static JammingSnapshot Empty { get; } = new([], []);

    public bool IsEmpty => Jammers.Count + Jammed.Count == 0;

    internal static JammingSnapshot Capture(EntityRegistry entities, PlayerId player, IReadOnlyList<EntityId> selected, Func<EntityId, bool> isVisible)
    {
        if (entities.GetComponentCount<Jammer>() == 0) return Empty;
        List<JammerView>? jammers = null;
        List<JammedView>? jammed = null;
        foreach (EntityId unit in entities.Query<Jammer, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            Jammer jammer = entities.GetComponent<Jammer>(unit);
            bool chosen = selected.Contains(unit);
            if (!Owned(entities, unit, player) || !chosen && !jammer.IsActive) continue;
            (jammers ??= []).Add(new(unit, entities.GetComponent<WorldTransform>(unit).Position, jammer.Setup.RadiusMeters, jammer.Status, chosen));
        }

        foreach (EntityId unit in entities.Query<Jammed>(QueryIterationOrder.StableByEntityIndex))
        {
            // A missile is gone before anybody could read a mark, and its shooter is told by a message.
            if (entities.HasComponent<GuidedMissile>(unit) || !DroneRules.TryPlaceOf(entities, unit, out Vector3 place)) continue;
            bool own = Owned(entities, unit, player);
            // A hostile team keeps what it cannot do to itself.
            if (own || entities.HasComponent<AirMovementState>(unit) && isVisible(unit)) (jammed ??= []).Add(new(unit, place, own));
        }

        return jammers is null && jammed is null ? Empty : new(jammers ?? [], jammed ?? []);
    }

    private static bool Owned(EntityRegistry entities, EntityId unit, PlayerId player) =>
        entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == player;

    /// <summary>A circle on the ground around each selected jammer, bent antenna waves above each that works, and a broken line above each unit without a link.</summary>
    public void Draw(DebugDraw draw, RenderWorld world, float interpolationAlpha, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(terrain);
        foreach (JammerView jammer in Jammers)
        {
            Vector3 place = world.TryGetInterpolatedInstance(jammer.Unit, interpolationAlpha, out RenderInstance driving) ? driving.Transform.Position : jammer.Place;
            bool active = jammer.Status == JammerStatus.Active;
            if (jammer.Selected) Ring(draw, terrain, place, jammer.RadiusMeters, active);
            if (active) Waves(draw, place + Vector3.UnitY * (MarkHeightMeters + 2));
        }

        foreach (JammedView unit in Jammed)
        {
            Vector3 place = world.TryGetInterpolatedInstance(unit.Unit, interpolationAlpha, out RenderInstance moving) ? moving.Transform.Position : unit.Place;
            Broken(draw, place + Vector3.UnitY * MarkHeightMeters);
        }
    }

    // While it does not work, the circle has gaps. So the difference does not depend on the color.
    private static void Ring(DebugDraw draw, ITerrainQuery terrain, Vector3 middle, float radius, bool active)
    {
        for (int piece = 0; piece < Segments; piece += active ? 1 : 2) draw.Line(Point(piece), Point(piece + 1), active ? FieldColor : WaitingColor);

        Vector3 Point(int index)
        {
            (float sin, float cos) = MathF.SinCos(index / (float)Segments * MathF.Tau);
            Vector3 point = middle + new Vector3(sin, 0, cos) * radius;
            return point with { Y = (terrain.TrySampleHeight(point.X, point.Z, out float height) ? height : point.Y) + LiftMeters };
        }
    }

    // Two arcs to each side, like the sign for a radio signal. They lie flat, because the camera looks down.
    private static void Waves(DebugDraw draw, Vector3 middle)
    {
        const int Pieces = 6;
        foreach (float side in (ReadOnlySpan<float>)[0, MathF.PI])
            foreach (float radius in (ReadOnlySpan<float>)[MarkSizeMeters, MarkSizeMeters * 1.8f])
                for (int piece = 0; piece < Pieces; piece++) draw.Line(On(side, radius, piece), On(side, radius, piece + 1), FieldColor);

        Vector3 On(float side, float radius, int piece)
        {
            (float sin, float cos) = MathF.SinCos(side + (piece / (float)Pieces - .5f) * MathF.PI * .6f);
            return middle + new Vector3(cos, 0, sin) * radius;
        }
    }

    // A line with a step in the middle and a gap: the link that is not there.
    private static void Broken(DebugDraw draw, Vector3 middle)
    {
        Vector3 along = Vector3.UnitX * MarkSizeMeters, step = Vector3.UnitZ * MarkSizeMeters;
        draw.Line(middle - along * 1.6f, middle - along * .4f, BrokenColor);
        draw.Line(middle - along * .4f, middle - along * .1f + step * .8f, BrokenColor);
        draw.Line(middle + along * .1f - step * .8f, middle + along * .4f, BrokenColor);
        draw.Line(middle + along * .4f, middle + along * 1.6f, BrokenColor);
    }

    /// <summary>One short text for a unit with a jammer or a radar of its own, or for one that is disturbed, or nothing.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit, SimulationTick now)
    {
        if (entities.HasComponent<Jammed>(unit)) return "LINK JAMMED";
        if (entities.TryGetComponent(unit, out LauncherRadar radar))
            return !radar.On ? "RADAR OFF" : !LauncherRadar.Works(entities, unit) ? "RADAR WAITS FOR HALT" : radar.IsLinked ? "RADAR LINKED" : "RADAR ACTIVE";
        if (!entities.TryGetComponent(unit, out Jammer jammer)) return string.Empty;
        return jammer.Status switch
        {
            JammerStatus.Moving => "JAMMER WAITS FOR HALT",
            JammerStatus.Starting => string.Create(CultureInfo.InvariantCulture,
                $"JAMMER READY IN {MathF.Ceiling((Math.Max(jammer.ReadyAt.Value, now.Value) - now.Value) / (float)FixedTickClock.DefaultTicksPerSecond):0} S"),
            JammerStatus.Active => "JAMMER ACTIVE",
            JammerStatus.NoFuel => "JAMMER WITHOUT FUEL",
            _ => "JAMMER OFF"
        };
    }
}
