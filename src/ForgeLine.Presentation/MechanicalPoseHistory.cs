using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Presentation.Squads;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Extraction-owned cosmetic history, bounded and pruned to visible entities every tick.</summary>
internal sealed class MechanicalPoseHistory
{
    internal const int Capacity = 65_536;
    private Dictionary<EntityId, Entry> _previous = [];
    private Dictionary<EntityId, Entry> _current = [];
    private SimulationSessionId _session;
    private ulong _tick;
    private bool _initialized;
    private double _seconds;
    private double _step;

    public void Begin(SimulationSessionId session, ulong tick, double tickSeconds, ulong? first = null)
    {
        // UI-only refreshes can extract the same completed tick again. Keep
        // its already captured phase instead of treating it as a discontinuity.
        if (_initialized && session == _session && tick == _tick) return;
        bool contiguous = _initialized && session == _session && tick > _tick && (first ?? tick) <= _tick + 1;
        (_previous, _current) = (_current, _previous);
        _current.Clear();
        if (!contiguous) _previous.Clear();
        _initialized = true;
        _session = session;
        _step = contiguous ? (tick - _tick) * tickSeconds : 0;
        _tick = tick;
        _seconds = tick * tickSeconds;
    }

    /// <param name="raiseRate">How many radians a second a slow launcher turns up and down. 0 follows the aim at once.</param>
    public MechanicalPose Capture(EntityId entity, Vector3 position, Quaternion rotation,
        bool active, bool shot, float elevation, bool openDoor, bool allowDoorMotion = true, InfantryActionInput infantry = default,
        SquadInput squad = default, VehicleInput vehicle = default, AircraftInput aircraft = default, EntityId source = default, float raiseRate = 0)
    {
        // A completed tick owns one cosmetic pose per full entity identity.
        // In particular, a second extraction must not lose a one-shot recoil.
        if (_current.TryGetValue(entity, out Entry captured)) return captured.Pose;
        if (_current.Count >= Capacity) return default;
        bool found = _previous.TryGetValue(entity, out Entry previous);
        MechanicalPose pose = found ? previous.Pose : new MechanicalPose(true, 0, 0, _seconds, -1, elevation, 0);
        if (found && raiseRate > 0) elevation = pose.Elevation + Math.Clamp(elevation - pose.Elevation, -raiseRate * (float)_step, raiseRate * (float)_step);
        double travel = 0, ahead = 0;
        bool travels = false;
        InfantryMotion motion = default;
        if (found)
        {
            Vector3 delta = position - previous.Position;
            // Teleports reset visual travel instead of producing extreme wheel spin.
            if (delta.LengthSquared() < 400)
            {
                travels = true;
                travel = Vector3.Dot(delta, Vector3.Transform(Vector3.UnitZ, rotation));
                if (_step > 0 && infantry.Enabled)
                {
                    ahead = travel / _step;
                    float side = Vector3.Dot(delta, Vector3.Transform(Vector3.UnitX, rotation));
                    Quaternion turned = rotation * Quaternion.Conjugate(previous.Rotation);
                    double angle = 2 * Math.Atan2(turned.Y, turned.W);
                    motion = new(delta.Length() / _step, Math.Atan2(side, travel), Math.IEEERemainder(angle, 2 * Math.PI) / _step, (ahead - previous.Ahead) / _step);
                }
            }
        }
        float doorTarget = openDoor ? 1 : 0;
        float door = allowDoorMotion
            ? pose.Door + Math.Clamp(doorTarget - pose.Door, -(float)_step, (float)_step)
            : pose.Door;
        pose = pose with
        {
            TravelMeters = pose.TravelMeters + travel,
            ActiveSeconds = pose.ActiveSeconds + (active ? _step : 0),
            Seconds = _seconds,
            LastShotSeconds = shot ? _seconds : pose.LastShotSeconds,
            Elevation = elevation,
            Door = door
        };
        pose = pose with { Infantry = InfantryAnimationState.Advance(pose.Infantry, infantry, _step, motion,
            pose.LastShotSeconds < 0 ? -1 : pose.Seconds - pose.LastShotSeconds) };
        if (squad.Surroundings is not null && pose.Infantry.IsSpecified) pose = pose with { Infantry = pose.Infantry with
            { Soldiers = Soldiers(entity, position, rotation, pose, infantry, squad, found && travels ? previous : null), SoldiersBefore = null } };
        if (vehicle.Ground is not null)
            pose = pose with { Vehicle = new(Body(position, rotation, travel, shot, vehicle, found && travels ? previous : null)) };
        if (aircraft.Ground is not null)
        {
            // A wreck goes on with the lean and the turn of the aircraft that it was.
            AircraftBody? last = found ? previous.Pose.Aircraft.Now : aircraft.Condition >= AircraftCondition.Falling && _previous.TryGetValue(source, out Entry flying) ? flying.Pose.Aircraft.Now : null;
            pose = pose with { Aircraft = new(Hang(entity, position, rotation, aircraft, last, travels ? previous.Position : null)) { Hub = aircraft.Traits.Hub } };
        }
        _current.Add(entity, new Entry(position, pose, rotation, ahead));
        return pose;
    }

