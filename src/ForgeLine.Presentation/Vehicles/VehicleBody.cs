using System.Numerics;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>What happened to a vehicle in the tick that has just been completed.</summary>
/// <param name="Travel">Metres driven ahead in this step, negative when it drives back.</param>
/// <param name="Turned">Radians turned to the left in this step.</param>
/// <param name="Lift">Metres between the ground and the middle of the instance.</param>
internal readonly record struct VehicleStep(GroundBoard Ground, double Travel, double Turned, double Step, float Lift, bool Shot, float AimYaw)
{
    /// <summary>Stands ready to shoot with its spade in the ground, or with its ramp down for its passengers.</summary>
    internal bool Deployed { get; init; }
    /// <summary>Has something to aim at or was just hit, so the crew keeps its hatches closed.</summary>
    internal bool Alert { get; init; }
    /// <summary>Missiles on the launcher. The fraction belongs to the one that is loaded.</summary>
    internal float Missiles { get; init; }
}

/// <summary>
/// How the hull of a vehicle hangs on its springs after a completed tick. It follows from the way of the vehicle, the
/// ground below it and its shots. It is only a picture: the simulation keeps every vehicle level and nothing of this is saved.
/// </summary>
/// <param name="Pitch">Radians by which the bow points down. Belongs to the hull, the ground has its own in <paramref name="Ground"/>.</param>
/// <param name="Roll">Radians by which the left side points up.</param>
/// <param name="Rise">Metres that the hull is higher than on level ground.</param>
/// <param name="Swing">Speeds of these three per second.</param>
/// <param name="Turned">Radians that the vehicle has turned to the left. Its left track went back by this much for every metre of its distance.</param>
internal sealed record VehicleBody(GroundBoard Ground, float Pitch, float Roll, float Rise, Vector3 Swing, double Speed, double Turned, float Lift)
{
    private const float SubStep = 1 / 120f, SpadeSeconds = 1.1f, HatchSeconds = .8f, CalmSeconds = 12;
    private const float AntennaFrequency = 1.7f, AntennaDamping = .13f, AntennaPerAcceleration = .010f, AntennaPerSwing = .35f, MostBend = .5f;
    // Steering at a walking pace must not look like a sharp turn.
    private const double MostAcceleration = 25;

    /// <summary>1 when the spade of a gun is in the ground or the ramp of a troop carrier is down.</summary>
    internal float Spade { get; init; }
    /// <summary>1 when the hatch of the commander is open.</summary>
    internal float Hatch { get; init; }
    /// <summary>Missiles on the launcher. The fraction belongs to the one that is loaded.</summary>
    internal float Missiles { get; init; }
    /// <summary>Seconds until the crew feels safe.</summary>
    internal float Alert { get; init; } = CalmSeconds;
    /// <summary>Radians by which the antennas bend back (X) and to the left (Y).</summary>
    internal Vector2 Antenna { get; init; }
    internal Vector2 AntennaSwing { get; init; }

    internal static VehicleBody AtRest(in GroundBoard ground, float lift) => new(ground, ground.Pitch, ground.Roll, ground.Rise, default, 0, 0, lift);

