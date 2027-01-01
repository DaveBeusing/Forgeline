using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>What counts in the lessons about transport, air defence, drones and aircraft. All of it is read from the finished tick.</summary>
public sealed partial class PracticeSession
{
    private const ulong SettledTick = 5;
    private const float DroneMeters = 100, FlightMeters = 200;
    private EntityId _truckOfTroops, _assault, _drones, _jammer, _gunship, _aircraft, _helicopter, _enemyDrones;
    private Vector3 _gunshipStart;
    private bool _wasAboard, _assaultHit, _helicopterHit, _gunshipHit, _flightHit;

    private void FindArms()
    {
        _truckOfTroops = Own(1, UnitIds.TroopTruck, PracticeLessons.TransportKey);
        _assault = Own(1, UnitIds.AssaultSquad, PracticeLessons.TransportKey);
        _drones = Own(1, UnitIds.ReconTeam, PracticeLessons.AirDefenceKey);
        _jammer = Own(1, UnitIds.JammingVehicle, PracticeLessons.AirDefenceKey);
        _helicopter = Own(2, UnitIds.TransportHelicopter, PracticeLessons.AirDefenceKey);
        _enemyDrones = Own(2, UnitIds.ReconTeam, PracticeLessons.AirDefenceKey);
        _gunship = Own(1, UnitIds.Gunship, PracticeLessons.FlightKey);
        _aircraft = Own(1, UnitIds.GroundAttackAircraft, PracticeLessons.FlightKey);
        if (_gunship.IsValid) _gunshipStart = PlaceOf(_runtime.Simulation.Entities, _gunship);

        EntityId Own(uint player, UnitId unit, string lesson) => _lesson.Key != lesson ? default :
            _runtime.GetBase(new(player)).StartingUnits.First(entity => _runtime.Simulation.Entities.GetComponent<UnitIdentity>(entity).UnitId == unit);
    }

    /// <summary>Without these units the lesson cannot be finished.</summary>
    private string? ArmsLost(EntityRegistry entities)
    {
        if (new[] { _truckOfTroops, _assault, _drones, _jammer, _gunship, _aircraft }.Any(unit => unit.IsValid && !Lives(entities, unit)))
            return "An owned practice unit or Core was destroyed. Retry from Pause.";
        return _enemyDrones.IsValid && !Done(PracticeGoal.JamDrone) && !Lives(entities, _enemyDrones) ? "The enemy recon team was destroyed before its drone was jammed. Retry from Pause." :
            _helicopter.IsValid && !Done(PracticeGoal.FindHelicopter) && !Lives(entities, _helicopter) ? "The helicopter was lost before you found it. Retry from Pause." : null;
    }

    private bool Done(PracticeGoal goal)
    {
        for (int index = 0; index < _completed.Length; index++) if (_lesson.Objectives[index].Goal == goal) return _completed[index].HasValue;
        return false;
    }

    private static bool Lives(EntityRegistry entities, EntityId unit) => entities.IsAlive(unit) && (!entities.TryGetComponent(unit, out HealthState health) || !health.IsDepleted);

    private void ObserveHit(EntityRegistry entities, EntityId source, EntityId target)
    {
        if (!entities.TryGetComponent(target, out ControllableEntity hit) || hit.Owner == _player) return;
        _assaultHit |= _assault.IsValid && source == _assault;
        _gunshipHit |= _gunship.IsValid && source == _gunship;
        _flightHit |= _aircraft.IsValid && source == _aircraft;
        _helicopterHit |= _helicopter.IsValid && target == _helicopter && entities.TryGetComponent(source, out ControllableEntity shooter) && shooter.Owner == _player;
    }