    private AircraftBody Hang(EntityId entity, Vector3 position, Quaternion rotation, in AircraftInput input, AircraftBody? last, Vector3? before)
    {
        float yaw = SquadMovement.YawOf(rotation);
        // In the air and on a deck this board is level.
        GroundBoard ground = input.IsAirborne || input.Condition == AircraftCondition.Falling ? default : input.Ground!.Below(position - new Vector3(0, input.Traits.Lift, 0), yaw,
            new Vector2(input.Size.X * VehiclePose.Side, input.Size.Z * VehiclePose.LastWheel) * .5f, 0);
        Vector3 velocity = before is { } place && _step > 0 ? (position - place) / (float)_step : last?.Velocity ?? default;
        return AircraftBody.Advance(last, input.Traits, new(ground, velocity, yaw, _seconds, _step, entity.Index * 0x9E3779B1u ^ entity.Generation, input.Condition, input.IsAirborne, input.EngineRuns) { IsLanding = input.IsLanding, Stores = input.Stores });
    }

    private VehicleBody Body(Vector3 position, Quaternion rotation, double travel, bool shot, in VehicleInput input, Entry? before)
    {
        VehicleBody? last = before?.Pose.Vehicle.Now;
        float yaw = SquadMovement.YawOf(rotation);
        GroundBoard ground = input.Ground!.Below(position - new Vector3(0, input.Traits.Lift, 0), yaw,
            new Vector2(input.Size.X * VehiclePose.Side, input.Size.Z * VehiclePose.LastWheel), input.Traits.WheelPlay);
        if (input.Wreck) return VehicleBody.Wreck(last, ground, input.Traits.Lift);
        double turned = before is { } earlier ? Math.IEEERemainder(yaw - SquadMovement.YawOf(earlier.Rotation), Math.Tau) : 0;
        return VehicleBody.Advance(last, input.Traits, new(ground, travel, turned, _step, input.Traits.Lift, shot, input.AimYaw)
            { Deployed = input.Deployed, Alert = input.Alert, Missiles = input.Missiles });
    }

