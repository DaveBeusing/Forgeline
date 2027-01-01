using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class FighterTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Definition = DirectorateContent.CreateUnitCatalog()[UnitIds.Fighter];

    [Fact]
    public void AtEqualNumbersBothSidesWinAboutHalfOfTheFights()
    {
        int rounds = Rounds(20), blue = 0, red = 0, ticks = 0;
        var random = new Random(718);
        for (int round = 0; round < rounds; round++)
        {
            (int left, int right, int lasted) = Fight(random, 1 + round % 3, 0, round % 2 == 0);
            if (left > right) blue++; else if (right > left) red++;
            ticks += lasted;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"blue {blue}, red {red}, even {rounds - blue - red}, {ticks / (double)Second / rounds:F0} s on average");
        Assert.True(blue + red >= rounds * .5);
        // Few fights scatter more than the 200 of the documentation.
        Assert.InRange(blue / (double)(blue + red), .25, .75);
    }

    [Fact]
    public void WithAnOwnRadarTheShareOfWonFightsRises()
    {
        int rounds = Rounds(20), blue = 0, red = 0;
        var random = new Random(719);
        for (int round = 0; round < rounds; round++)
        {
            (int left, int right, _) = Fight(random, 1 + round % 3, 1_400, round % 2 == 0);
            if (left > right) blue++; else if (right > left) red++;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"blue {blue}, red {red}, even {rounds - blue - red}");
        Assert.True(blue >= (blue + red) * .6);
    }

    [Fact]
    public void ItCostsAboutTwoAndAHalfTanksAndCarriesSixMissilesAndAGun()
    {
        WeaponCatalog weapons = DirectorateContent.CreateWeaponCatalog();
        WeaponDefinition missile = weapons.GetRequired(Definition.Fighter!.Value.Missiles), gun = weapons.GetRequired(Definition.Fighter.Value.Gun);
        Assert.Equal((6, 200), (missile.MagazineSize, gun.MagazineSize));
        Assert.Equal(Definition.AmmunitionCapacity, 6 * missile.AmmunitionPerShot + 200 * gun.AmmunitionPerShot, 6);
        double tank = DirectorateContent.CreateUnitCatalog()[UnitIds.MainBattleTank].Costs.Sum(static cost => cost.Quantity);
        Assert.InRange(Definition.Costs.Sum(static cost => cost.Quantity) / tank, 2.3, 2.5);
        Assert.InRange(Definition.FuelCapacity / Definition.Flight!.Value.FuelPerSecond, 359, 361);
    }

    [Fact]
    public void APatrolStopsAGroundAttackFlightThatIsSeenTenSecondsEarlier()
    {
        const int Rounds = 8;
        UnitDefinition attacker = DirectorateContent.CreateUnitCatalog()[UnitIds.GroundAttackAircraft];
        int stopped = 0, met = 0;
        for (int round = 0; round < Rounds; round++)
        {
            using var field = new FortificationTests.Field();
            Vector3 middle = Middle(field);
            float angle = MathF.Tau * (round + .3f) / Rounds;
            Vector3 way = new(MathF.Sin(angle), 0, MathF.Cos(angle));
            // The flight drops its bombs about 300 m before the target, so the side sees it ten seconds before.
            Eyes(field, Blue, middle, 300 + 10 * attacker.Flight!.Value.MaximumSpeed);
            EntityId[] patrol = [Fly(field, Blue, middle + new Vector3(150, 0, 0), 0), Fly(field, Blue, middle - new Vector3(150, 0, 0), 0)];
            Order(field, Blue, patrol, FlightOrderKind.Patrol, default, middle);
            field.Run(5 * Second);
            EntityId[] raid = [Fly(field, Red, middle + way * 1_350, angle + MathF.PI, UnitIds.GroundAttackAircraft), Fly(field, Red, middle + way * 1_400 + new Vector3(way.Z, 0, -way.X) * 60, angle + MathF.PI, UnitIds.GroundAttackAircraft)];
            field.Run(2);
            Order(field, Red, raid, FlightOrderKind.Strike, default, middle);
            bool dropped = false, attacked = false;
            for (int tick = 0; tick < 60 * Second && !dropped && raid.Any(field.Entities.IsAlive); tick++)
            {
                field.Run(1);
                dropped = raid.Any(unit => field.Entities.TryGetComponent(unit, out AircraftPayload payload) && payload is { Loaded: true, Left: < 4 });
                attacked |= !dropped && patrol.Any(unit => field.Entities.TryGetComponent(unit, out AirFighter fighter) && raid.Contains(fighter.Target)) && raid.Any(unit => !field.Entities.IsAlive(unit) || field.Entities.GetComponent<HealthState>(unit).Fraction < 1);
            }

            if (attacked) met++;
            if (!dropped) stopped++;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{met} of {Rounds} hit before the attack, {stopped} dropped nothing");
        Assert.True(met >= Rounds * .75);
    }

    [Fact]
    public void AnEscortStaysWithItsHelicopterAndProtectsIt()
    {
        int alone = 0, escorted = 0;
        for (int round = 0; round < 6; round++)
        {
            if (Raid(round, 0)) alone++;
            if (Raid(round, 2)) escorted++;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"the helicopter lives {alone} of 6 times alone and {escorted} of 6 times with an escort");
        Assert.True(escorted > alone);

        // True when the helicopter lives after 60 seconds.
        static bool Raid(int round, int escort)
        {
            using var field = new FortificationTests.Field();
            Vector3 middle = Middle(field), way = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, round + .4f));
            EntityId helicopter = Fly(field, Blue, middle - way * 300, round + .4f, UnitIds.TransportHelicopter);
            EntityId[] guards = [.. Enumerable.Range(0, escort).Select(index => Fly(field, Blue, middle - way * 420 + new Vector3(index * 60, 0, 0), round + .4f))];
            if (escort > 0) Order(field, Blue, guards, FlightOrderKind.Escort, helicopter, middle);
            field.Submit(new MoveEntitiesCommand(Blue, [helicopter], middle + way * 900, field.Match.Simulation.CurrentTick));
            field.Run(8 * Second);
            foreach (EntityId guard in guards) Assert.InRange(Flat(field.Position(guard) - field.Position(helicopter)), 0, 500);
            Eyes(field, Red, field.Position(helicopter), 1_600);
            EntityId hunter = Fly(field, Red, middle + way * 1_300, round + .4f + MathF.PI);
            field.Run(2);
            Order(field, Red, [hunter], FlightOrderKind.Strike, helicopter, field.Position(helicopter));
            for (int tick = 0; tick < 60 * Second && field.Entities.IsAlive(helicopter) && field.Entities.HasComponent<AirMovementState>(helicopter); tick++) field.Run(1);
            return field.Entities.IsAlive(helicopter) && field.Entities.TryGetComponent(helicopter, out HealthState health) && !health.IsDepleted;
        }
    }

    [Fact]
    public void SixteenFightersInOneFightCostLittleTime()
    {
        // The first fight only warms up the code.
        Cost(16);
        double empty = Cost(0), full = Cost(16);
        TestContext.Current.TestOutputHelper!.WriteLine($"{empty:F3} ms per tick without and {full:F3} ms with sixteen fighters");
        // Far above the usual value, so that a busy machine does not fail.
        Assert.True(full - empty <= 8);

        static double Cost(int count)
        {
            using var field = new FortificationTests.Field();
            Vector3 middle = Middle(field);
            EntityId[] units = [.. Enumerable.Range(0, count).Select(index => Fly(field, index % 2 == 0 ? Blue : Red, middle + new Vector3(index % 2 == 0 ? -500 : 500, 0, index * 60 - 450), index % 2 == 0 ? MathF.PI / 2 : -MathF.PI / 2))];
            foreach (PlayerId player in new[] { Blue, Red })
                foreach (EntityId[] flight in units.Where((_, index) => index % 2 == 0 == (player == Blue)).Chunk(FlightPlanner.MaximumAircraft)) Order(field, player, flight, FlightOrderKind.Patrol, default, middle);
            field.Run(2 * Second);
            var ticks = new double[20 * Second];
            for (int tick = 0; tick < ticks.Length; tick++)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                field.Run(1);
                ticks[tick] = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }

            // The middle does not change when something else runs on the machine for a moment.
            Array.Sort(ticks);
            return ticks[ticks.Length / 2];
        }
    }

    [Fact]
    public void AFightSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7718);
        MatchComposition basis = settings.Composition;
        var units = new Dictionary<PlayerId, EntityId>();
        MatchComposition composition = basis with { Key = "fighter-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            Vector3 place = (terrain.WorldBounds.Minimum + terrain.WorldBounds.Maximum) / 2 + new Vector3(start.Player == Blue ? -200 : 200, 0, 0);
            terrain.TrySampleHeight(place.X, place.Z, out float height);
            place.Y = height + 150;
            EntityId unit = factory.Create(content.Units[UnitIds.Fighter], place, start.Player);
            entities.SetComponent(unit, AirMovementState.At(place) with { HeadingRadians = start.Player == Blue ? MathF.PI / 2 : -MathF.PI / 2 });
            InventoryId fuel = entities.GetComponent<UnitFuelState>(unit).InventoryId;
            inventories.Add(fuel, ResourceIds.Fuel, Definition.FuelCapacity - inventories.GetQuantity(fuel, ResourceIds.Fuel));
            units[start.Player] = unit;
            return result;
        } };
        CancellationToken stop = TestContext.Current.CancellationToken;
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, stop);
        original.Simulation.RunTicks(4, stop);
        SimulationTick now = original.Simulation.CurrentTick;
        Vector3 middle = (original.Terrain.WorldBounds.Minimum + original.Terrain.WorldBounds.Maximum) / 2;
        foreach ((PlayerId player, EntityId unit) in units) original.Simulation.SubmitCommand(new MoveEntitiesCommand(player, [unit], middle, now, shape: new MoveShape { Flight = FlightOrderKind.Patrol }), now.Next());
        for (int tick = 0; tick < 1200 && original.Simulation.Entities.GetComponentCount<SeekingMissile>() == 0; tick++) original.Simulation.RunTicks(1, stop);
        Assert.True(original.Simulation.Entities.GetComponentCount<SeekingMissile>() > 0);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(200, stop);
        }

        string end = MatchAuthoritativeSnapshot.Capture(original).ComputeSha256();
        Assert.Equal(end, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(end, MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
    }

    private static Vector3 Middle(FortificationTests.Field field) => ((field.Match.Terrain.WorldBounds.Minimum + field.Match.Terrain.WorldBounds.Maximum) / 2) with { Y = 0 };

    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();

    /// <summary>Two patrols that meet over the same place. Returns how many of each side are left.</summary>
    /// <param name="radar">Reach of a radar of the blue side at the place.</param>
    private static (int Blue, int Red, int Ticks) Fight(Random random, int count, float radar, bool blueFirst)
    {
        using var field = new FortificationTests.Field();
        AxisAlignedBounds map = field.Match.Terrain.WorldBounds;
        Vector3 middle = (map.Minimum + map.Maximum) / 2;
        float angle = random.NextSingle() * MathF.Tau;
        Vector3 way = new(MathF.Sin(angle), 0, MathF.Cos(angle)), side = new(way.Z, 0, -way.X);
        float offset = random.NextSingle() * 400 - 200;
        EntityId[] blue = new EntityId[count], red = new EntityId[count];
        // Whoever is made first moves first, so this changes from fight to fight.
        for (int index = 0; index < count * 2; index++)
        {
            bool own = index % 2 == 0 == blueFirst;
            Vector3 place = middle + (own ? way : -way) * 1_150 + side * ((own ? offset : -offset) + (index / 2) * 60);
            (own ? blue : red)[index / 2] = Fly(field, own ? Blue : Red, place, own ? angle + MathF.PI : angle);
        }

        if (radar > 0) Eyes(field, Blue, middle, radar);
        foreach ((PlayerId player, EntityId[] units) in new[] { (blueFirst ? Blue : Red, blueFirst ? blue : red), (blueFirst ? Red : Blue, blueFirst ? red : blue) }) Order(field, player, units, FlightOrderKind.Patrol, default, middle);
        int tick = 0;
        for (; tick < 150 * Second && Left(blue) > 0 && Left(red) > 0; tick++) field.Run(1);
        return (Left(blue), Left(red), tick);

        int Left(EntityId[] units) => units.Count(unit => Fights(field, unit));
    }

    private static int Rounds(int usual) => int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_ROUNDS"), out int wanted) ? wanted : usual;

    /// <summary>It lives and has not broken off.</summary>
    private static bool Fights(FortificationTests.Field field, EntityId unit) => field.Entities.IsAlive(unit) && field.Entities.TryGetComponent(unit, out HealthState health) && health.Fraction >= AirFlightRules.LeastHealth && field.Entities.HasComponent<AirFighter>(unit);

    private static void Order(FortificationTests.Field field, PlayerId player, EntityId[] units, FlightOrderKind kind, EntityId target, Vector3 place) =>
        field.Submit(new MoveEntitiesCommand(player, units, place, field.Match.Simulation.CurrentTick, shape: new MoveShape { Flight = kind, FlightTarget = target.IsValid ? target : null }));

    private static EntityId Fly(FortificationTests.Field field, PlayerId player, Vector3 place, float heading, UnitId? type = null)
    {
        UnitDefinition definition = DirectorateContent.CreateUnitCatalog()[type ?? UnitIds.Fighter];
        EntityId unit = field.Unit(definition.Id, place, player);
        place = field.Ground(place) + new Vector3(0, definition.Flight!.Value.HighHeightMeters, 0);
        field.Entities.SetComponent(unit, field.Entities.GetComponent<WorldTransform>(unit) with { Position = place, Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
        field.Entities.SetComponent(unit, AirMovementState.At(place) with { HeadingRadians = heading, Height = FlightHeight.High, Velocity = new Vector3(MathF.Sin(heading), 0, MathF.Cos(heading)) * definition.Flight.Value.MinimumSpeed });
        if (type == UnitIds.GroundAttackAircraft) field.Entities.SetComponent(unit, default(AircraftPayload) with { Wanted = AircraftLoad.Bombs });
        foreach ((InventoryId inventory, ResourceId resource, double capacity) in new[]
            { (field.Entities.TryGetComponent(unit, out AmmunitionState ammunition) ? ammunition.InventoryId : default, ResourceIds.Ammunition, definition.AmmunitionCapacity), (field.Entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel, definition.FuelCapacity) })
            if (inventory != default && capacity > 0) field.Match.Inventories.Add(inventory, resource, capacity - field.Match.Inventories.GetQuantity(inventory, resource));
        return unit;
    }

    private static void Eyes(FortificationTests.Field field, PlayerId player, Vector3 place, float meters)
    {
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Ground(place) + new Vector3(0, 40, 0), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(new((uint)player.Value), meters));
    }
}
