using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Attacks from the air: which target is worth it, who flies there, and when they break off. Only contacts of the own side count.</summary>
public sealed partial class SkirmishOpponentSystem
{
    /// <summary>After this time without a task an air unit gets the best one that is left, at the latest a patrol.</summary>
    public const ulong IdleAirTicks = 3_000;
    private const ulong StrikeMemoryTicks = 1_200, AttackMemoryTicks = 200, DroneMemoryTicks = 40, PatrolTicks = 1_200, AttackTicks = 3_600, LandingTicks = 3_600, WarningTicks = 6_000, AskAgainTicks = 400;
    private const float DroneReachMeters = 850, WarningMeters = 260, BlastMeters = 40, NearBuildingMeters = 450, AirMarginMeters = 40, WayReachedMeters = 90;
    private const float LandingBeforeTargetMeters = 90, LandingFromHomeMeters = 500, SquadPickUpMeters = 350, DepotMeters = 260, NeedyMeters = 45;
    private const double FuelForTask = .45, AirHealthShare = AirFlightRules.LeastHealth, NeedySupply = .45, StockForFlights = 260;
    /// <summary>For so many seconds known weapons fire at a unit over its target.</summary>
    private const float GunshipReachMeters = 200;
    private const double GunshipSeconds = 14, StrikeSeconds = 5, LiftSeconds = 12;
    private const int LandingGuards = 1, SquadsAtHome = 4;

    private readonly record struct AirTarget(IntelligenceContact Contact, double Value, double Net, OpponentToolReason Reason, Vector3? Way);

    private readonly record struct AirWeapon(Vector3 Position, double DamagePerSecond, float Range, bool AirDefence);

    private void CommandAirForce(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration)
    {
        if ((configuration.Tools & AirTools) == 0 || AirLift is null) return;
        EntityRegistry entities = context.Entities;
        EntityId[] teams = configuration.Tools.HasFlag(OpponentTools.Drones) ? Take(entities.HasComponent<StrikeLauncher>) : [];
        EntityId[] flying = Take(unit => entities.HasComponent<AirLifter>(unit) || entities.HasComponent<Gunship>(unit) || entities.HasComponent<Aircraft>(unit));
        if (teams.Length + flying.Length == 0 && entities.GetComponentCount<OpponentAirTask>() == 0) return;

        AirWeapon[] weapons = [.. AirLift.KnownThreats(controller.Faction).Select(static known => new AirWeapon(known.Position, known.DamagePerSecond, known.Range, known.AirDefence))];
        foreach (EntityId warning in (EntityId[])[.. entities.Query<OpponentAirWarning>(QueryIterationOrder.StableByEntityIndex)])
            if (entities.GetComponent<OpponentAirWarning>(warning) is var old && old.Owner == controller.Player && old.Until <= context.Tick) entities.DestroyEntity(warning);

        if (teams.Length > 0) SendDrones(context, controller, owned, intelligence, configuration, weapons, teams);
        var busy = new HashSet<EntityId>();
        foreach (EntityId task in (EntityId[])[.. entities.Query<OpponentAirTask>(QueryIterationOrder.StableByEntityIndex)])
            if (entities.GetComponent<OpponentAirTask>(task).Owner == controller.Player) Follow(context, controller, owned, intelligence, weapons, task, busy);

        var idle = new Dictionary<EntityId, ulong>();
        foreach (EntityId unit in flying)
        {
            if (busy.Contains(unit)) { OnDuty(entities, unit, context.Tick); continue; }
            if (!entities.TryGetComponent(unit, out OpponentAirDuty duty)) OnDuty(entities, unit, context.Tick);
            if (IsReadyToFly(context, unit)) idle[unit] = entities.GetComponent<OpponentAirDuty>(unit).Last is var last && last < context.Tick ? context.Tick.Value - last.Value : 0;
            // Nobody waits in the air. On the pad it gets what it used.
            else if (entities.TryGetComponent(unit, out Helicopter helicopter) && helicopter.Step == HelicopterStep.Free && !AirLiftRules.IsBusy(entities, unit)) SendHome(context, controller, [unit]);
            // A base without fuel or ammunition lets it go half empty. It asks again, because a delivery may have come by now.
            else if (IsHalfServed(context, unit)) SendHome(context, controller, [unit]);
        }

        if (idle.Count == 0) return;
        if (configuration.Tools.HasFlag(OpponentTools.AirAttacks))
        {
            SendStrike(context, controller, owned, intelligence, weapons, idle);
            SendGunships(context, controller, owned, intelligence, weapons, idle);
            SendFighters(context, controller, owned, weapons, idle);
        }

        if (configuration.Tools.HasFlag(OpponentTools.AirLift))
        {
            SendSupplies(context, controller, owned, weapons, idle);
            LandSquads(context, controller, owned, intelligence, weapons, idle);
        }

        KeepWatch(context, controller, owned, weapons, idle);

        EntityId[] Take(Predicate<EntityId> matches)
        {
            EntityId[] units = [.. owned.CombatUnits.Where(unit => matches(unit)).Order()];
            owned.CombatUnits.RemoveAll(units.Contains);
            return units;
        }
    }

