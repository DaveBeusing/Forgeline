using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>The task and the place under the pointer while the player plans a flight.</summary>
public readonly record struct FlightPreviewRequest(FlightOrderKind Kind, EntityId Target, Vector3 Goal, float? Heading);

/// <summary>The ways of the selected aircraft for the task that the player is planning.</summary>
public sealed record FlightPreview(FlightPreviewRequest Request, IReadOnlyList<FlightForecast> Flights)
{
    private const float LiftMeters = 0.6f, ArrowMeters = 60, StemMeters = 160;
    private static readonly Vector4 Free = new(.45f, .92f, .68f, .95f), Danger = new(.98f, .62f, .25f, .95f), Missing = new(.95f, .35f, .3f, .95f);

    internal static FlightOrderKind KindOf(TacticalTargetingMode mode) => mode switch
    {
        TacticalTargetingMode.Strike => FlightOrderKind.Strike,
        TacticalTargetingMode.AttackRun => FlightOrderKind.AttackRun,
        TacticalTargetingMode.FlightPatrol => FlightOrderKind.Patrol,
        TacticalTargetingMode.FlightEscort => FlightOrderKind.Escort,
        _ => FlightOrderKind.None
    };

    /// <summary>What to plan for a pointer, or nothing while the player chooses something else.</summary>
    public static FlightPreviewRequest? For(in TacticalTargetingView view)
    {
        FlightOrderKind kind = KindOf(view.Mode);
        if (kind == FlightOrderKind.None || !view.HasPointerTarget || kind == FlightOrderKind.Escort && !view.EscortTarget.IsValid) return null;
        EntityId target = kind switch { FlightOrderKind.Strike => view.AttackTarget, FlightOrderKind.Escort => view.EscortTarget, _ => default };
        return new(kind, target, view.RunStart ?? view.PointerWorldTarget, view.RunHeading);
    }

    internal static FlightPreview Capture(EntityRegistry entities, AirFlightSystem flights, IReadOnlyList<EntityId> selected, in FlightPreviewRequest request)
    {
        // A target stands higher or lower than the ground under the pointer.
        Vector3 goal = request.Target.IsValid && entities.IsAlive(request.Target) && entities.TryGetComponent(request.Target, out WorldTransform place) ? place.Position : request.Goal;
        return new(request with { Goal = goal }, flights.Preview(entities, selected, request.Kind, request.Target, goal, request.Heading));
    }

    /// <summary>The way there with its turns, the direction of the attack, the way home and the air defence next to it.</summary>
    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        Vector3 up = Vector3.UnitY * LiftMeters;
        foreach (FlightForecast flight in Flights)
        {
            foreach (FlightThreat threat in flight.Threats) draw.Circle(threat.Position + up, threat.Range, Danger, 64);
            foreach (AircraftForecast aircraft in flight.Aircraft)
            {
                Vector4 color = aircraft.IsOutOfReach ? Missing : Free;
                for (int index = 1; index < aircraft.Way.Length; index++) draw.Line(aircraft.Way[index - 1], aircraft.Way[index], IsReached(flight, aircraft.Way[index]) ? Danger : color);
                // Dashes for the way home.
                for (int index = 1; index < aircraft.Back.Length; index += 2) draw.Line(aircraft.Back[index - 1], aircraft.Back[index], (IsReached(flight, aircraft.Back[index]) ? Danger : color) with { W = .55f });
                Stems(draw, aircraft.Way, color with { W = .3f });
            }

            if (flight.Orbit > 0)
            {
                draw.Circle(flight.Center + up, flight.Orbit, Free, 72);
                if (flight.Aircraft.Count > 0) draw.Circle(flight.Center with { Y = flight.Aircraft[0].Way[^1].Y }, flight.Orbit, Free, 72);
            }

            if (flight.Heading is not { } heading) continue;
            Vector3 ahead = MoveShape.Forward(heading), side = new(ahead.Z, 0, -ahead.X), tip = flight.Center + ahead * ArrowMeters * .5f + up;
            draw.Line(flight.Center - ahead * ArrowMeters + up, tip, Free);
            draw.Line(tip, tip - ahead * 14 + side * 9, Free);
            draw.Line(tip, tip - ahead * 14 - side * 9, Free);
            draw.Circle(flight.Center + up, 8, Free, 24);
        }

