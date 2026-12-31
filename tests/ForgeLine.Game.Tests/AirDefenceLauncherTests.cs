using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirDefenceLauncherTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Launcher = DirectorateContent.CreateUnitCatalog()[UnitIds.AirDefenceLauncher];
    private static readonly WeaponDefinition Missile = DirectorateContent.CreateWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.LauncherMissile);

    [Fact]
    public void ItCostsMoreThanABattleTankAndCarriesSixMissilesForTheAirOnly()
    {
        UnitDefinition tank = DirectorateContent.CreateUnitCatalog()[UnitIds.MainBattleTank];
        Assert.InRange(UnitDuels.Cost(Launcher) / UnitDuels.Cost(tank), 1.15, 1.25);
        Assert.Equal(6, Launcher.AmmunitionCapacity / Missile.AmmunitionPerShot);
        Assert.Equal((6, 900f, 100f), (Missile.MagazineSize, Missile.RangeMeters, Missile.MinimumRangeMeters));
        Assert.Equal(TargetClassMask.Air, Missile.Effectiveness.ValidTargets);
        Assert.Equal(TechnologyCapabilityIds.SensorFusion, Launcher.RequiredTechnologyCapability);
    }

    [Fact]
    public void ItSetsUpForFiveSecondsBeforeItFires()
    {
        using var field = new FortificationTests.Field();
        EntityId launcher = Create(field, 0);
        Plane(field, new(0, 60, 200), 10_000);
        Assert.InRange(FirstShot(field, launcher, 15 * Second), 5 * Second, 8 * Second);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(600)]
    public void ItReachesWhatFliesLowAndWhatFliesHigh(float height)
    {
        using var field = new FortificationTests.Field();
        EntityId launcher = Create(field, 0);
        EntityId target = Plane(field, new(0, height, 200), 200);
        field.Run(15 * Second);
        Assert.False(field.Entities.IsAlive(target) && field.Entities.GetComponent<HealthState>(target).Current > 0);
        Assert.Equal(100, Ammunition(field, launcher));
    }

    [Fact]
    public void ItTurnsItsTubesTowardTheTargetFirst()
    {
        using var field = new FortificationTests.Field();
        EntityId launcher = Create(field, 0);
        Plane(field, new(300, 80, 0), 10_000);
        while (Ammunition(field, launcher) == 120) field.Run(1);
        Vector3 aim = Vector3.Normalize(new Vector3(300, 0, 0));
        Assert.InRange(MathF.Abs(MathF.IEEERemainder(field.Entities.GetComponent<GunMount>(launcher).HeadingRadians - MathF.Atan2(aim.X, aim.Z), MathF.Tau)), 0, .1f);
    }

    [Fact]
    public void FourLaunchersTakeFourAircraftWithOneMissileEach()
    {
        using var field = new FortificationTests.Field();
        EntityId[] launchers = [.. Enumerable.Range(0, 4).Select(index => Create(field, index))];
        EntityId[] targets = [.. Enumerable.Range(0, 4).Select(index => Plane(field, new(-60 + index * 40, 80, 260 + index * 15), 200))];
        HashSet<EntityId> aimed = [];
        for (int tick = 0; tick < 15 * Second; tick++)
        {
            field.Run(1);
            List<EntityId> flying = [];
            foreach (EntityId missile in field.Entities.Query<SeekingMissile>(QueryIterationOrder.StableByEntityIndex)) flying.Add(field.Entities.GetComponent<SeekingMissile>(missile).Target);
            Assert.Equal(flying.Count, flying.Distinct().Count());
            aimed.UnionWith(flying);
        }
        Assert.Equal(targets.Order(), aimed.Order());
        Assert.All(targets, target => Assert.False(field.Entities.IsAlive(target)));
        Assert.Equal(4 * 120 - 4 * 20, launchers.Sum(launcher => Ammunition(field, launcher)));
    }

    [Fact]
    public void TwentyLaunchersShareSixtyTargets()
    {
        using var field = new FortificationTests.Field();
        EntityId[] launchers = [.. Enumerable.Range(0, 20).Select(index => field.Unit(UnitIds.AirDefenceLauncher, field.Center + new Vector3(index % 5 * 9, 0, index / 5 * 11), Blue))];
        EntityId[] targets = [.. Enumerable.Range(0, 60).Select(index => Plane(field, new(-120 + index % 12 * 22, 80 + index / 12 * 15, 230 + index / 12 * 25), 200))];
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        const int Ticks = 25 * Second;
        field.Run(Ticks);
        TestContext.Current.SendDiagnosticMessage("{0:0.00} ms per tick", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds / Ticks);
        Assert.All(targets, target => Assert.False(field.Entities.IsAlive(target)));
        // One missile is enough for each of them. A few hit another one that hovers in their way.
        Assert.InRange(launchers.Sum(launcher => 120 - Ammunition(field, launcher)) / 20, 60, 66);
    }

    [Fact]
    public void SeveralFireAtOneOnlyAsOftenAsItNeeds()
    {
        using var field = new FortificationTests.Field();
        EntityId[] launchers = [.. Enumerable.Range(0, 4).Select(index => Create(field, index))];
        // One missile takes 240, so two are enough and three would be a waste.
        EntityId target = Plane(field, new(0, 80, 300), 400);
        field.Run(15 * Second);
        Assert.False(field.Entities.IsAlive(target));
        Assert.Equal(4 * 120 - 2 * 20, launchers.Sum(launcher => Ammunition(field, launcher)));
    }

    [Fact]
    public void WithoutItsRadarItDoesNotFireAndNobodyLocatesIt()
    {
        using var field = new FortificationTests.Field();
        EntityId launcher = Create(field, 0), target = Plane(field, new(600, 400, 0), 10_000);
        Switch(field, launcher, on: false);
        field.Run(12 * Second);
        Assert.Equal(120, Ammunition(field, launcher));
        Assert.Null(Heard(field, launcher));
        Assert.Equal(FireObstacle.RadarOff, field.Match.Services.FireObstacles.FindWithoutTarget(field.Entities, launcher).Obstacle);
        Switch(field, launcher, on: true);
        field.Run(4 * Second);
        IntelligenceContact contact = Assert.IsType<IntelligenceContact>(Heard(field, launcher));
        Assert.Equal(IntelligenceState.Detected, contact.State);
        Assert.InRange(Vector3.Distance(contact.LastKnownPosition with { Y = 0 }, field.Position(launcher) with { Y = 0 }), 0, 40);
        Assert.True(Ammunition(field, launcher) < 120);
        Assert.True(field.Entities.IsAlive(target));
    }

    [Fact]
    public void WithoutSupplyItStopsAfterSixMissilesAndNamesTheReason()
    {
        using var field = new FortificationTests.Field();
        EntityId launcher = Create(field, 0), target = Plane(field, new(0, 80, 300), 100_000);
        field.Run(60 * Second);
        Assert.Equal(0, Ammunition(field, launcher));
        Assert.Equal(100_000 - 6 * 240, field.Entities.GetComponent<HealthState>(target).Current, 1.0);
        Assert.Equal(FireObstacle.NoAmmunition, field.Match.Services.FireObstacles.Find(field.Entities, field.Match.Simulation.CurrentTick, launcher, target).Obstacle);
        field.Match.Inventories.Add(field.Entities.GetComponent<AmmunitionState>(launcher).InventoryId, ResourceIds.Ammunition, 120);
        field.Run(20 * Second);
        Assert.True(Ammunition(field, launcher) < 120);
    }

    [Fact]
    public void ARadarBuildingWithPowerHelpsItOnlyNearby()
    {
        using var field = new FortificationTests.Field();
        EntityId near = Create(field, 0), far = Create(field, 1);
        Vector3 place = field.Position(near);
        field.Entities.SetComponent(far, field.Entities.GetComponent<WorldTransform>(far) with { Position = place + new Vector3(0, 0, 600) });
        EntityId building = field.Entities.CreateEntity();
        field.Entities.AddComponent(building, new CompletedBuilding(BuildingIds.Radar, Blue, default));
        field.Entities.AddComponent(building, new WorldTransform(place + new Vector3(50, 0, -50), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(building, new RadarSensorState(new((uint)Blue.Value), 800));
        LauncherRadar.Link(field.Entities);
        Assert.Equal((1f, 1f), (LauncherRadar.RangeFactor(field.Entities, near), LauncherRadar.RangeFactor(field.Entities, far)));
        field.Entities.AddComponent(building, new PowerNetworkMembership(new(77)));
        field.Entities.AddComponent(building, new PowerConsumer(1, allocatedPower: 1, state: PowerOperationalState.Powered));
        LauncherRadar.Link(field.Entities);
        Assert.Equal((1.5f, 1f), (LauncherRadar.RangeFactor(field.Entities, near), LauncherRadar.RangeFactor(field.Entities, far)));
    }

    [Fact]
    public void RadarAndMissilesSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7566);
        MatchComposition basis = settings.Composition;
        EntityId first = default;
        MatchComposition composition = basis with { Key = "launcher-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            first = factory.Create(content.Units[UnitIds.AirDefenceLauncher], place, Blue);
            factory.Create(content.Units[UnitIds.AirDefenceLauncher], place + new Vector3(12, 0, 0), Blue);
            factory.Create(content.Units[UnitIds.ReconDrone], place + new Vector3(0, 0, 130), Red);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.SubmitCommand(new SwitchJammerCommand(Blue, [first], on: false, original.Simulation.CurrentTick), original.Simulation.CurrentTick.Next());
        for (int tick = 0; tick < 400 && original.Simulation.Entities.GetComponentCount<SeekingMissile>() == 0; tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.Equal(1, original.Simulation.Entities.GetComponentCount<SeekingMissile>());
        Assert.False(original.Simulation.Entities.GetComponent<LauncherRadar>(first).On);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
        original.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        restored.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
    }

    private static EntityId Create(FortificationTests.Field field, int index) => field.Unit(UnitIds.AirDefenceLauncher, field.Center + new Vector3(index * 9, 0, 0), Blue);

    private static void Switch(FortificationTests.Field field, EntityId launcher, bool on)
    {
        field.Match.Simulation.SubmitCommand(new SwitchJammerCommand(Blue, [launcher], on, field.Match.Simulation.CurrentTick), field.Match.Simulation.CurrentTick.Next());
        field.Run(2);
    }

    private static int FirstShot(FortificationTests.Field field, EntityId launcher, int ticks)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            field.Run(1);
            if (Ammunition(field, launcher) < 120) return tick;
        }
        return ticks;
    }

    private static IntelligenceContact? Heard(FortificationTests.Field field, EntityId launcher) =>
        field.Match.Intelligence.CaptureContacts(new((uint)Red.Value)).Cast<IntelligenceContact?>().FirstOrDefault(contact => contact!.Value.IsHeard);

    private static double Ammunition(FortificationTests.Field field, EntityId unit) =>
        field.Match.Inventories.GetQuantity(field.Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);

    /// <summary>An aircraft that stays where it is. It can see, so it can also notice a radar.</summary>
    private static EntityId Plane(FortificationTests.Field field, Vector3 offset, double health)
    {
        Vector3 place = field.Center + offset;
        EntityRegistry entities = field.Entities;
        EntityId unit = entities.CreateEntity();
        entities.AddComponent(unit, new WorldTransform(place, Quaternion.Identity, Vector3.One));
        entities.AddComponent(unit, new Combatant(new((uint)Red.Value)));
        entities.AddComponent(unit, new HealthState(health, health));
        entities.AddComponent(unit, new Targetable(TargetClass.Aircraft));
        entities.AddComponent(unit, AirMovementTests.Hovering);
        entities.AddComponent(unit, AirMovementState.At(place));
        entities.AddComponent(unit, new VisualSensorState(new((uint)Red.Value), 50));
        entities.AddComponent(unit, new IntelligenceSignature(new((uint)Red.Value), 1));
        entities.AddComponent(unit, new SpatialPresence(Vector3.One, new SpatialEntryMetadata((uint)Red.Value, 0, SpatialMobility.Airborne)));
        return unit;
    }
}