    private static void OnDuty(EntityRegistry entities, EntityId unit, SimulationTick tick)
    {
        if (entities.HasComponent<OpponentAirDuty>(unit)) entities.SetComponent(unit, new OpponentAirDuty(tick));
        else entities.AddComponent(unit, new OpponentAirDuty(tick));
    }

    /// <summary>It has fuel, ammunition and health for a task, and nothing else to do.</summary>
    private static bool IsReadyToFly(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (HealthShare(entities, unit) < AirHealthShare || entities.TryGetComponent(unit, out UnitCombatReadiness readiness) && readiness.Fuel < FuelForTask) return false;
        if (entities.TryGetComponent(unit, out Aircraft aircraft)) return aircraft.Step is AircraftStep.Ready or AircraftStep.Free && !entities.HasComponent<FlightMember>(unit);
        return entities.TryGetComponent(unit, out Helicopter helicopter) && helicopter.Step is HelicopterStep.Ready or HelicopterStep.Parked or HelicopterStep.Free && !helicopter.WantsService &&
            !AirLiftRules.IsBusy(entities, unit) && !(entities.TryGetComponent(unit, out Gunship gunship) && gunship.IsSpent);
    }

    private static bool IsHalfServed(SimulationContext context, EntityId unit) =>
        context.Entities.TryGetComponent(unit, out Helicopter helicopter) ? helicopter.Step == HelicopterStep.Ready && helicopter.Since.Value + AskAgainTicks <= context.Tick.Value
            : context.Entities.TryGetComponent(unit, out Aircraft aircraft) && aircraft.Step == AircraftStep.Ready && aircraft.Since.Value + AskAgainTicks <= context.Tick.Value;

    private static double HealthShare(EntityRegistry entities, EntityId unit) =>
        !entities.IsAlive(unit) || !entities.TryGetComponent(unit, out HealthState health) || health.IsDepleted ? 0 : health.Current / health.Maximum;

