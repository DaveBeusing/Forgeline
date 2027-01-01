using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Jobs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>Sensors and weapons look at the same time. What comes out must not depend on that.</summary>
public sealed class SensorWorkTests
{
    [Fact]
    public void EachSensorSeesItsEnemiesInTheOrderOfTheEntitiesFromItsOwnPlaceOn()
    {
        var random = new Random(7);
        var simulation = new SimulationCoordinator();
        EntityRegistry entities = simulation.Entities;
        var index = new SpatialGridIndex();
        var all = new List<(EntityId Entity, AxisAlignedBounds Bounds, uint Side)>();
        for (int number = 0; number < 300; number++)
        {
            uint side = (uint)random.Next(1, 4);
            EntityId entity = Place(entities, random, 300, side);
            // Gaps between the indices, as houses and lost units leave them.
            for (int gap = random.Next(3); gap > 0; gap--) entities.CreateEntity();
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position, half = new(1 + random.Next(8), 1, 1 + random.Next(8));
            var bounds = new AxisAlignedBounds(position - half, position + half);
            index.Insert(new SpatialEntry(entity, bounds, default));
            all.Add((entity, bounds, side));
        }

        var targets = new SensorTargets();
        targets.Collect(entities, new SimulationTick(5), null);
        var scans = new List<SensorScan>();
        foreach ((EntityId entity, _, uint side) in all)
            scans.Add(new(entity, new(side), new Sight(entities.GetComponent<WorldTransform>(entity).Position, 40 + random.Next(150)), 1, 1, 0, true, false));
        var lookouts = new Lookouts();
        lookouts.Look(Context(entities, 5), index, targets, [], scans, rotates: true);

        int inspected = 0, seen = 0;
        for (int number = 0; number < scans.Count; number++)
        {
            SensorScan scan = scans[number];
            float range = scan.Sight.NearMeters;
            var near = all.Where(other => Away(scan.Sight.From, other.Bounds) <= range * range)
                .OrderBy(static other => other.Entity).ToList();
            int first = (int)((5 + scan.Sensor.Index) % (ulong)near.Count);
            inspected += near.Count;
            EntityId[] expected = [.. near.Skip(first).Concat(near.Take(first)).Where(other => other.Side != scan.Faction.Value).Select(static other => other.Entity)];
            Assert.Equal(expected, lookouts.Of(number).ToArray().Select(static sighting => sighting.Entity));
            seen += expected.Length;
        }

        Assert.Equal(inspected, lookouts.Inspected);
        Assert.True(seen > 1000);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void WorkersFindAndAimAtTheSameTargets(int workers)
    {
        Assert.Equal(Fight(0), Fight(workers));
    }

    private static List<string> Fight(int workers)
    {
        using JobScheduler? scheduler = workers == 0 ? null : new JobScheduler(new JobSchedulerOptions { WorkerCount = workers });
        var random = new Random(11);
        var simulation = new SimulationCoordinator(jobScheduler: scheduler);
        EntityRegistry entities = simulation.Entities;
        var store = new FactionIntelligenceStore();
        var index = new SpatialGridIndex();
        var synchronizer = new SpatialIndexSynchronizer(index);
        var weapons = new WeaponCatalog();
        weapons.Add(new WeaponDefinition(new WeaponId(1), 120, 20, 1, new DamagePayload(10), WeaponDeliveryModel.Hitscan,
            effectiveness: new WeaponEffectiveness(TargetClassMask.All, 10)));
        var sensors = new BattlefieldIntelligenceSystem(store, index, visualOcclusion: new VisualOcclusionPolicy(new Flat(), TacticalAreaSet.Empty));
        var aim = new TargetAcquisitionSystem(weapons, index, new IntelligenceTargetAvailabilityPolicy(entities, store));
        simulation.RegisterSystem(sensors);
        simulation.RegisterSystem(aim);
        var units = new List<EntityId>();
        for (int number = 0; number < 400; number++)
        {
            uint side = (uint)(number % 2) + 1;
            EntityId unit = Place(entities, random, 400, side);
            entities.AddComponent(unit, new VisualSensorState(new(side), 90));
            if (number % 20 == 0) entities.AddComponent(unit, new RadarSensorState(new(side), 250, 60, 1));
            entities.AddComponent(unit, new SpatialPresence(new Vector3(2), new SpatialEntryMetadata(side, 1)));
            entities.AddComponent(unit, new Combatant(new(side)));
            entities.AddComponent(unit, new Targetable(TargetClass.ArmoredVehicle));
            entities.AddComponent(unit, HealthState.Full(100));
            entities.AddComponent(unit, new WeaponState(new WeaponId(1), EntityId.Invalid));
            units.Add(unit);
        }

        var log = new List<string>();
        for (int tick = 0; tick < 30; tick++)
        {
            foreach (EntityId unit in units)
            {
                ref WorldTransform place = ref entities.GetComponent<WorldTransform>(unit);
                place = place with { Position = place.Position + new Vector3(random.NextSingle() * 8 - 4, 0, random.NextSingle() * 8 - 4) };
            }

            synchronizer.SynchronizeMovement(entities);
            simulation.AdvanceOneTick();
            log.Add(string.Join(' ', units.Select(unit => entities.GetComponent<WeaponState>(unit).Target)));
            for (uint side = 1; side <= 2; side++)
                log.Add(string.Join(' ', store.Capture(new FactionId(side)).Contacts.Select(static contact => $"{contact.ContactKey}:{contact.State}:{contact.LastKnownPosition}")));
            log.Add($"{sensors.Metrics} {aim.Metrics}");
        }

        Assert.Contains(units, unit => entities.GetComponent<WeaponState>(unit).Target.IsValid);
        return log;
    }

    private static EntityId Place(EntityRegistry entities, Random random, float meters, uint side)
    {
        EntityId entity = entities.CreateEntity();
        entities.AddComponent(entity, new WorldTransform(new Vector3(random.NextSingle() * meters, 0, random.NextSingle() * meters), Quaternion.Identity, Vector3.One));
        entities.AddComponent(entity, new IntelligenceSignature(new FactionId(side), 1));
        return entity;
    }

    private static float Away(Vector3 place, in AxisAlignedBounds bounds)
    {
        Vector3 way = place - Vector3.Clamp(place, bounds.Minimum, bounds.Maximum);
        return way.X * way.X + way.Z * way.Z;
    }

    private static SimulationContext Context(EntityRegistry entities, ulong tick) =>
        SimulationContext.ForObservation(entities, new SimulationTick(tick), TimeSpan.FromMilliseconds(50));

    private sealed class Flat : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-5000, -100, -5000), new(5000, 100, 5000));

        public bool TrySampleHeight(float worldX, float worldZ, out float height)
        {
            height = 0;
            return true;
        }

        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal)
        {
            normal = Vector3.UnitY;
            return true;
        }
    }
}