        string text = Describe();
        if (text.Length > 0) draw.Label(Request.Goal + Vector3.UnitY * 3, text, Flights.Any(static flight => flight.Aircraft.Any(static one => one.IsOutOfReach)) ? Missing : Flights.Any(static flight => flight.Threats.Count > 0) ? Danger : Free);
    }

    /// <summary>When they are there, and what speaks against it.</summary>
    public string Describe()
    {
        if (Flights.Count == 0) return string.Empty;
        FlightForecast first = Flights[0];
        int late = Flights.Sum(static flight => flight.Aircraft.Count(static one => one.FillsUpFirst));
        var parts = new List<string>(3);
        if (Flights.Any(static flight => flight.Aircraft.Any(static one => one.IsOutOfReach))) parts.Add("TOO FAR FOR THE FUEL");
        else if (late > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{late} FILLING UP FIRST"));
        else if (first.Seconds is { } seconds) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{(first.Orbit > 0 ? "THERE" : "ATTACK")} IN {MathF.Ceiling(seconds):0} S"));
        if (first.StationSeconds is { } station && station > 0) parts.Add(string.Create(CultureInfo.InvariantCulture, $"CAN STAY {(station < 60 ? station : Math.Floor(station / 60)):0} {(station < 60 ? "S" : "MIN")}"));
        if (Flights.Any(static flight => flight.Threats.Count > 0)) parts.Add("KNOWN AIR DEFENCE");
        return HudText.Say(string.Join(" / ", parts));
    }

    private static bool IsReached(FlightForecast flight, Vector3 place) => flight.Threats.Any(threat => Vector2.Distance(new(threat.Position.X, threat.Position.Z), new(place.X, place.Z)) <= threat.Range);

    private static void Stems(DebugDraw draw, Vector3[] way, Vector4 color)
    {
        float travelled = StemMeters;
        for (int index = 1; index < way.Length; index++)
        {
            travelled += Vector3.Distance(way[index - 1], way[index]);
            if (travelled < StemMeters) continue;
            travelled = 0;
            draw.Line(way[index], way[index] - Vector3.UnitY * 20, color);
        }
    }
}

/// <summary>What the player reads about the task of an aircraft.</summary>
internal static class FlightText
{
    /// <summary>The task and the place it goes to, or nothing without one.</summary>
    internal static (string Title, Vector3 Place, EntityId Target)? OrderOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out FlightMember member) || !entities.IsAlive(member.Flight) || !entities.TryGetComponent(member.Flight, out AirFlight flight)) return null;
        return (flight.Kind switch { FlightOrderKind.Strike => "AIR STRIKE", FlightOrderKind.AttackRun => "LINE ATTACK", FlightOrderKind.Patrol => "AIR PATROL", FlightOrderKind.Intercept => "INTERCEPTION", _ => "AIR ESCORT" }, flight.Place, flight.Target);
    }

    private static string? StepOf(AirCombatStep step) => step switch
    {
        AirCombatStep.Approach => "CLOSES IN", AirCombatStep.Extend => "GAINS DISTANCE", AirCombatStep.Gun => "FIRES THE GUN", AirCombatStep.Evade => "EVADES A MISSILE", _ => null
    };

    /// <summary>What a fighter has left, or nothing for other units.</summary>
    internal static string ArmsOf(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out AirFighter fighter) && fighter.Loaded
        ? string.Create(CultureInfo.InvariantCulture, $"{fighter.Missiles} MISSILES / {fighter.Rounds} ROUNDS") : string.Empty;

    /// <summary>The step of the flight. The steps on the ground come from the airfield.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit, SimulationTick now)
    {
        if (entities.TryGetComponent(unit, out AirFighter fighter) && StepOf(fighter.Step) is { } step) return step;
        if (!entities.TryGetComponent(unit, out FlightMember member) || !entities.IsAlive(member.Flight) || !entities.TryGetComponent(member.Flight, out AirFlight flight)) return string.Empty;
        if (member.NeedsService) return "FILLS UP FIRST";
        if (!flight.IsScheduled) return "WAITS FOR THE FLIGHT";
        if (!flight.IsAttack) return member.Step == FlightMemberStep.Flying ? "ON STATION" : "ON ITS WAY";
        if (member.Step == FlightMemberStep.Passed) return "HAS ATTACKED";
        double left = Math.Max(0, ((double)member.Due.Value - now.Value) / FixedTickClock.DefaultTicksPerSecond);
        return string.Create(CultureInfo.InvariantCulture, $"ATTACK IN {Math.Ceiling(left):0} S");
    }
}