    private bool ArmsGoal(EntityRegistry entities, PracticeGoal goal, SimulationTick now)
    {
        switch (goal)
        {
            case PracticeGoal.Board:
                return Aboard();
            case PracticeGoal.Carry:
                return Aboard() && Near(PlaceOf(entities, _truckOfTroops), PracticeLessons.TrainingArea, PracticeLessons.NearMeters);
            case PracticeGoal.GetOut:
                _wasAboard |= Aboard();
                return _wasAboard && Done(PracticeGoal.Carry) && !entities.HasComponent<Passenger>(_assault) && Near(PlaceOf(entities, _assault), PracticeLessons.TrainingArea, PracticeLessons.NearMeters);
            case PracticeGoal.Assault:
                return _assaultHit && Done(PracticeGoal.GetOut);
            case PracticeGoal.DroneOut:
                return entities.TryGetComponent(_drones, out DroneLauncher launcher) && entities.IsAlive(launcher.Active) && DroneRules.TryPlaceOf(entities, _drones, out Vector3 team) &&
                    !Near(PlaceOf(entities, launcher.Active), team, DroneMeters);
            case PracticeGoal.FindHelicopter:
                return _runtime.Intelligence.IsEntityCurrentlyIdentified(UnitFactory.ToFactionId(_player), _helicopter);
            case PracticeGoal.JamDrone:
                return entities.TryGetComponent(_jammer, out Jammer jammer) && jammer.IsActive && entities.TryGetComponent(_enemyDrones, out DroneLauncher enemy) &&
                    entities.IsAlive(enemy.Active) && entities.HasComponent<Jammed>(enemy.Active);
            case PracticeGoal.HitHelicopter:
                return _helicopterHit;
            case PracticeGoal.Fly:
                return !Near(PlaceOf(entities, _gunship), _gunshipStart, FlightMeters);
            case PracticeGoal.GunshipHit:
                return _gunshipHit;
            case PracticeGoal.PadService:
                return Done(PracticeGoal.GunshipHit) && entities.TryGetComponent(_gunship, out Helicopter pad) && pad.Step == HelicopterStep.Ready && pad.Since.Value <= now.Value;
            case PracticeGoal.FlightHit:
                return _flightHit;
            default:
                return false;
        }

        bool Aboard() => entities.TryGetComponent(_assault, out Passenger seat) && seat.Vehicle == _truckOfTroops;
    }

    private static Vector3 PlaceOf(EntityRegistry entities, EntityId unit) => entities.TryGetComponent(unit, out WorldTransform place) ? place.Position : new(float.MaxValue / 4, 0, 0);

    private static bool Near(Vector3 left, Vector3 right, float meters) => Vector2.Distance(new(left.X, left.Z), new(right.X, right.Z)) <= meters;

    /// <summary>The training opponent keeps a drone over its helicopter. Nobody else gives orders on its side.</summary>
    private void FlyTrainingDrone(SimulationContext context)
    {
        if (_status == PracticeStatus.Active && context.Entities.TryGetComponent(_enemyDrones, out DroneLauncher launcher) && launcher.CanStart(context.Tick) && launcher.Order == DroneOrderKind.None)
            DroneRules.Order(context, new(2), [_enemyDrones], DroneOrderKind.Circle, PracticeLessons.TrainingArea, EntityId.Invalid);
    }

    /// <summary>Two plants, a pad and a field from the starting stock, with the usual price and time.</summary>
    private void BuildFields(SimulationContext context)
    {
        // The first ticks sort in the units of the start, which would stand in the way otherwise.
        if (_setup >= _setupResults.Length || _status != PracticeStatus.Active || context.Tick.Value < SettledTick) return;
        EntityId core = _runtime.GetBase(_player).CommandCore;
        Vector3 origin = PlaceOf(context.Entities, core);
        BuildingId building = _setup switch { 0 => BuildingIds.Airfield, 1 => BuildingIds.Helipad, _ => BuildingIds.PowerPlant };
        (Vector3 Place, BuildingOrientation Side)? found = null;
        if (building == BuildingIds.Airfield)
        {
            if (AirfieldSites.Find(_runtime.Services.BuildingPlacement, context.Entities, _player, 1) is [var site, ..]) found = (site.GroundPosition, site.Orientation);
        }
        else
            for (int ring = 3; ring <= 12 && found is null; ring++)
                for (int step = 0; step < 16 && found is null; step++)
                {
                    (float across, float along) = MathF.SinCos(step * MathF.Tau / 16);
                    Vector3 place = ConstructionGrid.Snap(origin + new Vector3(along, 0, across) * ring * 16, _runtime.Services.BuildingDefinitions[building], BuildingOrientation.North);
                    if (_runtime.Services.BuildingPlacement.Evaluate(context.Entities, _player, building, place, BuildingOrientation.North, playerGrid: true).IsValid) found = (place, BuildingOrientation.North);
                }

        if (found is { } spot)
        {
            var correlation = new PlayerCommandCorrelationId(ulong.MaxValue - (ulong)_setup);
            _setupResults[_setup] = correlation;
            new BuildCommand(_player, building, spot.Place, spot.Side, core, context.Tick, correlation, playerGrid: true).Execute(context);
        }
        else Fail("Practice setup has no valid placement. Retry the lesson.");
        _setup++;
    }
}
