using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>A selected team with a drone, or the team of a selected drone.</summary>
/// <param name="Drone">Invalid while the drone is not in the air.</param>
/// <param name="FlightShare">How much of the flight is left, from 1 to 0.</param>
public readonly record struct DroneView(EntityId Team, Vector3 TeamPlace, EntityId Drone, Vector3 DronePlace, float RangeMeters, float SightMeters,
    float HeightMeters, float SecondsLeft, float FlightShare, DronePhase Phase)
{
    public const int MaximumDrones = 12;

    public bool IsAirborne => Drone.IsValid;

    internal static DroneView[] Capture(SimulationContext context, PresentationExtractionContext extraction, IReadOnlyList<EntityId> selected)
    {
        EntityRegistry entities = context.Entities;
        if (entities.GetComponentCount<DroneLauncher>() + entities.GetComponentCount<DroneLink>() == 0) return [];
        List<DroneView>? views = null;
        foreach (EntityId unit in selected)
        {
            if (!entities.IsAlive(unit) || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != extraction.Player) continue;
            EntityId team = entities.TryGetComponent(unit, out DroneLink own) ? own.Team : unit;
            EntityId drone = entities.TryGetComponent(team, out DroneLauncher launcher) ? launcher.Active : entities.HasComponent<DroneLink>(unit) ? unit : EntityId.Invalid;
            if (launcher.Drone.IsSpecified is false && !drone.IsValid || views?.Exists(view => view.Team == team) == true) continue;
            if (entities.IsAlive(drone) && entities.TryGetComponent(drone, out DroneLink link) && entities.TryGetComponent(drone, out WorldTransform pose))
            {
                float height = extraction.Scenario.Terrain.TrySampleHeight(pose.Position.X, pose.Position.Z, out float ground) ? pose.Position.Y - ground : 0;
                float sight = entities.TryGetComponent(drone, out VisualSensorState sensor) ? UnitExperienceRules.SensorOf(entities, drone, sensor).RangeMeters : 0;
                float left = link.SecondsLeft(context.Tick);
                // A drone without its team goes down where it is.
                Vector3 home = DroneRules.TryPlaceOf(entities, link.Team, out Vector3 place) ? place : pose.Position;
                (views ??= []).Add(new(team, home, drone, pose.Position, link.Setup.RangeMeters, sight, height, left,
                    left * FixedTickClock.DefaultTicksPerSecond / link.Setup.FlightTicks, link.Phase));
            }
            else if (launcher.Drone.IsSpecified && extraction.Scenario.Services.UnitDefinitions.TryGet(launcher.Drone, out UnitDefinition? definition) &&
                definition is { Link: { } setup, Flight: { } flight } && DroneRules.TryPlaceOf(entities, team, out Vector3 place))
            {
                (views ??= []).Add(new(team, place, EntityId.Invalid, default, setup.RangeMeters, definition.VisualSensorRangeMeters,
                    flight.LowHeightMeters, 0, 0, DronePhase.Landing));
            }

            if (views?.Count == MaximumDrones) break;
        }

        return views?.ToArray() ?? [];
    }

    /// <summary>One short text for the selected unit, or nothing.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit, SimulationTick now)
    {
        if (entities.TryGetComponent(unit, out DroneLink link)) return InTheAir(link, now);
        if (!entities.TryGetComponent(unit, out DroneLauncher launcher)) return string.Empty;
        if (entities.IsAlive(launcher.Active) && entities.TryGetComponent(launcher.Active, out link)) return "DRONE " + InTheAir(link, now);
        if (launcher.Stock < 1.0) return string.Create(CultureInfo.InvariantCulture, $"DRONE REPLACED {Math.Floor(launcher.Stock * 100):0}%");
        return launcher.ReadyAt > now
            ? string.Create(CultureInfo.InvariantCulture, $"DRONE BATTERY {MathF.Ceiling((launcher.ReadyAt.Value - now.Value) / (float)FixedTickClock.DefaultTicksPerSecond):0} S")
            : "DRONE READY";
    }

    private static string InTheAir(in DroneLink link, SimulationTick now) => link.Phase switch
    {
        DronePhase.Lost => "LINK LOST",
        DronePhase.Landing => "LANDING",
        DronePhase.Returning => string.Create(CultureInfo.InvariantCulture, $"RETURNING {MathF.Ceiling(link.SecondsLeft(now)):0} S"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{MathF.Ceiling(link.SecondsLeft(now)):0} S LEFT")
    };
}

/// <summary>Shows how far the link of a drone reaches, what it sees on the ground and how long it can stay.</summary>
public static class DroneOverlay
{
    private const int Segments = 72;
    private const int ConeEdges = 8;
    private const float TimeRadiusMeters = 9;
    private static readonly Vector4 Link = ForgeLineUiPalette.Own with { W = .75f }, Weak = ForgeLineUiPalette.Warning with { W = .9f }, Sight = ForgeLineUiPalette.Accent with { W = .6f };

    /// <summary>From this share of the range on, the link shows that it ends soon. The last seconds do the same.</summary>
    private const float WeakLink = .9f, ShortTime = .2f;

    public static void Draw(DebugDraw draw, IReadOnlyList<DroneView> drones, RenderWorld world, float interpolationAlpha, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(drones);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(terrain);
        foreach (DroneView view in drones)
        {
            if (!view.IsAirborne) continue;
            Vector3 drone = world.TryGetInterpolatedInstance(view.Drone, interpolationAlpha, out RenderInstance flying) ? flying.Transform.Position : view.DronePlace;
            Vector3 team = world.TryGetInterpolatedInstance(view.Team, interpolationAlpha, out RenderInstance walking) ? walking.Transform.Position : view.TeamPlace;
            float away = Vector2.Distance(new(drone.X, drone.Z), new(team.X, team.Z));
            Vector4 link = view.Phase == DronePhase.Lost || away > view.RangeMeters * WeakLink ? Weak : Link;
            Ring(draw, terrain, team, view.RangeMeters, link, 1);
            if (view.Phase == DronePhase.Lost) continue;
            draw.Line(team + Vector3.UnitY, drone, link);
            Cone(draw, terrain, drone, view.SightMeters, view.HeightMeters);
            Ring(draw, terrain, drone, TimeRadiusMeters, view.FlightShare < ShortTime ? Weak : Sight with { W = 1 }, view.FlightShare);
        }
    }

    /// <summary>Where the drones would fly to and what they would see there. Beyond the link they stay at its edge.</summary>
    public static void DrawPreview(DebugDraw draw, IReadOnlyList<DroneView> drones, ITerrainQuery terrain, Vector3 target, bool circle)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(drones);
        ArgumentNullException.ThrowIfNull(terrain);
        foreach (DroneView view in drones)
        {
            Vector3 place = OnGround(terrain, DroneRules.Reachable(view.TeamPlace, target, view.RangeMeters)), above = place + Vector3.UnitY * view.HeightMeters;
            bool reached = Vector2.Distance(new(place.X, place.Z), new(target.X, target.Z)) < 1;
            Ring(draw, terrain, view.TeamPlace, view.RangeMeters, reached ? Link : Weak, 1);
            draw.Line(place, above, reached ? Link : Weak);
            if (circle) draw.Circle(above, DroneRules.CircleRadiusMeters, Link, 48);
            Ring(draw, terrain, place, OnTheGround(view.SightMeters, view.HeightMeters) + (circle ? DroneRules.CircleRadiusMeters : 0), Sight, 1);
        }
    }

    /// <summary>The range counts in space, so height costs a little of it on the ground.</summary>
    internal static float OnTheGround(float sightMeters, float heightMeters) =>
        MathF.Sqrt(MathF.Max(0, sightMeters * sightMeters - heightMeters * heightMeters));

    private static void Cone(DebugDraw draw, ITerrainQuery terrain, Vector3 drone, float sight, float height)
    {
        float radius = OnTheGround(sight, height);
        if (radius <= 0) return;
        Ring(draw, terrain, drone, radius, Sight, 1);
        for (int edge = 0; edge < ConeEdges; edge++)
        {
            (float sin, float cos) = MathF.SinCos(edge / (float)ConeEdges * MathF.Tau);
            draw.Line(drone, OnGround(terrain, drone + new Vector3(sin, 0, cos) * radius), Sight with { W = .25f });
        }
    }

    private static void Ring(DebugDraw draw, ITerrainQuery terrain, Vector3 center, float radius, Vector4 color, float share)
    {
        int pieces = (int)MathF.Ceiling(Segments * Math.Clamp(share, 0, 1));
        for (int piece = 0; piece < pieces; piece++) draw.Line(Point(piece), Point(piece + 1), color);

        Vector3 Point(int index)
        {
            (float sin, float cos) = MathF.SinCos(index / (float)Segments * MathF.Tau);
            return OnGround(terrain, center + new Vector3(sin, 0, cos) * radius);
        }
    }

    private static Vector3 OnGround(ITerrainQuery terrain, Vector3 position) =>
        position with { Y = (terrain.TrySampleHeight(position.X, position.Z, out float height) ? height : position.Y) + .5f };
}