    internal static VehicleBody Advance(VehicleBody? before, in VehicleTraits traits, in VehicleStep now)
    {
        if (before is null || !(now.Step > 0)) return AtRest(now.Ground, now.Lift) with { Alert = now.Alert ? CalmSeconds : 0, Hatch = now.Alert ? 0 : 1, Spade = now.Deployed ? 1 : 0, Missiles = now.Missiles, Turned = before?.Turned ?? 0 };
        double speed = now.Travel / now.Step;
        float ahead = (float)Math.Clamp((speed - before.Speed) / now.Step, -MostAcceleration, MostAcceleration);
        float side = (float)Math.Clamp(speed * now.Turned / now.Step, -MostAcceleration, MostAcceleration);
        // Braking lets the bow drop. In a turn to the left the hull leans to the right, so its left side comes up.
        var target = new Vector3(now.Ground.Pitch + Lean(-ahead * traits.Dive, traits.Most), now.Ground.Roll + Lean(side * traits.Sway, traits.Most), now.Ground.Rise);
        var place = new Vector3(before.Pitch, before.Roll, before.Rise);
        Vector3 swing = before.Swing;
        float spring = MathF.Tau * traits.Frequency;
        if (now.Shot)
        {
            // The gun pushes the top of the hull against the direction of the shot. The spade takes a part of it.
            (float sine, float cosine) = MathF.SinCos(now.AimYaw);
            swing += new Vector3(-cosine, sine, 0) * (traits.Recoil * spring * 1.5f * (1 - .35f * before.Spade));
        }
        Vector2 antenna = before.Antenna, antennaSwing = before.AntennaSwing;
        int count = Math.Max(1, (int)Math.Ceiling(now.Step / SubStep - 1e-6));
        float step = (float)(now.Step / count), whip = MathF.Tau * AntennaFrequency;
        for (int i = 0; i < count; i++)
        {
            swing += ((target - place) * (spring * spring) - swing * (2 * traits.Damping * spring)) * step;
            place += swing * step;
            // The tip stays behind when the hull moves away below it.
            Vector2 pull = new Vector2(ahead, -side) * AntennaPerAcceleration + new Vector2(swing.X, swing.Y) * AntennaPerSwing;
            antennaSwing += ((pull - antenna) * (whip * whip) - antennaSwing * (2 * AntennaDamping * whip)) * step;
            antenna += antennaSwing * step;
        }
        if (antenna.Length() > MostBend) antenna *= MostBend / antenna.Length();
        bool moves = Math.Abs(now.Travel) > 1e-4 || Math.Abs(now.Turned) > 1e-5;
        float alert = now.Alert || now.Shot ? CalmSeconds : MathF.Max(0, before.Alert - (float)now.Step);
        bool rests = !moves && !now.Shot && swing.LengthSquared() < 1e-7f && (target - place).LengthSquared() < 1e-8f &&
            antenna.LengthSquared() < 1e-6f && antennaSwing.LengthSquared() < 1e-5f;
        if (rests) (place, swing, antenna, antennaSwing) = (target, default, default, default);
        var next = new VehicleBody(now.Ground, place.X, place.Y, place.Z, swing, moves ? speed : 0, before.Turned + now.Turned, now.Lift)
        {
            Spade = Approach(before.Spade, now.Deployed && !moves ? 1 : 0, (float)now.Step / SpadeSeconds),
            Hatch = Approach(before.Hatch, alert > 0 ? 0 : 1, (float)now.Step / HatchSeconds),
            Missiles = now.Missiles, Alert = alert, Antenna = antenna, AntennaSwing = antennaSwing
        };
        // A vehicle that stands still keeps its object, so that nothing has to be sent again.
        return next == before ? before : next;
    }

    /// <summary>A wreck lies on the ground without springs.</summary>
    internal static VehicleBody Wreck(VehicleBody? before, in GroundBoard ground, float lift)
    {
        VehicleBody next = AtRest(ground, lift) with { Alert = 0 };
        return next == before ? before : next;
    }

    private static float Lean(float wanted, float most) => most * MathF.Tanh(wanted / most);
    private static float Approach(float value, float target, float most) => value + Math.Clamp(target - value, -most, most);
}

