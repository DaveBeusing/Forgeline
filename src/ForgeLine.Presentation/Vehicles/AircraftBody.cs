using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>How heavy something looks that hangs below its rotor. None of this reaches the simulation.</summary>
/// <param name="Frequency">Swings of the body per second when nothing holds it.</param>
/// <param name="Damping">1 stops without swinging back. Smaller values rock longer.</param>
/// <param name="Lean">Part of the angle that a real rotor would need for the same acceleration.</param>
/// <param name="Drag">Acceleration per m/s that the rotor needs to keep the speed, per second.</param>
/// <param name="Most">The largest lean in radians.</param>
/// <param name="Sway">Metres that it drifts to and fro while it hovers.</param>
/// <param name="Lift">Metres between the ground and the middle of the instance when it stands.</param>
/// <param name="Hub">Metres from the middle of the instance up to the rotor. The body swings around this point.</param>
/// <param name="RotorMeters">Radius of the rotor, or of all rotors together. The air below it is as wide.</param>
internal readonly record struct AircraftTraits(float Frequency, float Damping, float Lean, float Drag, float Most, float Sway, float Lift, float Hub, float RotorMeters)
{
    /// <summary>What is left to see of its rotors when they turn fast. Without them the blades stay solid.</summary>
    internal RotorDisc[]? Discs { get; init; }
    /// <summary>It flies on wings: it banks in a turn, points where it climbs to and has nothing that turns.</summary>
    internal bool HasWings { get; init; }

    internal static bool TryGet(UnitId unit, out AircraftTraits traits)
    {
        AircraftTraits? known = UnitPresentationCatalog.TryGet(unit, out UnitPresentationDefinition? definition) ? definition.Aircraft : null;
        traits = known.GetValueOrDefault();
        return known.HasValue;
    }
}

/// <param name="Hub">Metres from the middle of the instance.</param>
/// <param name="Sideways">It turns around the axis from left to right, like a tail rotor.</param>
internal readonly record struct RotorDisc(Vector3 Hub, float Radius, bool Sideways = false);

internal enum AircraftCondition : byte
{
    Sound = 0,
    /// <summary>Badly damaged. It still flies, but it does not lie still in the air.</summary>
    Shaky = 1,
    /// <summary>Shot down and on its way to the ground.</summary>
    Falling = 2,
    Wreck = 3
}

/// <summary>What an aircraft needs besides its place. Without <paramref name="Ground"/> it stays level.</summary>
/// <param name="IsAirborne">It has left the ground.</param>
/// <param name="EngineRuns">The rotor turns slowly on the ground.</param>
internal readonly record struct AircraftInput(VehicleGround? Ground, AircraftTraits Traits, Vector3 Size, AircraftCondition Condition, bool IsAirborne, bool EngineRuns)
{
    /// <summary>The wheels are out for the landing.</summary>
    internal bool IsLanding { get; init; }
    /// <summary>What hangs below the wings, see <see cref="AircraftStores"/>.</summary>
    internal int Stores { get; init; }
}

/// <summary>The load below the wings as one number: 5 times its kind, plus how many are left, 4 at most.</summary>
internal static class AircraftStores
{
    internal static int Of(in AircraftPayload payload) => (int)payload.Load * 5 + Math.Clamp(payload.Left, 0, 4);
    /// <summary>The missiles of a fighter count from 100, one number for each.</summary>
    internal static int OfFighter(in AirFighter fighter) => Missiles + (fighter.Loaded ? fighter.Missiles : 0);
    private const int Missiles = 100;
    internal static bool Shows(int stores, float part) => part >= Missiles || stores >= Missiles ? part > Missiles && stores >= part : stores / 5 == (int)part / 5 && stores % 5 >= (int)part % 5;
}

/// <param name="Velocity">Metres per second in the world.</param>
/// <param name="Yaw">Heading in radians.</param>
/// <param name="Seed">Gives each aircraft its own drift.</param>
internal readonly record struct AircraftMotionStep(GroundBoard Ground, Vector3 Velocity, float Yaw, double Seconds, double Step, uint Seed, AircraftCondition Condition, bool IsAirborne, bool EngineRuns)
{
    internal bool IsLanding { get; init; }
    internal int Stores { get; init; }
}

/// <summary>
/// How a helicopter hangs below its rotor after a completed tick. It follows from the way of the aircraft, its damage and
/// the ground where it stands. It is only a picture: the simulation keeps every aircraft level and nothing of this is saved.
/// </summary>
/// <param name="Pitch">Radians by which the nose points down.</param>
/// <param name="Roll">Radians by which the left side points up.</param>
/// <param name="Swing">Speeds of these two per second.</param>
/// <param name="Velocity">Metres per second in the world, to find out how it speeds up.</param>
/// <param name="Rotor">Speed of the rotor: 0 stands, 1 is the speed for flying.</param>
/// <param name="Turned">Seconds that the rotor would have needed at full speed for all its turns.</param>
internal sealed record AircraftBody(float Pitch, float Roll, Vector2 Swing, Vector3 Velocity, float Rotor, double Turned)
{
    internal const float IdleRotor = .3f;
    private const float SubStep = 1 / 120f, Gravity = 9.81f, MostAcceleration = 30;
    // From a standing rotor to the speed for flying. A pilot in a hurry is faster than one on the ground.
    private const float TakeOffSeconds = 1.8f, StartSeconds = 6, StopSeconds = 9;
    private const float CalmSpeed = 14, HoverAngle = .020f, ShakyAngle = .075f, ShakyYaw = .16f;
    private const float TailSpin = 2.6f, FallPitch = .55f, FallRoll = .5f;
    private const float GearSeconds = 2.2f, WingFallRoll = 1.9f, WingShake = .06f, NoseUp = .035f, MostClimb = .5f;