    private SquadSoldiers? Soldiers(EntityId entity, Vector3 position, Quaternion rotation, in MechanicalPose pose, in InfantryActionInput input, in SquadInput squad, Entry? before)
    {
        if (input.Wreck)
        {
            // What is left of the squad falls where it stood. A wreck without that memory shows all of them.
            SquadSoldiers? fallen = before?.Pose.Infantry.Soldiers;
            if (fallen is null && _previous.TryGetValue(squad.Source, out Entry source) && source.Pose.Infantry.Soldiers is { } standing)
                fallen = SquadMovement.Fall(squad.Crew == 1 ? SquadMovement.Alone(0, standing[0]) : standing, squad.Hit, source.Position - new Vector3(0, squad.MiddleHeight, 0), source.Rotation, squad.Surroundings);
            return fallen is null ? null : SquadMovement.Lying(fallen, pose.Infantry.Phase, squad.Sunk);
        }
        Vector3 way = before is { } last ? position - last.Position : Vector3.Zero;
        SquadSoldiers? soldiers = before?.Pose.Infantry.Soldiers;
        // Whoever leaves a building appears in front of it.
        if (squad.Posts is null && soldiers is { Reach: > 0, OnRopes: false }) (soldiers, before) = (null, null);
        var step = new SquadStep(position - new Vector3(0, squad.MiddleHeight, 0), rotation, new(way.X, way.Z), _seconds, _step, squad.Strength, squad.IsCrew ? SquadSoldiers.CrewSeed(entity.Index * 0x9E3779B1u ^ entity.Generation, squad.Crew) : entity.Index * 0x9E3779B1u ^ entity.Generation, input,
                pose.LastShotSeconds < 0 ? -1 : pose.Seconds - pose.LastShotSeconds) { Hit = squad.Hit, HasSupport = squad.HasSupport, AimsAtArmor = squad.AimsAtArmor, Crew = squad.Crew, WeaponIsDown = squad.WeaponIsDown, HasMortar = squad.HasMortar, SteersDrones = squad.SteersDrones, SteersMissiles = squad.SteersMissiles, MissileFlies = squad.MissileFlies, Care = squad.Care, Work = squad.Work, Ropes = squad.Ropes };
        return squad.Posts is { } posts ? SquadMovement.Hold(soldiers, before?.Rotation ?? rotation, posts, step)
            : SquadMovement.Advance(soldiers, before?.Position ?? position, before?.Rotation ?? rotation, step, squad.Surroundings!);
    }

    internal double Seconds => _seconds;

    /// <summary>The soldiers of a visible squad in the last completed tick and where the squad was.</summary>
    internal bool TryGetSoldiersBefore(EntityId entity, out SquadSoldiers soldiers, out Vector3 position, out Quaternion rotation)
    {
        soldiers = null!; position = default; rotation = default;
        if (!_previous.TryGetValue(entity, out Entry previous) || previous.Pose.Infantry.Soldiers is not { } before) return false;
        (soldiers, position, rotation) = (before, previous.Position, previous.Rotation);
        return true;
    }

    /// <summary>A muzzle is measured on the mesh, where the first soldier stands in a fixed place. Here it goes along with him.</summary>
    internal Vector3 MoveMuzzle(EntityId squad, Vector3 position, Vector3 muzzle)
    {
        // Events come before the instances of their tick, so the soldiers of the last tick are the newest ones.
        if (!(_current.TryGetValue(squad, out Entry entry) || _previous.TryGetValue(squad, out entry))) return muzzle;
        if (entry.Pose.Vehicle.Now is { } body)
        {
            // The gun keeps its direction on a slope, but the vehicle carries it to another place.
            float turn = SquadMovement.YawOf(entry.Rotation), height = muzzle.Y - position.Y;
            Vector3 carried = Vector3.Transform(new Vector3(0, height, 0), VehiclePose.Tilt(body.Ground.Pitch, body.Ground.Roll, body.Ground.Rise, body.Lift));
            return muzzle + Vector3.Transform(carried - new Vector3(0, height, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn));
        }
        if (entry.Pose.Infantry.Soldiers is not { } soldiers || !soldiers[0].IsPresent) return muzzle;
        Soldier leader = soldiers[0];
        float yaw = SquadMovement.YawOf(entry.Rotation);
        Vector2 local = SquadMovement.Turned(new Vector2(muzzle.X - position.X, muzzle.Z - position.Z), -yaw);
        local = SquadMovement.Turned(SquadMovement.Turned(local - SquadSoldiers.MeshPlaces[0], leader.Turn) + leader.Place, yaw);
        return new(position.X + local.X, muzzle.Y + leader.Rise, position.Z + local.Y);
    }

    public bool HasMoved(EntityId entity) => _current.TryGetValue(entity, out var current) &&
        _previous.TryGetValue(entity, out var previous) &&
        Math.Abs(current.Pose.TravelMeters - previous.Pose.TravelMeters) > .02;

    /// <summary>Speed since the last tick. It is zero for whoever was not seen then or has jumped.</summary>
    public Vector3 Velocity(EntityId entity, Vector3 position) => _step > 0 && _previous.TryGetValue(entity, out Entry previous) &&
        Vector3.DistanceSquared(position, previous.Position) < 400 ? (position - previous.Position) / (float)_step : Vector3.Zero;

    private readonly record struct Entry(Vector3 Position, MechanicalPose Pose, Quaternion Rotation, double Ahead);
}