    /// <summary>What the units are worth now. Damage counts like a part of the price.</summary>
    private double WorthOf(EntityRegistry entities, OwnedState owned, IEnumerable<EntityId> units) =>
        units.Sum(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) ? PriceOf(type) * HealthShare(entities, unit) : 0);

    private static IEnumerable<EntityId> UnitsOf(OpponentAirTask task) => Enumerable.Range(0, OpponentAirTask.MaximumUnits).Select(task.Unit).Where(static unit => unit.IsValid);

    private void Begin(SimulationContext context, OwnedState owned, OpponentAirTaskKind kind, OpponentTools tool, OpponentToolReason reason, Dictionary<EntityId, ulong> idle,
        EntityId[] units, Vector3 place, double value, IntelligenceContactKey? target = null, Vector3? way = null)
    {
        EntityRegistry entities = context.Entities;
        entities.AddComponent(entities.CreateEntity(), new OpponentAirTask(owned.Player, kind, target, place, way, context.Tick, value, WorthOf(entities, owned, units), false, units[0],
            units.ElementAtOrDefault(1), units.ElementAtOrDefault(2), units.ElementAtOrDefault(3)));
        foreach (EntityId unit in units)
            if (idle.Remove(unit)) OnDuty(entities, unit, context.Tick);
        Record(context, owned.Player, tool, reason);
    }

    private static void SendHome(SimulationContext context, SkirmishOpponentController controller, EntityId[] units)
    {
        EntityId[] left = [.. units.Where(unit => context.Entities.IsAlive(unit) && !context.Entities.HasComponent<Passenger>(unit))];
        if (left.Length > 0) new ResupplyCommand(controller.Player, left, context.Tick).Execute(context);
    }

    // Looks after a task until it is done, until time is up, or until it has cost more than it is worth.
    private void Follow(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, AirWeapon[] weapons, EntityId id, HashSet<EntityId> busy)
    {
        EntityRegistry entities = context.Entities;
        OpponentAirTask task = entities.GetComponent<OpponentAirTask>(id);
        EntityId[] units = [.. UnitsOf(task).Where(unit => HealthShare(entities, unit) > 0)];
        ulong age = context.Tick.Value - task.Since.Value;
        IntelligenceContact? target = task.Target is { } key ? Find(intelligence, key) : null;
        double lost = task.Price - WorthOf(entities, owned, units);
        bool failed = lost > task.Value, done = units.Length == 0 || failed;
        switch (task.Kind)
        {
            case OpponentAirTaskKind.Gunships when !done:
                // Air defence that was found on the way counts as well.
                if (target is { } victim && Gain(weapons, FiringPlace(entities, units[0], victim.LastKnownPosition), GunshipSeconds, units, task.Value, entities, owned) < 0) (failed, done) = (true, true);
                else if (target is null || age > AttackTicks || units.All(unit => entities.GetComponent<Gunship>(unit).IsSpent)) done = true;
                else if (task.Way is { } corner)
                {
                    if (units.Any(unit => HorizontalDistanceSquared(PositionOf(entities, unit), corner) > WayReachedMeters * WayReachedMeters)) break;
                    entities.SetComponent(id, task with { Way = null });
                    AttackFromTheAir(context, controller, units, target.Value);
                }
                else if (units.Any(unit => !entities.HasComponent<CombatOrderState>(unit) && entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Free)) AttackFromTheAir(context, controller, units, target.Value);
                break;
            case OpponentAirTaskKind.Strike or OpponentAirTaskKind.Escort when !done:
                done = age > 200 && !units.Any(entities.HasComponent<FlightMember>) || age > AttackTicks;
                break;
            case OpponentAirTaskKind.Patrol when !done:
                done = age > PatrolTicks || age > 200 && units.All(unit => entities.HasComponent<Aircraft>(unit) && !entities.HasComponent<FlightMember>(unit));
                break;
            case OpponentAirTaskKind.Supply when !done:
                done = age > 100 && !AirLiftRules.IsBusy(entities, task.First) || age > LandingTicks;
                failed = done && entities.TryGetComponent(task.First, out AirLifter carrier) && carrier.Last is LiftBreak.EnemyFire or LiftBreak.AirDefence;
                break;
            case OpponentAirTaskKind.Landing when !done:
                (done, failed) = FollowLanding(context, controller, id, task, units, target, age);
                break;
        }

        if (!done)
        {
            busy.UnionWith(units);
            owned.CombatUnits.RemoveAll(busy.Contains);
            return;
        }

        entities.DestroyEntity(id);
        if (failed)
        {
            entities.AddComponent(entities.CreateEntity(), new OpponentAirWarning(owned.Player, task.Kind, task.Place, new(context.Tick.Value + WarningTicks)));
            Record(context, owned.Player, task.Kind is OpponentAirTaskKind.Landing or OpponentAirTaskKind.Supply ? OpponentTools.AirLift : OpponentTools.AirAttacks, OpponentToolReason.TooManyLosses);
        }

        // Squads go on on foot, and aircraft land by themselves after a flight.
        if (task.Kind is OpponentAirTaskKind.Gunships or OpponentAirTaskKind.Patrol || failed)
            SendHome(context, controller, [.. units.Where(unit => entities.HasComponent<Helicopter>(unit) && !AirLiftRules.IsBusy(entities, unit) || entities.HasComponent<Aircraft>(unit))]);
    }

    // The helicopter flies back by itself. The squads attack what they came for and then belong to the army again.
    private static (bool Done, bool Failed) FollowLanding(SimulationContext context, SkirmishOpponentController controller, EntityId id, OpponentAirTask task, EntityId[] units, IntelligenceContact? target, ulong age)
    {
        EntityRegistry entities = context.Entities;
        EntityId helicopter = task.First;
        EntityId[] squads = [.. units.Where(unit => unit != helicopter)];
        if (squads.Length == 0 || age > LandingTicks) return (true, squads.Length == 0);
        if (task.Landed) return (target is null, false);
        if (age < 100 || squads.Any(entities.HasComponent<Passenger>) || entities.IsAlive(helicopter) && AirLiftRules.IsBusy(entities, helicopter) && !squads.All(squad => IsNear(squad, task.Place))) return (false, false);
        bool arrived = squads.Any(squad => IsNear(squad, task.Place));
        if (!arrived) return (true, entities.TryGetComponent(helicopter, out AirLifter lifter) && lifter.Last != LiftBreak.None);
        entities.SetComponent(id, task with { Landed = true });
        new AttackMoveCommand(controller.Player, squads, target?.LastKnownPosition ?? task.Place, context.Tick).Execute(context);
        return (false, false);

        bool IsNear(EntityId squad, Vector3 place) => !entities.HasComponent<Passenger>(squad) && HorizontalDistanceSquared(PositionOf(entities, squad), place) < 200 * 200;
    }

    private static IntelligenceContact? Find(FactionIntelligenceSnapshot intelligence, IntelligenceContactKey key)
    {
        foreach (IntelligenceContact contact in intelligence.Contacts) if (contact.ContactKey == key) return contact;
        return null;
    }

    private void AttackFromTheAir(SimulationContext context, SkirmishOpponentController controller, EntityId[] units, in IntelligenceContact target)
    {
        if (_intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, target.ContactKey, out EntityId enemy) && context.Entities.IsAlive(enemy))
            new AttackCommand(controller.Player, units, enemy, context.Tick, GunThreatMeters).Execute(context);
        else new AttackMoveCommand(controller.Player, units, target.LastKnownPosition, context.Tick).Execute(context);
    }

    /// <summary>What the units would probably win or lose over a place. Whoever is shot down destroys nothing, so known weapons there count twice.</summary>
    private double Gain(AirWeapon[] weapons, Vector3 place, double seconds, IReadOnlyCollection<EntityId> units, double value, EntityRegistry entities, OwnedState owned)
    {
        double damage = seconds * weapons.Where(weapon => Reaches(weapon, place)).Sum(static weapon => weapon.DamagePerSecond);
        double health = units.Sum(unit => entities.TryGetComponent(unit, out HealthState state) ? state.Current : 0);
        double loss = health <= 0 ? 1 : Math.Min(1, damage * .5 / health);
        return value * (1 - loss) - WorthOf(entities, owned, units) * loss;
    }

    /// <summary>Gunships fire from this far away, so weapons with less reach cost them little.</summary>
    private static Vector3 FiringPlace(EntityRegistry entities, EntityId gunship, Vector3 target)
    {
        Vector3 way = (PositionOf(entities, gunship) - target) with { Y = 0 };
        return way.Length() <= GunshipReachMeters ? target + way : target + Vector3.Normalize(way) * GunshipReachMeters;
    }

    private static bool Reaches(in AirWeapon weapon, Vector3 place) => HorizontalDistanceSquared(weapon.Position, place) <= weapon.Range * weapon.Range;

    /// <summary>Whether known air defence reaches the straight way.</summary>
    private static bool IsClear(AirWeapon[] weapons, Vector3 from, Vector3 to) =>
        !weapons.Any(weapon => weapon.AirDefence && DistanceToWay(weapon.Position, from, to) < weapon.Range + AirMarginMeters);

    private static float DistanceToWay(Vector3 place, Vector3 from, Vector3 to)
    {
        Vector2 start = new(from.X, from.Z), way = new Vector2(to.X, to.Z) - start, point = new Vector2(place.X, place.Z) - start;
        float share = way.LengthSquared() < 1 ? 0 : Math.Clamp(Vector2.Dot(point, way) / way.LengthSquared(), 0, 1);
        return Vector2.Distance(point, way * share);
    }

    /// <summary>One turn that leads around known air defence. Nothing when every way is in its reach.</summary>
    private bool TryFindWay(AirWeapon[] weapons, Vector3 from, Vector3 to, out Vector3? corner)
    {
        corner = null;
        // Air defence next to the target cannot be avoided. The risk of the target already contains it.
        AirWeapon[] onTheWay = [.. weapons.Where(weapon => weapon.AirDefence && HorizontalDistanceSquared(weapon.Position, to) > (weapon.Range + AirMarginMeters) * (weapon.Range + AirMarginMeters))];
        if (IsClear(onTheWay, from, to)) return true;
        Vector3 way = (to - from) with { Y = 0 };
        Vector3 side = Vector3.Normalize(new Vector3(way.Z, 0, -way.X));
        foreach (float distance in (ReadOnlySpan<float>)[300, -300, 600, -600, 900, -900])
            foreach (float share in (ReadOnlySpan<float>)[.5f, .3f, .7f])
            {
                Vector3 place = from + way * share + side * distance;
                if (place.X < 60 || place.Z < 60 || place.X > _battlefield.Metadata.WidthMeters - 60 || place.Z > _battlefield.Metadata.HeightMeters - 60 ||
                    !IsClear(onTheWay, from, place) || !IsClear(onTheWay, place, to)) continue;
                corner = place;
                return true;
            }
        return false;
    }

    private static bool IsWarned(EntityRegistry entities, PlayerId player, OpponentAirTaskKind kind, Vector3 place)
    {
        foreach (EntityId id in entities.Query<OpponentAirWarning>())
            if (entities.GetComponent<OpponentAirWarning>(id) is var warning && warning.Owner == player && warning.Kind == kind && HorizontalDistanceSquared(warning.Place, place) < WarningMeters * WarningMeters) return true;
        return false;
    }

    /// <summary>What an identified contact is worth: the price of a unit, a part of the price of a building.</summary>
    private double ValueOf(in IntelligenceContact contact)
    {
        if (!contact.IsIdentified || contact.IsAir || IsIgnoredIdentity(contact.IdentityKey)) return 0;
        if (_units.TryGet(new(contact.IdentityKey), out UnitDefinition? unit))
            return PriceOf(unit!.Id) * (unit.Roles.Has(UnitRole.Artillery | UnitRole.AirDefence | UnitRole.SupplyTruck) ? 1.5 : 1);
        if (!BattlefieldContactIdentity.TryGetBuilding(contact.IdentityKey, out BuildingId building)) return 0;
        if (building == BuildingIds.CommandCore) return 900;
        return _buildings.TryGet(building, out BuildingDefinition? definition) ? definition!.Costs.Sum(static cost => cost.Quantity) * (BattlefieldContactIdentity.IsGunPosition(contact.IdentityKey) ? 2 : 1) : 0;
    }

    /// <summary>Whoever waits longer accepts less. After a while everything counts that costs no more than it brings.</summary>
    private static double Demand(double price, ulong idle) => price * .15 * Math.Max(0, 1 - idle / (double)IdleAirTicks);

    // Each team takes the vehicle that is worth most and has the least protection. Two teams never take the same one.
    private void SendDrones(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, SkirmishOpponentConfiguration configuration, AirWeapon[] weapons, EntityId[] teams)
    {
        EntityRegistry entities = context.Entities;
        var taken = new HashSet<EntityId>();
        var busy = new HashSet<EntityId>();
        foreach (EntityId team in teams)
        {
            if (!entities.TryGetComponent(team, out CombatOrderState order) || order.Kind != CombatOrderKind.Attack || !entities.IsAlive(order.ExplicitTarget) || !entities.GetComponent<StrikeLauncher>(team).CanLaunch &&
                entities.GetComponent<StrikeLauncher>(team).InAir == 0 || !_intelligence.IsEntityCurrentlyIdentified(controller.Faction, order.ExplicitTarget)) continue;
            busy.Add(team);
            taken.Add(order.ExplicitTarget);
        }

        foreach (EntityId team in teams)
        {
            if (busy.Contains(team) || HasOwnTask(entities, team) || entities.HasComponent<ResupplyOrder>(team) || !entities.GetComponent<StrikeLauncher>(team).CanLaunch) continue;
            Vector3 position = PositionOf(entities, team);
            EntityId best = default;
            double most = 0;
            foreach (IntelligenceContact contact in intelligence.Contacts)
            {
                if (contact.LastSeenTick.Value + DroneMemoryTicks < context.Tick.Value || ClassOf(contact.IdentityKey) is not (TargetClass.LightVehicle or TargetClass.ArmoredVehicle)) continue;
                float distance = HorizontalDistanceSquared(position, contact.LastKnownPosition);
                double worth = ValueOf(contact);
                if (worth <= 0 || distance > DroneReachMeters * DroneReachMeters || distance < 80 * 80) continue;
                worth /= (1 + .8 * weapons.Count(weapon => weapon.AirDefence && Reaches(weapon, contact.LastKnownPosition)) + .1 * Companions(intelligence, contact)) * (1 + MathF.Sqrt(distance) / 2_000);
                if (worth <= most || IsJammed(intelligence, contact.LastKnownPosition) || !_intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, contact.ContactKey, out EntityId target) ||
                    !entities.IsAlive(target) || taken.Contains(target)) continue;
                (best, most) = (target, worth);
            }

            if (!best.IsValid) continue;
            taken.Add(best);
            busy.Add(team);
            new AttackCommand(controller.Player, [team], best, context.Tick, GunThreatMeters).Execute(context);
            Record(context, controller.Player, OpponentTools.Drones, OpponentToolReason.IdentifiedEnemy);
        }

        PlaceBehindTheLine(context, controller, owned, configuration, teams, DroneTeamsBehindLineMeters, SupportHomeDistanceMeters, SupportSpacingMeters, busy);
    }

    private const float DroneTeamsBehindLineMeters = 220;

    private static int Companions(FactionIntelligenceSnapshot intelligence, IntelligenceContact target) =>
        intelligence.Contacts.Count(contact => contact.ContactKey != target.ContactKey && !contact.IsAir && HorizontalDistanceSquared(contact.LastKnownPosition, target.LastKnownPosition) < 80 * 80);

    private static bool IsJammed(FactionIntelligenceSnapshot intelligence, Vector3 place) =>
        intelligence.Contacts.Any(contact => contact.IsIdentified && UnitRoles.Is(new(contact.IdentityKey), UnitRole.Jammer) && HorizontalDistanceSquared(contact.LastKnownPosition, place) < 220 * 220);

    // Launchers and guns that were located, positions and industry. What stands close together counts together.
    private void SendStrike(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityRegistry entities = context.Entities;
        EntityId[] aircraft = [.. idle.Keys.Where(unit => entities.HasComponent<Aircraft>(unit) && !entities.HasComponent<AirFighter>(unit)).Order().Take(2)];
        if (aircraft.Length == 0) return;
        ulong waited = aircraft.Max(unit => idle[unit]);
        AirTarget? best = null;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            bool isUnit = ClassOf(contact.IdentityKey) is not null;
            bool bridge = contact.IdentityKey == BridgeCombat.IdentityKey;
            if (contact.IsAir || !contact.IsIdentified || isUnit && contact.LastSeenTick.Value + StrikeMemoryTicks < context.Tick.Value) continue;
            if (isUnit && contact.LastSeenTick.Value + AttackMemoryTicks < context.Tick.Value && !UnitRoles.Is(new(contact.IdentityKey), UnitRole.Artillery | UnitRole.AirDefence)) continue;
            Vector3 place = contact.LastKnownPosition;
            double value = bridge ? BridgeValue(context, controller, owned, intelligence, place) : ValueOf(contact);
            if (value <= 0 || IsWarned(entities, owned.Player, OpponentAirTaskKind.Strike, place) || HasOwnNear(entities, owned, place, 70)) continue;
            if (!bridge)
                foreach (IntelligenceContact other in intelligence.Contacts)
                    if (other.ContactKey != contact.ContactKey && HorizontalDistanceSquared(other.LastKnownPosition, place) < BlastMeters * BlastMeters && other.LastSeenTick.Value + AttackMemoryTicks >= context.Tick.Value) value += .5 * ValueOf(other);
            // A launcher that is gone opens the sky for everybody else.
            value *= IsAirDefence(contact.IdentityKey) ? 1.2 : .6;
            double net = Gain(weapons, place, StrikeSeconds, aircraft, value, entities, owned);
            net /= 1 + Vector3.Distance(place, controller.HomePosition) / 8_000;
            if (net < Demand(WorthOf(entities, owned, aircraft) * .5, waited) || best is { } known && known.Net >= net) continue;
            best = new(contact, value, net, bridge ? OpponentToolReason.EnemyBridgehead : IsAirDefence(contact.IdentityKey) ? OpponentToolReason.LocatedLauncher : isUnit ? OpponentToolReason.IdentifiedEnemy :
                IsStrongpoint(contact.IdentityKey) ? OpponentToolReason.KnownStrongpoint : OpponentToolReason.KnownIndustry, null);
        }

        if (best is not { } choice) return;
        AircraftLoad load = choice.Reason == OpponentToolReason.LocatedLauncher ? AircraftLoad.Clusters : choice.Reason == OpponentToolReason.IdentifiedEnemy ? AircraftLoad.Rockets : AircraftLoad.Bombs;
        new SetAircraftLoadCommand(controller.Player, aircraft, load, context.Tick).Execute(context);
        EntityId? enemy = _intelligence.TryResolveCurrentlyIdentifiedEntity(controller.Faction, choice.Contact.ContactKey, out EntityId found) && entities.IsAlive(found) ? found : null;
        var strike = new MoveEntitiesCommand(controller.Player, aircraft, choice.Contact.LastKnownPosition, context.Tick, shape: new() { Flight = FlightOrderKind.Strike, FlightTarget = enemy });
        strike.Execute(context);
        if (strike.AcceptedTargetCount == 0) return;
        EntityId[] escorts = !IsContested(owned) ? [] : [.. idle.Keys.Where(entities.HasComponent<AirFighter>).Order().Take(OpponentAirTask.MaximumUnits)];
        if (escorts.Length > 0)
        {
            new MoveEntitiesCommand(controller.Player, escorts, choice.Contact.LastKnownPosition, context.Tick, shape: new() { Flight = FlightOrderKind.Escort, FlightTarget = aircraft[0] }).Execute(context);
            Begin(context, owned, OpponentAirTaskKind.Escort, OpponentTools.AirAttacks, OpponentToolReason.KnownAircraft, idle, escorts, choice.Contact.LastKnownPosition, WorthOf(entities, owned, aircraft));
        }

        Begin(context, owned, OpponentAirTaskKind.Strike, OpponentTools.AirAttacks, choice.Reason, idle, aircraft, choice.Contact.LastKnownPosition, choice.Value, choice.Contact.ContactKey);
    }

    private static bool IsAirDefence(uint identityKey) => identityKey == BattlefieldContactIdentity.AirDefencePosition || UnitRoles.Is(new(identityKey), UnitRole.AirDefence);

    // A bridge is only worth a flight while enemies come over it, and not when the own troops need it.
    private static double BridgeValue(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, Vector3 bridge)
    {
        if (HasOwnNear(context.Entities, owned, bridge, 250)) return 0;
        int enemies = intelligence.Contacts.Count(contact => contact.IsIdentified && !contact.IsAir && !BattlefieldContactIdentity.IsBuilding(contact.IdentityKey) &&
            contact.LastSeenTick.Value + AttackMemoryTicks >= context.Tick.Value && HorizontalDistanceSquared(contact.LastKnownPosition, bridge) < 150 * 150);
        return enemies < 3 ? 0 : 250 * enemies;
    }

    private static bool HasOwnNear(EntityRegistry entities, OwnedState owned, Vector3 place, float meters) =>
        owned.CombatUnits.Exists(unit => HorizontalDistanceSquared(PositionOf(entities, unit), place) < meters * meters);

    // A breakthrough towards the own buildings comes first. Otherwise gunships look for what is worth most and has the least protection.
    private void SendGunships(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityRegistry entities = context.Entities;
        EntityId[] gunships = [.. idle.Keys.Where(entities.HasComponent<Gunship>).Order().Take(OpponentAirTask.MaximumUnits)];
        if (gunships.Length == 0) return;
        ulong waited = gunships.Max(unit => idle[unit]);
        Vector3 start = PositionOf(entities, gunships[0]);
        double price = WorthOf(entities, owned, gunships);
        AirTarget? best = null;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (contact.LastSeenTick.Value + AttackMemoryTicks < context.Tick.Value || ClassOf(contact.IdentityKey) is null) continue;
            Vector3 place = contact.LastKnownPosition;
            double value = ValueOf(contact);
            if (value <= 0 || IsWarned(entities, owned.Player, OpponentAirTaskKind.Gunships, place)) continue;
            foreach (IntelligenceContact other in intelligence.Contacts)
                if (other.ContactKey != contact.ContactKey && other.LastSeenTick.Value + AttackMemoryTicks >= context.Tick.Value && HorizontalDistanceSquared(other.LastKnownPosition, place) < 100 * 100) value += .3 * ValueOf(other);
            bool breakthrough = owned.Buildings.Exists(building => entities.HasComponent<WorldTransform>(building) && HorizontalDistanceSquared(PositionOf(entities, building), place) < NearBuildingMeters * NearBuildingMeters);
            if (breakthrough) value *= 2;
            double net = Gain(weapons, FiringPlace(entities, gunships[0], place), GunshipSeconds, gunships, value, entities, owned) / (1 + Vector3.Distance(place, start) / 3_000);
            if (net < Demand(price, waited) || best is { } known && known.Net >= net || !TryFindWay(weapons, start, place, out Vector3? way)) continue;
            best = new(contact, value, net, breakthrough ? OpponentToolReason.Breakthrough : OpponentToolReason.IdentifiedEnemy, way);
        }

        if (best is not { } choice) return;
        if (choice.Way is { } corner) new MoveEntitiesCommand(controller.Player, gunships, corner, context.Tick).Execute(context);
        else AttackFromTheAir(context, controller, gunships, choice.Contact);
        Begin(context, owned, OpponentAirTaskKind.Gunships, OpponentTools.AirAttacks, choice.Reason, idle, gunships, choice.Contact.LastKnownPosition, choice.Value, choice.Contact.ContactKey, choice.Way);
    }

    // Fighters wait on the ground until an aircraft is known, and then meet it in front of the base.
    private void SendFighters(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityRegistry entities = context.Entities;
        if (!IsContested(owned) || owned.AirThreat.LastSeen.Value + StrikeMemoryTicks < context.Tick.Value) return;
        EntityId[] fighters = [.. idle.Keys.Where(entities.HasComponent<AirFighter>).Order().Take(OpponentAirTask.MaximumUnits)];
        if (fighters.Length == 0) return;
        Vector3 place = owned.AirThreat.Place;
        if (weapons.Any(weapon => weapon.AirDefence && Reaches(weapon, place))) place = Vector3.Lerp(controller.HomePosition, place, .4f);
        Patrol(context, controller, owned, idle, fighters, place, OpponentToolReason.KnownAircraft);
    }

    private void Patrol(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, Dictionary<EntityId, ulong> idle, EntityId[] units, Vector3 place, OpponentToolReason reason)
    {
        EntityId[] aircraft = [.. units.Where(context.Entities.HasComponent<Aircraft>)], helicopters = [.. units.Except(aircraft)];
        if (aircraft.Length > 0) new MoveEntitiesCommand(controller.Player, aircraft, place, context.Tick, shape: new() { Flight = FlightOrderKind.Patrol }).Execute(context);
        if (helicopters.Length > 0) new MoveEntitiesCommand(controller.Player, helicopters, place, context.Tick).Execute(context);
        Begin(context, owned, OpponentAirTaskKind.Patrol, units.All(context.Entities.HasComponent<AirLifter>) ? OpponentTools.AirLift : OpponentTools.AirAttacks, reason, idle, units, place, 0.25 * WorthOf(context.Entities, owned, units));
    }

    /// <summary>The own troops that are farthest from home and out of reach of known air defence, or the way to them.</summary>
    private static Vector3 SafeFront(EntityRegistry entities, SkirmishOpponentController controller, OwnedState owned, AirWeapon[] weapons)
    {
        Vector3 front = owned.CombatUnits.Where(entities.HasComponent<WorldTransform>).Select(unit => PositionOf(entities, unit)).Where(place => IsClear(weapons, controller.HomePosition, place))
            .OrderByDescending(place => HorizontalDistanceSquared(place, controller.HomePosition)).FirstOrDefault(controller.HomePosition);
        return front;
    }

    // Nobody stands around with full tanks while the army fights. What they see on a patrol helps everybody.
    private void KeepWatch(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityId[] waiting = [.. idle.Where(static unit => unit.Value >= IdleAirTicks).Select(static unit => unit.Key).Order().Take(OpponentAirTask.MaximumUnits)];
        if (waiting.Length > 0) Patrol(context, controller, owned, idle, waiting, SafeFront(context.Entities, controller, owned, weapons), OpponentToolReason.WatchTheFront);
    }

    // Troops far from every depot get what they lack most.
    private void SendSupplies(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityRegistry entities = context.Entities;
        if (idle.Keys.Where(unit => AirSupplyRules.CanCarry(entities, unit)).Order().FirstOrDefault() is not { IsValid: true } helicopter) return;
        bool insists = idle[helicopter] >= IdleAirTicks / 2;
        double limit = insists ? .8 : NeedySupply;
        (Vector3 Place, CargoLoad Load, double Need) best = default;
        foreach (EntityId unit in owned.CombatUnits)
        {
            if (!entities.TryGetComponent(unit, out UnitCombatReadiness readiness) || Math.Min(readiness.Ammunition, readiness.Fuel) >= limit) continue;
            Vector3 place = PositionOf(entities, unit);
            if (HorizontalDistanceSquared(place, controller.HomePosition) < DepotMeters * DepotMeters || owned.SupplyDepots.Exists(depot => HorizontalDistanceSquared(depot.Position, place) < DepotMeters * DepotMeters) ||
                IsWarned(entities, owned.Player, OpponentAirTaskKind.Supply, place)) continue;
            double fuel = 0, ammunition = 0;
            foreach (EntityId near in owned.CombatUnits)
            {
                if (HorizontalDistanceSquared(PositionOf(entities, near), place) > NeedyMeters * NeedyMeters || !entities.TryGetComponent(near, out UnitCombatReadiness state)) continue;
                fuel += 1 - state.Fuel;
                ammunition += 1 - state.Ammunition;
            }
            if (Math.Max(fuel, ammunition) <= best.Need || !IsClear(weapons, controller.HomePosition, place)) continue;
            CargoLoad load = fuel > ammunition ? CargoLoad.Fuel : CargoLoad.Ammunition;
            if (HasStock(load)) best = (place, load, Math.Max(fuel, ammunition));
        }

        if (best.Need <= 0) return;
        new SetAirCargoCommand(controller.Player, [helicopter], AirCargoSetting.Once, 1, context.Tick).Execute(context);
        new MoveEntitiesCommand(controller.Player, [helicopter], best.Place, context.Tick, shape: new() { Transport = TransportOrder.Deliver, Load = best.Load }).Execute(context);
        if (AirLiftRules.IsBusy(entities, helicopter))
            Begin(context, owned, OpponentAirTaskKind.Supply, OpponentTools.AirLift, OpponentToolReason.CutOff, idle, [helicopter], best.Place, PriceOf(UnitIds.TransportHelicopter) * .5);

        bool HasStock(CargoLoad load) => owned.Buildings.Exists(building => AirSupplyRules.IsSource(entities, building, owned.Player) && entities.TryGetComponent(building, out InventoryStorage storage) &&
            AirSupplyRules.Offer(_inventories, storage.InventoryId, load, StockForFlights) >= AirSupplyRules.LoadQuantity);
    }

    // Buildings, guns and bridges behind the front, where hardly anybody is known to stand.
    private void LandSquads(SimulationContext context, SkirmishOpponentController controller, OwnedState owned, FactionIntelligenceSnapshot intelligence, AirWeapon[] weapons, Dictionary<EntityId, ulong> idle)
    {
        EntityRegistry entities = context.Entities;
        if (idle.Keys.Where(unit => AirSupplyRules.CanCarry(entities, unit)).Order().FirstOrDefault() is not { IsValid: true } helicopter) return;
        Vector3 start = PositionOf(entities, helicopter);
        EntityId[] squads = [.. owned.CombatUnits.Where(unit => owned.UnitByEntity.TryGetValue(unit, out UnitId type) && UnitRoles.Is(type, UnitRole.LineInfantry) && HealthShare(entities, unit) > .7 &&
            !HasOwnTask(entities, unit) && !entities.HasComponent<ResupplyOrder>(unit) && !(entities.TryGetComponent(unit, out WeaponState weapon) && weapon.Target.IsValid) &&
            HorizontalDistanceSquared(PositionOf(entities, unit), start) < SquadPickUpMeters * SquadPickUpMeters)
            .OrderBy(unit => HorizontalDistanceSquared(PositionOf(entities, unit), start)).ThenBy(static unit => unit).Take(OpponentAirTask.MaximumUnits - 1)];
        if (squads.Length < 2 || LineInfantry(owned) < SquadsAtHome + squads.Length) return;
        EntityId[] group = [helicopter, .. squads];
        AirTarget? best = null;
        Vector3 landing = default;
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (!contact.IsIdentified || contact.IsAir || ClassOf(contact.IdentityKey) is not null && (!UnitRoles.Is(new(contact.IdentityKey), UnitRole.Artillery) || contact.LastSeenTick.Value + StrikeMemoryTicks < context.Tick.Value) ||
                BattlefieldContactIdentity.TryGetBuilding(contact.IdentityKey, out BuildingId building) && (building == BuildingIds.CommandCore || IsStrongpoint(contact.IdentityKey) || IsAirDefence(contact.IdentityKey))) continue;
            Vector3 place = contact.LastKnownPosition;
            double value = contact.IdentityKey == BridgeCombat.IdentityKey ? 200 : ValueOf(contact);
            if (value <= 0 || HorizontalDistanceSquared(place, controller.HomePosition) < LandingFromHomeMeters * LandingFromHomeMeters || HasOwnNear(entities, owned, place, 250) ||
                intelligence.Contacts.Count(other => other.IsIdentified && !other.IsAir && other.ContactKey != contact.ContactKey && ClassOf(other.IdentityKey) is not null && !UnitRoles.Is(new(other.IdentityKey), UnitRole.Truck | UnitRole.Artillery) &&
                    HorizontalDistanceSquared(other.LastKnownPosition, place) < 200 * 200) > LandingGuards) continue;
            Vector3 back = (controller.HomePosition - place) with { Y = 0 };
            Vector3 spot = place + Vector3.Normalize(back) * LandingBeforeTargetMeters;
            if (IsWarned(entities, owned.Player, OpponentAirTaskKind.Landing, spot) || !IsClear(weapons, start, spot)) continue;
            double net = Gain(weapons, spot, LiftSeconds, [helicopter], value, entities, owned) / (1 + Vector3.Distance(spot, start) / 4_000);
            if (net < Demand(WorthOf(entities, owned, group) * .5, idle[helicopter]) || best is { } known && known.Net >= net) continue;
            best = new(contact, value, net, OpponentToolReason.BehindTheFront, null);
            landing = spot;
        }

        if (best is not { } choice) return;
        new MoveEntitiesCommand(controller.Player, group, landing, context.Tick, shape: new() { Transport = TransportOrder.Land }).Execute(context);
        if (!AirLiftRules.IsBusy(entities, helicopter)) return;
        Begin(context, owned, OpponentAirTaskKind.Landing, OpponentTools.AirLift, choice.Reason, idle, group, landing, Math.Max(choice.Value, WorthOf(entities, owned, group) * .6), choice.Contact.ContactKey);
        owned.CombatUnits.RemoveAll(squads.Contains);
    }
}