    /// <summary>Radians that it points to the left of its heading.</summary>
    internal float Yaw { get; init; }
    /// <summary>Metres that it has drifted away from its place, in the world.</summary>
    internal Vector3 Drift { get; init; }
    /// <summary>Share of the flight in its swaying. It comes and goes slowly after a start and before a landing.</summary>
    internal float Afloat { get; init; }
    /// <summary>Share of the way of the wheels into the hull.</summary>
    internal float GearIn { get; init; }
    internal int Stores { get; init; }

    internal static AircraftBody Advance(AircraftBody? before, in AircraftTraits traits, in AircraftMotionStep now)
    {
        float spun = now.Condition >= AircraftCondition.Falling ? 0 : now.IsAirborne ? 1 : now.EngineRuns ? IdleRotor : 0;
        bool afloat = now.IsAirborne && now.Condition < AircraftCondition.Falling;
        before ??= new(now.Ground.Pitch, now.Ground.Roll, default, now.Velocity, spun, 0) { Afloat = afloat && !traits.HasWings ? 1 : 0, GearIn = afloat && traits.HasWings && !now.IsLanding ? 1 : 0 };
        float step = (float)now.Step;
        Vector2 target = new(now.Ground.Pitch, now.Ground.Roll), place = new(before.Pitch, before.Roll), swing = before.Swing;
        float yaw = before.Yaw;
        Vector3 drift = default;
        float share = Approach(before.Afloat, afloat && !traits.HasWings ? 1 : 0, step / 2);
        if (now.Condition == AircraftCondition.Falling)
        {
            bool left = (now.Seed & 1) != 0;
            // Without its tail rotor the body turns against the main rotor, and the nose drops. On wings it rolls over instead.
            target = new(FallPitch, (left ? 1 : -1) * (traits.HasWings ? WingFallRoll : FallRoll));
            if (!traits.HasWings) yaw += (left ? TailSpin : -TailSpin) * step;
        }
        else if (now.IsAirborne)
        {
            Vector3 speeding = step > 0 ? (now.Velocity - before.Velocity) / step : default;
            Vector3 pull = speeding + now.Velocity * traits.Drag;
            (float sine, float cosine) = MathF.SinCos(now.Yaw);
            float ahead = Math.Clamp(pull.X * sine + pull.Z * cosine, -MostAcceleration, MostAcceleration);
            float left = Math.Clamp(pull.X * cosine - pull.Z * sine, -MostAcceleration, MostAcceleration);
            if (traits.HasWings)
            {
                float climb = MathF.Atan2(now.Velocity.Y, MathF.Max(1, new Vector2(now.Velocity.X, now.Velocity.Z).Length()));
                target = new(-Math.Clamp(climb, -MostClimb, MostClimb) - NoseUp, -Lean(MathF.Atan(left / Gravity) * traits.Lean, traits.Most));
                if (now.Condition == AircraftCondition.Shaky) target += new Vector2(Wave(now, 0, .9) * .5f, Wave(now, 1, .7) * 1.6f) * WingShake;
            }
            // The rotor pulls the aircraft where it leans to: nose down to speed up, into the turn like a bird.
            else target = new(Lean(ahead * traits.Lean / Gravity, traits.Most), -Lean(left * traits.Lean / Gravity, traits.Most));
        }
        if (share > 0 && now.Condition < AircraftCondition.Falling)
        {
            bool shaky = now.Condition == AircraftCondition.Shaky;
            float calm = MathF.Max(shaky ? .6f : .15f, 1 - now.Velocity.Length() / CalmSpeed) * share, angle = calm * (shaky ? ShakyAngle : HoverAngle);
            target += new Vector2(Wave(now, 0, .37), Wave(now, 1, .29)) * angle;
            drift = new Vector3(Wave(now, 2, .11), .6f * Wave(now, 3, .17), Wave(now, 4, .13)) * (traits.Sway * calm * (shaky ? 2.2f : 1));
            yaw = shaky ? Wave(now, 5, .43) * ShakyYaw * share : Approach(yaw, 0, .3f * step);
        }
        else if (now.Condition < AircraftCondition.Falling) yaw = 0;

        if (now.Condition == AircraftCondition.Wreck) (place, swing) = (target, default);
        else if (step > 0)
        {
            float spring = MathF.Tau * traits.Frequency;
            int count = Math.Max(1, (int)Math.Ceiling(now.Step / SubStep - 1e-6));
            float part = (float)(now.Step / count);
            for (int i = 0; i < count; i++)
            {
                swing += ((target - place) * (spring * spring) - swing * (2 * traits.Damping * spring)) * part;
                place += swing * part;
            }
        }
        if (share <= 0 && now.Condition != AircraftCondition.Falling && swing.LengthSquared() < 1e-7f && (target - place).LengthSquared() < 1e-8f) (place, swing) = (target, default);
        float rotor = now.Condition == AircraftCondition.Wreck ? 0 : Approach(before.Rotor, spun, step / (spun < before.Rotor ? StopSeconds : now.IsAirborne ? TakeOffSeconds : StartSeconds));
        var next = new AircraftBody(place.X, place.Y, swing, now.Velocity, rotor, before.Turned + (before.Rotor + rotor) * .5 * now.Step)
        {
            Yaw = yaw, Drift = drift, Afloat = share, Stores = now.Stores,
            GearIn = !traits.HasWings || now.Condition >= AircraftCondition.Falling ? before.GearIn : Approach(before.GearIn, now.IsAirborne && !now.IsLanding ? 1 : 0, step / GearSeconds)
        };
        // An aircraft that stands with its engine off keeps its object, so that nothing has to be sent again.
        return next == before ? before : next;
    }