/// <summary>A vehicle in the moment of the picture, between two completed ticks.</summary>
internal readonly record struct VehiclePose(VehicleBody? Now)
{
    /// <summary>Motion that repeats after every link of a track. The meshes have the same length in Author-CombatSupportUnits.py.</summary>
    internal const double LinkMeters = .3;
    /// <summary>Distance of the outer wheels from the middle as a share of the length, and of the sides as a share of the width.</summary>
    internal const float LastWheel = .38f, Side = .43f;

    internal VehicleBody? Before { get; init; }
    internal float Share { get; init; }
    internal bool IsSpecified => Now is not null;

    internal static VehiclePose Interpolate(in VehiclePose before, in VehiclePose now, float share) => now.Now is null || before.Now is null || ReferenceEquals(before.Now, now.Now)
        ? now : now with { Before = before.Now, Share = Math.Clamp(float.IsFinite(share) ? share : 1, 0, 1) };

    internal double Turned => Before is { } before ? before.Turned + (Now!.Turned - before.Turned) * Share : Now!.Turned;
    internal float Spade => Mix(static body => body.Spade);
    internal float Hatch => Mix(static body => body.Hatch);
    // A missile that flies away does not slide back.
    internal float Missiles => Before is { } before && Now!.Missiles < before.Missiles ? Now.Missiles : Mix(static body => body.Missiles);
    internal Vector2 Antenna => Before is { } before ? Vector2.Lerp(before.Antenna, Now!.Antenna, Share) : Now!.Antenna;
    /// <summary>Radians by which the ground below points down ahead (X) and up on the left (Y).</summary>
    internal Vector2 GroundTilt => Now is null ? default : Before is { } before
        ? Vector2.Lerp(new(before.Ground.Pitch, before.Ground.Roll), new(Now.Ground.Pitch, Now.Ground.Roll), Share) : new(Now.Ground.Pitch, Now.Ground.Roll);

    /// <summary>Metres that a wheel is above the board below the vehicle. Along goes from the last wheel (-1) to the first (1).</summary>
    internal float WheelRise(bool left, float along)
    {
        float now = (left ? Now!.Ground.Left : Now!.Ground.Right).At(along);
        if (Before is not { } before) return now;
        float earlier = (left ? before.Ground.Left : before.Ground.Right).At(along);
        return earlier + (now - earlier) * Share;
    }

    /// <summary>Radians that a gun has to be raised more, because the vehicle below it is not level.</summary>
    internal float GunCorrection(float aimYaw)
    {
        Vector2 tilt = GroundTilt;
        (float sine, float cosine) = MathF.SinCos(aimYaw);
        return tilt.X * cosine - tilt.Y * sine;
    }

    /// <summary>Moves the hull and everything on it, in the space of a mesh that is drawn with this scale.</summary>
    internal Matrix4x4 Hull(Vector3 scale)
    {
        VehicleBody now = Now!;
        Vector3 place = new(now.Pitch, now.Roll, now.Rise);
        if (Before is { } before) place = Vector3.Lerp(new(before.Pitch, before.Roll, before.Rise), place, Share);
        return Tilt(place.X, place.Y, place.Z, now.Lift, scale);
    }

    /// <summary>Moves what touches the ground: wheels and tracks.</summary>
    internal Matrix4x4 Ground(Vector3 scale)
    {
        Vector2 tilt = GroundTilt;
        float rise = Before is { } before ? before.Ground.Rise + (Now!.Ground.Rise - before.Ground.Rise) * Share : Now!.Ground.Rise;
        return Tilt(tilt.X, tilt.Y, rise, Now!.Lift, scale);
    }

    /// <summary>From the place of a wheel on the hull to its place on the ground.</summary>
    internal Matrix4x4 Undercarriage(Vector3 scale) => Matrix4x4.Invert(Hull(scale), out Matrix4x4 back) ? Ground(scale) * back : Matrix4x4.Identity;

    /// <summary>The same movement in metres around the middle of the instance.</summary>
    internal static Matrix4x4 Tilt(float pitch, float roll, float rise, float lift) =>
        Matrix4x4.CreateTranslation(0, lift, 0) * Matrix4x4.CreateRotationZ(roll) * Matrix4x4.CreateRotationX(pitch) * Matrix4x4.CreateTranslation(0, rise - lift, 0);

    private static Matrix4x4 Tilt(float pitch, float roll, float rise, float lift, Vector3 scale)
    {
        Matrix4x4 metres = Tilt(pitch, roll, rise, lift);
        return Matrix4x4.CreateScale(scale) * metres * Matrix4x4.CreateScale(Vector3.One / scale);
    }

    private float Mix(Func<VehicleBody, float> read) => Before is { } before ? read(before) + (read(Now!) - read(before)) * Share : read(Now!);
}
