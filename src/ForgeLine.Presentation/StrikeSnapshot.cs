using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An attack drone on its way to a target.</summary>
/// <param name="Place">Where the drone flies. Nothing of an enemy drone that the player does not see.</param>
/// <param name="Aim">Where the target was seen last.</param>
/// <param name="Own">The drone belongs to the player. Otherwise it comes for one of the player's units.</param>
public readonly record struct StrikeView(EntityId Drone, Vector3? Place, EntityId Target, Vector3 Aim, bool Own, bool Diving);

/// <summary>Where the own attack drones go, and which own units an enemy one is about to hit.</summary>
public sealed record StrikeSnapshot(IReadOnlyList<StrikeView> Strikes)
{
    private const float AimRadiusMeters = 5.0f;
    private const float WarningRadiusMeters = 8.0f;
    private const float LiftMeters = 0.6f;
    private const int Dashes = 9;
    internal static readonly Vector4 OwnColor = new(.95f, .66f, .25f, .85f), WarningColor = new(1.0f, .25f, .16f, .95f);

    public static StrikeSnapshot Empty { get; } = new([]);

    internal static StrikeSnapshot Capture(EntityRegistry entities, PlayerId player, Func<EntityId, bool> isVisible)
    {
        if (entities.GetComponentCount<StrikeDrone>() == 0) return Empty;
        List<StrikeView>? strikes = null;
        foreach (EntityId drone in entities.Query<StrikeDrone>(QueryIterationOrder.StableByEntityIndex))
        {
            StrikeDrone strike = entities.GetComponent<StrikeDrone>(drone);
            if (strike.Phase is not (StrikePhase.Approach or StrikePhase.Dive) || !entities.TryGetComponent(drone, out WorldTransform pose)) continue;
            bool diving = strike.Phase == StrikePhase.Dive;
            if (Owned(entities, drone, player)) (strikes ??= []).Add(new(drone, pose.Position, strike.Target, strike.Place, true, diving));
            else if (entities.IsAlive(strike.Target) && Owned(entities, strike.Target, player) && entities.TryGetComponent(strike.Target, out WorldTransform own))
            {
                // The crew notices a drone that is close. Farther away the player has to see it.
                bool seen = isVisible(drone);
                if (strike.Warned || seen && diving) (strikes ??= []).Add(new(drone, seen ? pose.Position : null, strike.Target, own.Position, false, diving));
            }
        }

        return strikes is null ? Empty : new(strikes);
    }

    private static bool Owned(EntityRegistry entities, EntityId unit, PlayerId player) =>
        entities.TryGetComponent(unit, out ControllableEntity control) && control.Owner == player;

    /// <summary>A dashed line from each own drone to its target, and a red triangle around each own unit that a drone comes for.</summary>
    public void Draw(DebugDraw draw, RenderWorld world, float interpolationAlpha)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        foreach (StrikeView strike in Strikes)
        {
            Vector3? drone = strike.Place is null ? null : world.TryGetInterpolatedInstance(strike.Drone, interpolationAlpha, out RenderInstance flying) ? flying.Transform.Position : strike.Place;
            // A target that the player does not see has no picture. The line then ends where it was seen last.
            Vector3 aim = (world.TryGetInterpolatedInstance(strike.Target, interpolationAlpha, out RenderInstance target) ? target.Transform.Position : strike.Aim) + Vector3.UnitY * LiftMeters;
            Vector4 color = strike.Own ? OwnColor : WarningColor;
            if (drone is { } from)
                for (int i = 0; i < Dashes; i += strike.Diving ? 1 : 2) draw.Line(Vector3.Lerp(from, aim, i / (float)Dashes), Vector3.Lerp(from, aim, (i + 1) / (float)Dashes), color);
            if (strike.Own) draw.Circle(aim, AimRadiusMeters, color, 24);
            else Triangle(draw, aim, color);
        }
    }

    // Two outlines, so that the shape stays readable from far away and does not depend on its color.
    private static void Triangle(DebugDraw draw, Vector3 middle, Vector4 color)
    {
        foreach (float radius in (ReadOnlySpan<float>)[WarningRadiusMeters, WarningRadiusMeters * .82f])
            for (int i = 0; i < 3; i++) draw.Line(middle + Corner(i) * radius, middle + Corner(i + 1) * radius, color);
    }

    private static Vector3 Corner(int index)
    {
        (float sin, float cos) = MathF.SinCos(index * MathF.Tau / 3);
        return new(sin, 0, cos);
    }

    /// <summary>One short text for a team with attack drones or for a drone in the air, or nothing.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit)
    {
        if (entities.TryGetComponent(unit, out StrikeDrone strike))
            return strike.Phase switch
            {
                StrikePhase.Approach => "TO TARGET",
                StrikePhase.Dive => "DIVING",
                StrikePhase.Missed => "TARGET LOST",
                StrikePhase.Returning => "RETURNING",
                StrikePhase.Landing => "LANDING",
                _ => "LINK LOST"
            };
        if (!entities.TryGetComponent(unit, out StrikeLauncher launcher)) return string.Empty;
        string text = string.Create(CultureInfo.InvariantCulture, $"DRONES {(int)launcher.Stock}/{launcher.Capacity}");
        return launcher.InAir == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text}, {launcher.InAir} IN THE AIR");
    }
}