    /// <summary>Three waves that hardly ever repeat, between -1 and 1. The same moment always gives the same place.</summary>
    private static float Wave(in AircraftMotionStep now, uint channel, double perSecond)
    {
        uint mixed = (now.Seed + channel * 0x9E3779B1u) * 0x85EBCA77u;
        double phase = ((mixed ^ (mixed >> 15)) & 0xFFFF) / 65536.0, turns = now.Seconds * perSecond;
        return (float)(.55 * Math.Sin(Math.Tau * (turns + phase)) + .3 * Math.Sin(Math.Tau * (turns * 1.73 + phase * 3)) + .15 * Math.Sin(Math.Tau * (turns * 3.11 + phase * 7)));
    }

    private static float Lean(float wanted, float most) => most * MathF.Tanh(wanted / most);
    private static float Approach(float value, float target, float most) => value + Math.Clamp(target - value, -most, most);
}

/// <summary>An aircraft in the moment of the picture, between two completed ticks.</summary>
internal readonly record struct AircraftPose(AircraftBody? Now)
{
    // Slow blades can be followed with the eye. Fast ones melt into a disc.
    private const float DiscBegins = .38f, DiscEnds = .82f;

    internal AircraftBody? Before { get; init; }
    internal float Share { get; init; }
    /// <summary>Metres from the middle of the instance up to the rotor.</summary>
    internal float Hub { get; init; }
    internal bool IsSpecified => Now is not null;

    internal static AircraftPose Interpolate(in AircraftPose before, in AircraftPose now, float share) => now.Now is null || before.Now is null || ReferenceEquals(before.Now, now.Now)
        ? now : now with { Before = before.Now, Share = Math.Clamp(float.IsFinite(share) ? share : 1, 0, 1) };

    internal double Turned => Before is { } before ? before.Turned + (Now!.Turned - before.Turned) * Share : Now!.Turned;
    internal float GearIn => Before is { } before ? before.GearIn + (Now!.GearIn - before.GearIn) * Share : Now!.GearIn;
    internal float Rotor => Before is { } before ? before.Rotor + (Now!.Rotor - before.Rotor) * Share : Now!.Rotor;

    /// <summary>0 shows single blades, 1 only the disc.</summary>
    internal static float Blur(float rotor)
    {
        float t = Math.Clamp((rotor - DiscBegins) / (DiscEnds - DiscBegins), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Moves the body and everything on it, in the space of a mesh that is drawn with this scale and rotation.</summary>
    internal Matrix4x4 Hull(Vector3 scale, Quaternion rotation)
    {
        AircraftBody now = Now!;
        Vector3 turn = new(now.Pitch, now.Roll, now.Yaw), drift = now.Drift;
        if (Before is { } before) (turn, drift) = (Vector3.Lerp(new(before.Pitch, before.Roll, before.Yaw), turn, Share), Vector3.Lerp(before.Drift, drift, Share));
        drift = Vector3.Transform(drift, Quaternion.Conjugate(rotation));
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(0, -Hub, 0) * Matrix4x4.CreateRotationZ(turn.Y) * Matrix4x4.CreateRotationX(turn.X) *
            Matrix4x4.CreateRotationY(turn.Z) * Matrix4x4.CreateTranslation(drift + new Vector3(0, Hub, 0)) * Matrix4x4.CreateScale(Vector3.One / scale);
    }

    /// <summary>How far anything on it can be from its place, for the limits of the picture.</summary>
    internal float Reach(float radius) => Now is not { } now ? 0 : radius * MathF.Min(1, MathF.Abs(now.Pitch) + MathF.Abs(now.Roll) + MathF.Abs(now.Yaw)) + now.Drift.Length();
}
