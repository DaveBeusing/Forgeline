using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirLiftTests
{
    private const int Second = 20;
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void ItTakesSquadsAlongLetsThemOutAndFliesBack()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId unit = Helicopter(town, new(-150, 0, -100));
        EntityId[] squads = Squads(town, 4, new(-180, 0, -80));
        Vector3 start = town.Position(unit), goal = town.Ground(new(120, 0, 120));
        Order(town, [unit, .. squads], goal, TransportOrder.Land);
        Until(town, 60 * Second, () => squads.All(squad => town.Entities.HasComponent<Passenger>(squad)), "boarding");
        Assert.Equal(FlightStatus.Down, Flight(town, unit).Status);
        Until(town, 40 * Second, () => Lift(town, unit)?.Stage == LiftStage.Descending, "flight");
        int from = Tick(town);
        Until(town, 20 * Second, () => Flight(town, unit).Status == FlightStatus.Down, "landing");
        float seconds = (Tick(town) - from) / (float)Second;
        TestContext.Current.TestOutputHelper!.WriteLine($"lands in {seconds} s");
        Assert.InRange(seconds, 4.5f, 7.5f);
        Assert.InRange(Flat(town.Position(unit) - goal), 0, AirLiftRules.SearchMeters);
        Until(town, 12 * Second, () => !squads.Any(squad => town.Entities.HasComponent<Passenger>(squad)), "unloading");
        Assert.All(squads, squad => Assert.InRange(Flat(town.Position(squad) - town.Position(unit)), 6, 14));
        Until(town, 60 * Second, () => town.Entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked, "way back");
        Assert.InRange(Flat(town.Position(unit) - start), 0, 20);
        Assert.Equal(LiftBreak.None, town.Entities.GetComponent<AirLifter>(unit).Last);
        // The squads go on by themselves.
        Order(town, squads, town.Ground(new(120, 0, 60)), null);
        Vector3[] before = [.. squads.Select(town.Position)];
        town.Run(10 * Second);
        for (int index = 0; index < squads.Length; index++) Assert.True(Flat(town.Position(squads[index]) - before[index]) > 10, $"{index}");
    }

    [Fact]
    public void SquadsGetInThroughTheDoorOnTheirSide()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        Vector3 place = new(-150, 0, -100);
        EntityId unit = Helicopter(town, place);
        Vector3 side = Vector3.Transform(Vector3.UnitX, town.Entities.GetComponent<WorldTransform>(unit).Rotation) * 30;
        EntityId[] squads = [.. Squads(town, 1, place + side), .. Squads(town, 1, place - side)];
        Order(town, [unit, .. squads], town.Ground(new(120, 0, 120)), TransportOrder.Land);
        int looks = 0;
        Until(town, 60 * Second, () =>
        {
            foreach (EntityId squad in squads)
            {
                // The door to which it walks is on its side.
                if (!town.Entities.TryGetComponent(squad, out BoardOrder order) || order.StartedAtTick == default || Flight(town, unit).Status != FlightStatus.Down) continue;
                Assert.True(Side(town.Position(squad)) * Side(order.Meeting) > 0, $"{Side(town.Position(squad))} {Side(order.Meeting)}");
                looks++;
            }

            return squads.All(squad => town.Entities.HasComponent<Passenger>(squad));
        }, "boarding");
        Assert.True(looks > 0);

        float Side(Vector3 position)
        {
            WorldTransform pose = town.Entities.GetComponent<WorldTransform>(unit);
            return Vector3.Dot(position - pose.Position, Vector3.Transform(Vector3.UnitX, pose.Rotation));
        }
    }

    [Fact]
    public void SquadsGoDownOnRopesOneAfterTheOther()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId unit = Helicopter(town, new(-150, 0, -100));
        EntityId[] squads = Squads(town, 3, new(-180, 0, -80));
        Vector3 goal = town.Ground(new(100, 0, 100));
        Order(town, [unit, .. squads], goal, TransportOrder.Rope);
        Until(town, 100 * Second, () => Lift(town, unit)?.Stage == LiftStage.Unloading, "flight");
        var left = new List<int>();
        for (int tick = 0; tick < 40 * Second && Lift(town, unit) is not null; tick++)
        {
            int inside = squads.Count(squad => town.Entities.HasComponent<Passenger>(squad));
            town.Run(1);
            Assert.True(town.Position(unit).Y - town.Ground(town.Position(unit)).Y > 20);
            if (squads.Count(squad => town.Entities.HasComponent<Passenger>(squad)) < inside) left.Add(Tick(town));
        }

        Assert.Equal(3, left.Count);
        Assert.All(left.Zip(left.Skip(1)), pair => Assert.InRange(pair.Second - pair.First, 4 * Second - 1, 4 * Second + 2));
        Assert.All(squads, squad => Assert.InRange(Flat(town.Position(squad) - goal), 0, 12));
    }

    [Fact]
    public void ItFetchesSquadsAndBringsThemHome()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId unit = Helicopter(town, new(-150, 0, -100));
        EntityId[] squads = Squads(town, 5, new(100, 0, 100));
        EntityId far = town.Unit(UnitIds.RifleSquad, Blue, new(-60, 0, -190));
        Vector3 start = town.Position(unit);
        Order(town, [unit], town.Ground(new(110, 0, 120)), TransportOrder.PickUp);
        Until(town, 120 * Second, () => squads.Count(squad => town.Entities.HasComponent<Passenger>(squad)) == 4, "pick up");
        Assert.False(town.Entities.HasComponent<Passenger>(far));
        Until(town, 90 * Second, () => town.Entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked, "way back");
        Assert.InRange(Flat(town.Position(unit) - start), 0, 20);
        Assert.Equal(4, squads.Count(squad => town.Entities.HasComponent<Passenger>(squad)));

        // Nobody is there any more.
        Order(town, [unit], town.Ground(new(-20, 0, 20)), TransportOrder.PickUp);
        Until(town, 60 * Second, () => Lift(town, unit) is null, "second flight");
    }

    [Fact]
    public void WhoIsShotDownHighUpIsLostAndFewSurviveALowCrash()
    {
        foreach ((bool low, bool lands) in new[] { (false, false), (true, false), (false, true) })
        {
            using var town = new SolidObstacleTests.Town("shed_wood", 0);
            EntityId unit = Helicopter(town, new(-150, 0, -100));
            EntityId[] squads = Squads(town, 4, new(-180, 0, -80));
            Order(town, [unit, .. squads], town.Ground(new(120, 0, 120)), TransportOrder.Land);
            Until(town, 120 * Second, () => lands ? Lift(town, unit)?.Stage == LiftStage.Unloading : low ? Lift(town, unit)?.Stage == LiftStage.Descending && town.Position(unit).Y - town.Ground(town.Position(unit)).Y < 10
                : Lift(town, unit)?.Stage == LiftStage.Flying && town.Position(unit).Y - town.Ground(town.Position(unit)).Y > 40, "flight");
            town.Match.Services.CombatRuntime.QueueDamage(EntityId.Invalid, unit, EntityId.Invalid, default, town.Position(unit), -Vector3.UnitY, new DamagePayload(10_000));
            town.Run(10);
            Assert.False(town.Entities.IsAlive(unit));
            EntityId[] alive = [.. squads.Where(town.Entities.IsAlive)];
            Assert.Equal(low || lands ? 4 : 0, alive.Length);
            foreach (EntityId squad in alive)
            {
                HealthState health = town.Entities.GetComponent<HealthState>(squad);
                Assert.Equal(lands ? 1 - TransportRules.WreckDamage : 1 - AirLiftRules.CrashDamage, health.Fraction, 2);
                Assert.False(town.Entities.HasComponent<Passenger>(squad));
            }
        }
    }

    [Fact]
    public void ANewOrderEndsTheLiftAndQueuedOnesFollow()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId unit = Helicopter(town, new(-150, 0, -100));
        EntityId[] squads = Squads(town, 2, new(-180, 0, -80));
        Order(town, [unit, .. squads], town.Ground(new(120, 0, 120)), TransportOrder.Land);
        town.Run(2 * Second);
        Order(town, [unit], town.Ground(new(0, 0, -150)), null);
        town.Run(1);
        Assert.Null(Lift(town, unit));
        Assert.DoesNotContain(squads, town.Entities.HasComponent<BoardOrder>);
        Until(town, 30 * Second, () => Flat(town.Position(unit) - town.Ground(new(0, 0, -150))) < 5, "move");

        // Down first, then to the next place and home.
        Order(town, [unit, .. squads], town.Ground(new(-120, 0, 40)), TransportOrder.Land);
        town.Match.Simulation.SubmitCommand(new QueuedOrdersCommand(Blue, [unit], new QueuedUnitOrder(QueuedOrderKind.Move, town.Ground(new(150, 0, -150)), default, FormationTemplate.Compact, default),
            QueuedOrderEdit.Append, false, town.Match.Simulation.CurrentTick, town.Match.Intelligence), town.Match.Simulation.CurrentTick.Next());
        Until(town, 200 * Second, () => Flat(town.Position(unit) - town.Ground(new(150, 0, -150))) < 5, "queue");
        Assert.All(squads, squad => Assert.InRange(Flat(town.Position(squad) - town.Ground(new(-120, 0, 40))), 0, 60));
    }

    [Fact]
    public void SixteenSquadsLandThreeKilometresAwayWithOneOrder()
    {
        int runs = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_TRANSPORT_RUNS"), out int wanted) ? wanted : 2;
        int first = int.TryParse(Environment.GetEnvironmentVariable("FORGELINE_TRANSPORT_FIRST"), out int begin) ? begin : 0;
        for (int run = first; run < first + runs; run++)
        {
            using MatchRuntime match = Match(2000 + run);
            EntityRegistry entities = match.Simulation.Entities;
            var random = new Random(run);
            (Vector3 start, Vector3 goal) = FindRoute(match, random);
            EntityId[] units = [.. Enumerable.Range(0, 4).Select(index => Create(UnitIds.TransportHelicopter, new(index * 24 - 36, 0, 0)))];
            EntityId[] squads = [.. Enumerable.Range(0, 16).Select(index => Create(UnitIds.RifleSquad, new(index % 8 * 8 - 28 + random.NextSingle() * 3, 0, -26 - index / 8 * 8)))];
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [.. units, .. squads], goal, match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Land }), match.Simulation.CurrentTick.Next());
            int tick = 0, arrived = 0;
            for (; tick < 400 * Second && !(tick > 0 && Array.TrueForAll(units, unit => entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked)); tick++)
            {
                match.Simulation.AdvanceOneTick();
                if (arrived == 0 && tick > 60 * Second && !squads.Any(entities.HasComponent<Passenger>)) arrived = tick;
            }

            string state = $"run {run} from {start} to {goal}: " + string.Join('\n', units.Select(unit => $"{entities.GetComponent<WorldTransform>(unit).Position} {entities.GetComponent<Helicopter>(unit)} {entities.GetComponent<AirLifter>(unit)} {(entities.TryGetComponent(unit, out LiftOrder order) ? order : null)}")) +
                string.Join('\n', squads.Select(squad => $"{entities.GetComponent<WorldTransform>(squad).Position} {entities.HasComponent<Passenger>(squad)} {entities.HasComponent<BoardOrder>(squad)}"));
            Assert.True(tick < 400 * Second, state);
            Assert.True(squads.All(squad => Flat(entities.GetComponent<WorldTransform>(squad).Position - goal) < 100), state);
            Assert.All(units, unit => Assert.Equal(LiftBreak.None, entities.GetComponent<AirLifter>(unit).Last));
            Vector3[] left = [.. squads.Select(squad => entities.GetComponent<WorldTransform>(squad).Position)];
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, squads, goal + Vector3.Normalize(start - goal) * 150, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
            for (int step = 0; step < 15 * Second; step++) match.Simulation.AdvanceOneTick();
            for (int index = 0; index < squads.Length; index++) Assert.True(Flat(entities.GetComponent<WorldTransform>(squads[index]).Position - left[index]) > 5, $"run {run}: squad {index} is stuck. {state}");
            TestContext.Current.TestOutputHelper!.WriteLine($"run {run}: {Flat(goal - start):0} m, landed after {arrived / Second} s, back after {tick / Second} s");

            EntityId Create(UnitId kind, Vector3 offset)
            {
                Vector3 place = start + offset;
                match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
                EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, Blue);
                InventoryId fuel = entities.GetComponent<UnitFuelState>(unit).InventoryId;
                match.Inventories.Add(fuel, ResourceIds.Fuel, match.Inventories.GetAddableQuantity(fuel, ResourceIds.Fuel, 1000));
                return unit;
            }
        }
    }

    [Fact]
    public void TwoAirDefenceVehiclesAtThePlaceStopALandingWithoutSupport()
    {
        foreach ((bool known, bool pressesOn) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            using MatchRuntime match = Match(77);
            EntityRegistry entities = match.Simulation.Entities;
            (Vector3 start, Vector3 goal) = FindRoute(match, new Random(5));
            EntityId unit = Create(UnitIds.TransportHelicopter, start, Blue);
            EntityId[] squads = [.. Enumerable.Range(0, 4).Select(index => Create(UnitIds.RifleSquad, start + new Vector3(index * 7 - 10, 0, -26), Blue))];
            EntityId[] guns = [.. Enumerable.Range(0, 2).Select(index => Create(UnitIds.FlakTank, goal + new Vector3(index * 40 - 20, 0, 60), Red))];
            if (known) Create(UnitIds.ReconTeam, goal + new Vector3(0, 0, -60), Blue);
            match.Simulation.SubmitCommand(new SetLiftRiskCommand(Blue, [unit], pressesOn, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit, .. squads], goal, match.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Land }), match.Simulation.CurrentTick.Next());
            bool landed = false;
            for (int tick = 0; tick < 300 * Second && entities.IsAlive(unit) && !(tick > 10 * Second && entities.GetComponent<Helicopter>(unit).Step == HelicopterStep.Parked); tick++)
            {
                match.Simulation.AdvanceOneTick();
                landed |= squads.Any(squad => entities.IsAlive(squad) && !entities.HasComponent<Passenger>(squad) && Flat(entities.GetComponent<WorldTransform>(squad).Position - goal) < 200);
            }

            for (int tick = 0; tick < 5; tick++) match.Simulation.AdvanceOneTick();
            LiftBreak reason = entities.IsAlive(unit) ? entities.GetComponent<AirLifter>(unit).Last : LiftBreak.None;
            TestContext.Current.TestOutputHelper!.WriteLine($"known {known}, presses on {pressesOn}: alive {entities.IsAlive(unit)}, {reason}, squads {squads.Count(entities.IsAlive)}");
            Assert.False(landed, $"known {known}, presses on {pressesOn}");
            if (pressesOn) Assert.False(entities.IsAlive(unit) || squads.Any(entities.IsAlive));
            else if (known) Assert.Equal((LiftBreak.EnemyFire, 4), (reason, squads.Count(entities.IsAlive)));

            EntityId Create(UnitId kind, Vector3 place, PlayerId owner)
            {
                match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y);
                EntityId made = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], place, owner);
                foreach ((InventoryId stock, ResourceId resource) in new[] { (entities.GetComponent<UnitFuelState>(made).InventoryId, ResourceIds.Fuel), (entities.GetComponent<AmmunitionState>(made).InventoryId, ResourceIds.Ammunition) })
                    match.Inventories.Add(stock, resource, match.Inventories.GetAddableQuantity(stock, resource, 1000));
                return made;
            }
        }
    }

    [Fact]
    public void PlacesAreLevelDryAndFreeOnEveryKindOfMap()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var maps = new List<(string Name, MatchRuntimeSettings Settings)> { ("central", CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 5)) };
        foreach (string biome in BiomeProfiles.All)
            maps.Add((biome, CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 5, composition: GeneratedMapCompiler.Compile(BiomeMapTests.Recipe(17, biome, SettlementGenerator.CountrysideProfile), new('a', 64), token).CreateComposition())));
        maps.Add(("rivers and towns", CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 5, composition: LargeGeneratedMapTests.Compile(24, 3, SettlementGenerator.TownProfile).CreateComposition())));
        foreach ((string name, MatchRuntimeSettings settings) in maps)
        {
            using MatchRuntime match = MatchRuntime.Create(settings, token);
            match.Simulation.RunTicks(2, token);
            NavigationGrid grid = match.Services.Navigation.World.Grid;
            SolidObstacleSet solid = match.Services.Obstacles;
            AxisAlignedBounds map = match.Terrain.WorldBounds;
            var random = new Random(3);
            NavigationCapabilities heavy = NavigationCapabilities.For(NavigationMovementClass.Tracked), foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
            int landings = 0, ropes = 0, roofs = 0;
            for (int index = 0; index < 400; index++)
            {
                // Goals outside the map, in water, on roofs and on cliffs belong to it.
                var goal = new Vector3(map.Minimum.X - 60 + random.NextSingle() * (map.Maximum.X - map.Minimum.X + 120), 0, map.Minimum.Z - 60 + random.NextSingle() * (map.Maximum.Z - map.Minimum.Z + 120));
                if (index % 4 == 0 && solid.Fixed.Count > 0) { SolidBox house = solid.Fixed[random.Next(solid.Fixed.Count)]; goal = new(house.Middle.X, 0, house.Middle.Y); }
                foreach (LiftTask task in new[] { LiftTask.Land, LiftTask.Rope })
                {
                    if (!match.Services.LiftPlaces.TryFind(match.Simulation.Entities, task, goal, 9, [], EntityId.Invalid, out Vector3 place)) continue;
                    if (task == LiftTask.Land) landings++; else ropes++;
                    Assert.InRange(Flat(place - goal), 0, AirLiftRules.SearchMeters + 1);
                    Assert.True(place.X > map.Minimum.X + 8 && place.X < map.Maximum.X - 8 && place.Z > map.Minimum.Z + 8 && place.Z < map.Maximum.Z - 8, $"{name}: {place} is at the border");
                    if (task == LiftTask.Rope)
                    {
                        bool roof = solid.TryRoof(place.X, place.Z, out float top);
                        if (roof) roofs++;
                        Assert.True(roof || grid.IsOpenGround(place, foot), $"{name}: {place}");
                        Assert.True(match.Services.LiftPlaces.HoverHeight(task, place) is { } height && height <= place.Y + 40.01f && (!roof || height >= top + 10));
                        continue;
                    }

                    float low = float.MaxValue, high = float.MinValue;
                    for (float x = -8; x <= 8; x += 2)
                    for (float z = -8; z <= 8; z += 2)
                    {
                        var spot = new Vector3(place.X + x, place.Y, place.Z + z);
                        Assert.True(match.Terrain.TrySampleHeight(spot.X, spot.Z, out spot.Y));
                        (low, high) = (MathF.Min(low, spot.Y), MathF.Max(high, spot.Y));
                        Assert.False(solid.TryRoof(spot.X, spot.Z, out _), $"{name}: {place} is in a building");
                    }

                    Assert.True(grid.IsOpenGround(place, heavy), $"{name}: {place} is in water or on a cliff");
                    Assert.True(high - low < 3, $"{name}: {place} is on a slope of {high - low} m");
                }
            }

            TestContext.Current.TestOutputHelper!.WriteLine($"{name}: {landings} landings, {ropes} ropes, {roofs} of them on roofs");
            Assert.InRange(landings, 150, 400);
            Assert.InRange(ropes, 200, 400);
        }
    }

    [Fact]
    public void FlaresLeadMissilesAwayUntilTheyAreUsedUp()
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId unit = Helicopter(town, new(0, 0, 0)), shooter = town.Unit(UnitIds.AntiTankTeam, Red, new(100, 0, 0));
        Vector3 place = town.Position(unit), near = place + new Vector3(100, 0, 0);
        int most = town.Entities.GetComponent<FlareLauncher>(unit).Charges;
        Assert.Equal(6, most);
        Assert.False(FlareLauncher.Deceives(town.Entities, unit, place + new Vector3(300, 0, 0), new(100)));
        Assert.True(FlareLauncher.Deceives(town.Entities, unit, near, new(100)));
        Assert.True(FlareLauncher.Deceives(town.Entities, unit, near, new(100 + FlareLauncher.BurnTicks - 1)));
        Assert.Equal(most - 1, town.Entities.GetComponent<FlareLauncher>(unit).Charges);
        for (int use = 1; use < most; use++) Assert.True(FlareLauncher.Deceives(town.Entities, unit, near, new((ulong)(100 + use * FlareLauncher.BurnTicks))));
        Assert.False(FlareLauncher.Deceives(town.Entities, unit, near, new((ulong)(100 + most * FlareLauncher.BurnTicks))));
        Assert.True(town.Entities.IsAlive(shooter));
    }

    [Fact]
    public void FlaresAlsoLeadSeekingMissilesAway()
    {
        using var field = new FortificationTests.Field();
        Vector3 place = field.Center + new Vector3(0, 60, 0);
        EntityId unit = field.Unit(UnitIds.TransportHelicopter, place, Blue);
        field.Entities.SetComponent(unit, new WorldTransform(place, Quaternion.Identity, Vector3.One));
        field.Entities.SetComponent(unit, AirMovementState.At(place));
        field.Unit(UnitIds.AirDefenceTeam, field.Center + new Vector3(0, 0, -200), Red);
        int most = field.Entities.GetComponent<FlareLauncher>(unit).Charges;
        double full = field.Entities.GetComponent<HealthState>(unit).Current;
        bool lost = false;
        for (int tick = 0; tick < 30 * FixedTickClock.DefaultTicksPerSecond && !lost; tick++)
        {
            field.Run(1);
            foreach (EntityId missile in field.Entities.Query<SeekingMissile>()) lost |= field.Entities.GetComponent<SeekingMissile>(missile).Loss == MissileLoss.Flares;
        }

        Assert.True(lost);
        Assert.Equal(most - 1, field.Entities.GetComponent<FlareLauncher>(unit).Charges);
        Assert.Equal(full, field.Entities.GetComponent<HealthState>(unit).Current);
    }

    [Fact]
    public void EveryStageSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7712);
        MatchComposition basis = settings.Composition;
        EntityId unit = default;
        EntityId[] squads = [];
        MatchComposition composition = basis with { Key = "lift-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 40);
            unit = factory.Create(content.Units[UnitIds.TransportHelicopter], place, Blue);
            squads = [.. Enumerable.Range(0, 2).Select(index => factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(index * 6, 0, -22), Blue))];
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        CancellationToken token = TestContext.Current.CancellationToken;
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, token);
        original.Simulation.RunTicks(5, token);
        EntityRegistry all = original.Simulation.Entities;
        Vector3 goal = all.GetComponent<WorldTransform>(unit).Position + new Vector3(250, 0, 0);
        original.Simulation.SubmitCommand(new SetLiftRiskCommand(Blue, [unit], true, original.Simulation.CurrentTick), original.Simulation.CurrentTick.Next());
        original.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [unit, .. squads], goal, original.Simulation.CurrentTick, shape: new() { Transport = TransportOrder.Rope }), original.Simulation.CurrentTick.Next());
        var seen = new HashSet<LiftStage>();
        for (int tick = 0; tick < 150 * Second && seen.Count < 5; tick++)
        {
            original.Simulation.RunTicks(1, token);
            if (!all.TryGetComponent(unit, out LiftOrder order) || !seen.Add(order.Stage)) continue;
            var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            Assert.Equal(order, restored.Simulation.Entities.GetComponent<LiftOrder>(unit));
            Assert.True(restored.Simulation.Entities.GetComponent<AirLifter>(unit).PressesOn);
            original.Simulation.RunTicks(20, token);
            restored.Simulation.RunTicks(20, token);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }

        Assert.Equal(5, seen.Count);
    }

    private static MatchRuntime Match(int seed) => MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, (ulong)seed) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);

    // An open place for the start, and any place that people can walk on for the goal.
    private static (Vector3 Start, Vector3 Goal) FindRoute(MatchRuntime match, Random random)
    {
        NavigationGrid grid = match.Services.Navigation.World.Grid;
        for (int attempt = 0; attempt < 50000; attempt++)
        {
            var start = new Vector3(150 + random.NextSingle() * 2700, 0, 150 + random.NextSingle() * 2700);
            float turn = random.NextSingle() * MathF.Tau;
            Vector3 goal = start + new Vector3(MathF.Cos(turn), 0, MathF.Sin(turn)) * 3000;
            if (Open(start, 50, NavigationMovementClass.Tracked) && Open(goal, 10, NavigationMovementClass.Infantry)) return (start, goal);
        }

        throw new InvalidOperationException("No open places.");

        bool Open(Vector3 place, int reach, NavigationMovementClass kind)
        {
            for (int x = -reach; x <= reach; x += 10)
            for (int z = -reach; z <= reach; z += 10)
            {
                Vector3 at = place + new Vector3(x, 0, z);
                if (at.X < 20 || at.Z < 20 || !match.Terrain.TrySampleHeight(at.X, at.Z, out _) || !grid.IsOpenGround(at, NavigationCapabilities.For(kind)) ||
                    !grid.TryWorldToCell(at, out NavigationCellCoordinate cell) || !grid.IsTraversable(cell, NavigationCapabilities.For(kind))) return false;
            }

            return true;
        }
    }

    private static EntityId Helicopter(SolidObstacleTests.Town town, Vector3 place, PlayerId? owner = null)
    {
        EntityId unit = town.Unit(UnitIds.TransportHelicopter, owner ?? Blue, place);
        Fill(town, unit);
        return unit;
    }

    private static void Fill(SolidObstacleTests.Town town, EntityId unit)
    {
        InventoryId fuel = town.Entities.GetComponent<UnitFuelState>(unit).InventoryId;
        town.Match.Inventories.Add(fuel, ResourceIds.Fuel, town.Match.Inventories.GetAddableQuantity(fuel, ResourceIds.Fuel, 1000));
    }

    private static EntityId[] Squads(SolidObstacleTests.Town town, int count, Vector3 place) =>
        [.. Enumerable.Range(0, count).Select(index => town.Unit(UnitIds.RifleSquad, Blue, place + new Vector3(index * 6, 0, 0)))];

    private static LiftOrder? Lift(SolidObstacleTests.Town town, EntityId unit) => town.Entities.TryGetComponent(unit, out LiftOrder order) ? order : null;
    private static AirMovementState Flight(SolidObstacleTests.Town town, EntityId unit) => town.Entities.GetComponent<AirMovementState>(unit);
    private static int Tick(SolidObstacleTests.Town town) => (int)town.Match.Simulation.CurrentTick.Value;
    private static float Flat(Vector3 way) => new Vector2(way.X, way.Z).Length();

    private static void Order(SolidObstacleTests.Town town, EntityId[] units, Vector3 goal, TransportOrder? transport) =>
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, goal, town.Match.Simulation.CurrentTick, shape: transport is { } order ? new() { Transport = order } : null),
            town.Match.Simulation.CurrentTick.Next());

    private static void Until(SolidObstacleTests.Town town, int ticks, Func<bool> done, string what)
    {
        for (int tick = 0; tick < ticks && !done(); tick++) town.Run(1);
        Assert.True(done(), $"{what}: {Describe(town)}");
    }

    private static string Describe(SolidObstacleTests.Town town)
    {
        var lines = new List<string>();
        foreach (EntityId unit in town.Entities.Query<AirLifter>(QueryIterationOrder.StableByEntityIndex))
            lines.Add($"{town.Position(unit)} {Lift(town, unit)} {town.Entities.GetComponent<Helicopter>(unit)} {Flight(town, unit).Status} {town.Entities.GetComponent<AirLifter>(unit)}");
        foreach (EntityId squad in town.Entities.Query<BoardOrder>(QueryIterationOrder.StableByEntityIndex)) lines.Add($"{town.Position(squad)} {town.Entities.GetComponent<BoardOrder>(squad)}");
        return string.Join('\n', lines);
    }
}
