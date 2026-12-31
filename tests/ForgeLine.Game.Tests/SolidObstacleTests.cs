using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SolidObstacleTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void LinesMeetTurnedBoxesExactlyWhereTheyStand()
    {
        var random = new Random(558);
        float Next(float low, float high) => low + (high - low) * random.NextSingle();
        SolidBox[] boxes = [.. Enumerable.Range(0, 120).Select(_ =>
        {
            (float sine, float cosine) = MathF.SinCos(Next(0, MathF.Tau));
            float bottom = Next(-2, 2);
            return new SolidBox(new(Next(-300, 300), Next(-300, 300)), new(cosine, sine), new(Next(1, 25), Next(1, 12)), bottom, bottom + Next(4, 20));
        })];
        var all = new SolidObstacleSet();
        all.SetFixed(boxes[..60]);
        Assert.True(all.SetBuilt(boxes[60..]));
        Assert.False(all.SetBuilt([.. boxes[60..]]));
        SolidObstacleSet[] single = [.. boxes.Select(box => { var set = new SolidObstacleSet(); set.SetFixed([box]); return set; })];
        int blocked = 0;
        for (int line = 0; line < 2000; line++)
        {
            Vector3 from = new(Next(-340, 340), Next(1, 14), Next(-340, 340)), to = from + new Vector3(Next(-160, 160), Next(-4, 4), Next(-160, 160));
            bool expected = single.Any(set => set.Blocks(from, to));
            Assert.Equal(expected, all.Blocks(from, to));
            Assert.Equal(expected, all.Blocks(to, from));
            if (expected) blocked++;

            // Small steps along the line find the same first wall.
            float first = float.PositiveInfinity;
            for (int step = 0; step <= 1600; step++)
            {
                Vector3 point = Vector3.Lerp(from, to, step / 1600f);
                if (!boxes.Any(box => point.Y >= box.Bottom && point.Y <= box.Top && box.Covers(point.X, point.Z) && !box.Covers(from.X, from.Z))) continue;
                first = step / 1600f;
                break;
            }
            bool hit = all.TryHit(from, to, out float part);
            if (float.IsFinite(first)) { Assert.True(hit); Assert.InRange(part, first - 1 / 1600f - 1e-4f, first + 1e-4f); }
        }
        Assert.InRange(blocked, 200, 1800);
    }

    [Fact]
    public void LowWallsOnlyHideThoseWhoDuckAndRoofsAreFound()
    {
        var set = new SolidObstacleSet();
        Assert.True(set.IsEmpty);
        Assert.False(set.TryRoof(0, 0, out _));
        set.SetBuilt([new(new(50, 0), Vector2.UnitX, new(1, 10), 0, 2.6f), new(new(100, 0), Vector2.UnitX, new(5, 5), 0, 9)]);
        Vector3 standing = new(0, 2, 0), wall = new(70, 1.5f, 0);
        Assert.False(set.Blocks(standing, wall));
        Assert.True(set.Blocks(standing, wall, ducked: true));
        Assert.False(set.Blocks(standing with { Y = 6 }, wall with { Y = 6 }, ducked: true));
        Assert.True(set.Blocks(standing, new(150, 2, 0)));
        // Whoever stands in a building or is a building is not hidden by it.
        Assert.False(set.Blocks(standing, new(98, 2, 0)));
        Assert.True(set.TryHit(standing, new(98, 2, 0), out float part));
        Assert.Equal(95f / 98, part, 4);
        Assert.False(set.TryHit(new(98, 2, 0), new(150, 2, 0), out _));
        Assert.True(set.TryRoof(103, -4, out float roof));
        Assert.Equal(9, roof);
        Assert.False(set.TryRoof(106, 0, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHouseProtectsBothSidesUntilItFalls(bool blueShoots)
    {
        using var town = new Town("apartment_brick", 3000);
        EntityId near = town.Unit(UnitIds.MainBattleTank, blueShoots ? Blue : Red, new(-45, 0, 0));
        EntityId far = town.Unit(UnitIds.MainBattleTank, blueShoots ? Red : Blue, new(45, 0, 0));
        town.Run(120);
        Assert.False(town.Match.Intelligence.IsEntityCurrentlyIdentified(new(blueShoots ? 1u : 2u), far));
        Assert.False(town.LineOfFire(near, far));
        Assert.False(town.LineOfFire(far, near));
        Assert.Equal(town.FullHealth(near), town.Health(near));
        Assert.Equal(town.FullHealth(far), town.Health(far));

        town.Match.Services.SettlementBuildings.ApplyDamage(0, int.MaxValue);
        town.Match.Services.SettlementBuildings.FlushGeometry();
        town.Run(1);
        Assert.True(town.LineOfFire(near, far));
        Assert.True(town.LineOfFire(far, near));
        town.Run(120);
        Assert.True(town.Health(near) < town.FullHealth(near) || town.Health(far) < town.FullHealth(far));
    }

    [Fact]
    public void AShellStopsAtTheHouseAndDamagesIt()
    {
        using var town = new Town("apartment_brick", 3000);
        EntityId shooter = town.Unit(UnitIds.MainBattleTank, Blue, new(-60, 0, 0));
        EntityId target = town.Unit(UnitIds.MainBattleTank, Red, new(30, 0, 0));
        foreach (EntityId tank in (EntityId[])[shooter, target]) town.Entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
        WeaponDefinition gun = town.Match.Services.Weapons.GetRequired(DirectorateContent.WeaponIds.MainBattleCannon);
        EntityId shell = town.Entities.CreateEntity();
        town.Entities.AddComponent(shell, new WorldTransform(town.Position(shooter), Quaternion.Identity, Vector3.One));
        town.Entities.AddComponent(shell, new ProjectileState(shooter, new FactionId(1), gun.Id,
            Vector3.Normalize(town.Position(target) - town.Position(shooter)) * gun.ProjectileSpeedMetersPerSecond, gun.ProjectileLifetimeTicks, gun.ProjectileRadiusMeters, gun.Damage));
        Vector3? impact = null;
        for (int tick = 0; tick < 40 && impact is null; tick++)
        {
            town.Run(1);
            foreach (CombatEvent item in town.Match.Services.CombatRuntime.Events)
                if (item.Type == CombatEventType.Impact) impact = item.Position;
        }
        SolidBox house = town.Match.Services.Obstacles.Fixed[0];
        Assert.NotNull(impact);
        Assert.InRange(Vector2.Distance(new(impact.Value.X, impact.Value.Z), house.Middle), 4, 16);
        Assert.Equal(town.FullHealth(target), town.Health(target));
        Assert.Equal(SettlementBuildingStage.Damaged, town.Match.Services.SettlementBuildings.GetCondition(0).Stage);
    }

    [Fact]
    public void HighShellsBurstOnTheRoofAndFlyOverHousesOnTheirWay()
    {
        using var town = new Town("apartment_brick", 3000);
        EntityId gun = town.Unit(UnitIds.MobileArtillery, Blue, new(-140, 0, 0));
        town.Unit(UnitIds.ScoutVehicle, Blue, new(-30, 0, 30));
        town.Run(3);
        SolidBox house = town.Match.Services.Obstacles.Fixed[0];
        float Impact(Vector3 target)
        {
            var command = PlayerTacticalActionCommand.FireMissionCoordinate(Blue, [gun], target, 1, town.Match.Simulation.CurrentTick,
                town.Match.Intelligence, town.Match.Services.Weapons, town.Match.Services.ArtilleryWeapons);
            town.Match.Simulation.SubmitCommand(command, town.Match.Simulation.CurrentTick.Next());
            for (int tick = 0; tick < 400; tick++)
            {
                town.Run(1);
                foreach (CombatEvent item in town.Match.Services.CombatRuntime.Events)
                    if (item.Type == CombatEventType.Impact)
                    {
                        Assert.True(town.Match.Terrain.TrySampleHeight(item.Position.X, item.Position.Z, out float ground));
                        Assert.Equal(house.Covers(item.Position.X, item.Position.Z) ? house.Top : ground, item.Position.Y, 2);
                        return item.Position.Y;
                    }
            }
            throw new InvalidOperationException("No impact.");
        }
        Assert.Equal(house.Top, Impact(town.Ground(default)), 2);
        Assert.True(Impact(town.Ground(new(-40, 0, 40))) < house.Bottom + 6);
    }

    [Fact]
    public void AnAttackingTankDrivesOnUntilTheHouseIsOutOfTheWay()
    {
        using var town = new Town("apartment_brick", 3000);
        EntityId tank = town.Unit(UnitIds.MainBattleTank, Blue, new(-70, 0, 0));
        EntityId target = town.Unit(UnitIds.ScoutVehicle, Red, new(45, 0, 0));
        EntityId scout = town.Unit(UnitIds.ScoutVehicle, Blue, new(45, 0, 45));
        foreach (EntityId unit in (EntityId[])[target, scout]) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(5);
        var command = PlayerTacticalActionCommand.Attack(Blue, [tank], target, town.Match.Simulation.CurrentTick,
            town.Match.Intelligence, town.Match.Services.Weapons, town.Match.Services.ArtilleryWeapons);
        town.Match.Simulation.SubmitCommand(command, town.Match.Simulation.CurrentTick.Next());
        town.Run(5);
        Assert.Equal(1, command.AcceptedTargetCount);
        Assert.False(town.LineOfFire(tank, target));
        Vector3 start = town.Position(tank);
        // Without the scout nobody sees the target any more.
        town.Entities.SetComponent(scout, new VisualSensorState(new(1), 1, 1));
        int tick = 0;
        for (; tick < 900 && town.Health(target) >= town.FullHealth(target); tick++) town.Run(1);
        Assert.True(town.Health(target) < town.FullHealth(target), $"The tank stopped at {town.Position(tank)}.");
        Assert.True(Vector3.Distance(start, town.Position(tank)) > 10);
    }

    [Fact]
    public void MapsWithoutSettlementsKeepTheirRules()
    {
        using MatchRuntime match = EngagementPolicyTests.Create();
        match.Simulation.RunTicks(2, TestContext.Current.CancellationToken);
        Assert.True(match.Services.Obstacles.IsEmpty);
        Assert.Contains(match.Battlefield.WorldObjects, static item => item.Visual == WorldVisualId.PropRock);
    }

    [Fact]
    public void ASettledMapHasItsHousesRocksAndBases()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)), TestContext.Current.CancellationToken);
        match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        SolidObstacleSet obstacles = match.Services.Obstacles;
        Assert.True(obstacles.Fixed.Count > match.Services.SettlementBuildings.Buildings.Count);
        Assert.NotEmpty(obstacles.Built);
        foreach (SolidBox box in obstacles.Fixed)
        {
            Assert.True(match.Terrain.TrySampleHeight(box.Middle.X, box.Middle.Y, out float ground));
            Assert.InRange(ground, box.Bottom - 4, box.Top);
        }
    }

    /// <summary>A match on open ground with one turned house and nobody who gives orders.</summary>
    internal sealed class Town : IDisposable
    {
        private static readonly Lazy<Vector3> Site = new(FindOpenGround);

        internal Town(string model, ushort yaw, int reach = 16, SkirmishOpponentConfiguration? west = null,
            params (string Model, Vector2 Offset, ushort Yaw)[] scenery)
        {
            MatchComposition original = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
            BattlefieldDefinition map = original.Battlefield;
            Vector3 middle = Site.Value;
            var obstacles = new List<AxisAlignedBounds>();
            // A turned house is covered by several boxes in the plan.
            var item = new SettlementObject(SettlementCatalog.IndexOf(model), (int)(middle.X * 1000), (int)(middle.Y * 1000) - SettlementCatalog.FoundationMillimeters,
                (int)(middle.Z * 1000), yaw, 1000, 255);
            SettlementModel size = SettlementCatalog.Models[item.Model];
            int pieces = yaw % 9000 == 0 ? 1 : (Math.Max(size.Width, size.Depth) / 2 * 2 + 7999) / 8000;
            for (int i = 0; i < pieces; i++)
                obstacles.Add(new(middle - new Vector3(reach, 100, reach), middle + new Vector3(reach, 100, reach)));
            var plan = new SettlementPlan([item, .. scenery.Select(thing => new SettlementObject(SettlementCatalog.IndexOf(thing.Model),
                (int)((middle.X + thing.Offset.X) * 1000), item.Y, (int)((middle.Z + thing.Offset.Y) * 1000), thing.Yaw, 1000, 255))], [], [], [], [.. obstacles], null);
            var settled = new BattlefieldDefinition(map.Metadata, map.Starts.ToArray(), map.Resources.ToArray(), map.WorldObjects.ToArray(), map.Sites.ToArray(),
                map.RoadNodes.ToArray(), map.RoadEdges.ToArray(), map.Crossings.ToArray(), map.Objectives.ToArray(),
                [.. map.StaticNavigationObstacles, .. obstacles], map.TerrainVisual) { Settlement = plan };
            MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026,
                composition: original with { Key = "test.solid.town.v1", Battlefield = settled, Identity = null }) with
                { Participants = CentralDivideScenario.CreateDefaultParticipants(west is not null, false) };
            // A computer opponent plays the western side.
            if (west is not null)
                settings = settings with { Scenario = settings.Scenario with { OpponentConfigurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.Scenario.OpponentConfigurations) { [1] = west } } };
            Match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        }

        internal MatchRuntime Match { get; }
        internal EntityRegistry Entities => Match.Simulation.Entities;

        internal Vector3 Ground(Vector3 offset)
        {
            Vector3 position = Site.Value + offset;
            Assert.True(Match.Terrain.TrySampleHeight(position.X, position.Z, out position.Y));
            return position;
        }

        internal EntityId Unit(UnitId kind, PlayerId owner, Vector3 offset) =>
            Match.UnitFactory.Create(Match.Services.UnitDefinitions[kind], Ground(offset), owner);

        internal Vector3 Position(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        internal double Health(EntityId unit) => Entities.TryGetComponent(unit, out HealthState health) ? health.Current : 0;
        internal double FullHealth(EntityId unit) => Entities.TryGetComponent(unit, out HealthState health) ? health.Maximum : 1;
        internal bool LineOfFire(EntityId from, EntityId to) =>
            new TerrainLineOfFirePolicy(Match.Terrain, solid: Match.Services.Obstacles, entities: Entities).HasLineOfFire(from, to, Position(from), Position(to));
        internal void Run(int ticks) => Match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        public void Dispose() => Match.Dispose();

        internal CoverSpot[] Around(Func<CoverSpot, bool> kind)
        {
            var spots = new List<CoverSpot>();
            Match.Services.Cover.FindSpots(Site.Value, 120, spots);
            return [.. spots.Where(kind)];
        }

        internal void UnderFire(EntityId squad, Vector3 flight, int ticks)
        {
            for (int tick = 0; tick < ticks; tick++)
            {
                Entities.SetComponent(squad, new SuppressionState(.05, SuppressionLevel.Normal, Match.Simulation.CurrentTick, Match.Simulation.CurrentTick)
                { FireDirection = flight });
                Run(1);
            }
        }

        private static Vector3 FindOpenGround()
        {
            using MatchRuntime match = EngagementPolicyTests.Create();
            var fire = new TerrainLineOfFirePolicy(match.Terrain);
            for (float z = 400; z < 2800; z += 30)
                for (float x = 400; x < 2600; x += 30)
                {
                    if (!match.Terrain.TrySampleHeight(x, z, out float height)) continue;
                    if (match.Battlefield.StaticNavigationObstacles.Any(solid => x + 170 > solid.Minimum.X && x - 170 < solid.Maximum.X &&
                        z + 100 > solid.Minimum.Z && z - 100 < solid.Maximum.Z)) continue;
                    var points = new List<Vector3>();
                    for (int side = -75; side <= 75; side += 25)
                        for (int along = -150; along <= 150; along += 25)
                            points.Add(new(x + along, match.Terrain.TrySampleHeight(x + along, z + side, out float level) ? level + .9f : 1000, z + side));
                    if (points.All(point => MathF.Abs(point.Y - height) < 4) && points.All(from => MathF.Abs(from.X - x) > 80 || points.All(to =>
                        MathF.Abs(to.X - x) > 80 || fire.HasLineOfFire(from, to)))) return new(x, height, z);
                }
            throw new InvalidOperationException("No open level ground.");
        }
    }
}
