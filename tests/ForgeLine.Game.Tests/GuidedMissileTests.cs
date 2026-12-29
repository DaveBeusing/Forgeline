using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class GuidedMissileTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly Vector3 Post = new(-120, 0, 60);

    [Fact]
    public void AGuidedWeaponNeedsASpeedAndAMinimumRangeBelowItsRange()
    {
        WeaponDefinition weapon = DirectorateContent.CreateWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.AntiTankMissile);
        Assert.Equal((WeaponDeliveryModel.GuidedMissile, 300f, 40f, 120f), (weapon.DeliveryModel, weapon.RangeMeters, weapon.MinimumRangeMeters, weapon.ProjectileSpeedMetersPerSecond));
        Assert.Throws<ArgumentOutOfRangeException>(() => Weapon(speed: 0, minimum: 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => Weapon(speed: 120, minimum: 300));
        Assert.Throws<ArgumentOutOfRangeException>(() => Weapon(speed: 120, minimum: -1));

        static WeaponDefinition Weapon(float speed, float minimum) => new(new WeaponId(1), 300, 1, 1, new DamagePayload(1), WeaponDeliveryModel.GuidedMissile,
            projectileSpeedMetersPerSecond: speed, projectileRadiusMeters: .2f, projectileLifetimeTicks: 80, minimumRangeMeters: minimum);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(90, 2)]
    [InlineData(180, 2)]
    public void ATankSurvivesTwoHitsOnlyFromTheFront(int degrees, int hits)
    {
        using var field = new Range(degrees);
        for (int hit = 1; hit <= hits; hit++)
        {
            Assert.True(field.Entities.IsAlive(field.Tank));
            double before = field.Field.Health(field.Tank);
            field.Until(() => !field.Entities.IsAlive(field.Tank) || field.Field.Health(field.Tank) < before);
        }
        Assert.False(field.Entities.IsAlive(field.Tank) && field.Field.Health(field.Tank) > 0);
    }

    [Fact]
    public void SmokeBetweenShooterAndTargetMakesEveryMissileMiss()
    {
        for (int part = 1; part <= 9; part++)
            foreach (int delay in (int[])[1, 12, 26])
            {
                using var field = new Range(90);
                field.UntilLaunch();
                field.Field.Run(delay);
                Vector3 from = field.Field.Position(field.Team), to = field.Field.Position(field.Tank);
                field.Cloud(Vector3.Lerp(from, to, part / 10f));
                field.UntilMissileIsGone();
                Assert.Equal(field.Field.FullHealth(field.Tank), field.Field.Health(field.Tank));
                Assert.Equal(MissileLoss.Smoke, field.Report.Loss);
            }
    }

    [Fact]
    public void ATankHidesInSmokeByItselfUnlessThePlayerTurnsThatOff()
    {
        using var field = new Range(0, keepsSmoke: false);
        int charges = field.Charges;
        field.UntilLaunch();
        field.UntilMissileIsGone();
        Assert.Equal((charges - 1, MissileLoss.Smoke), (field.Charges, field.Report.Loss));
        Assert.Equal(field.Field.FullHealth(field.Tank), field.Field.Health(field.Tank));

        using var off = new Range(0, keepsSmoke: false);
        PlayerTacticalActionCommand Set(bool automatic) => PlayerTacticalActionCommand.SetAutomaticSmoke(Red, [off.Tank], automatic, off.Field.Now,
            off.Field.Match.Intelligence, off.Field.Match.Services.Weapons, off.Field.Match.Services.ArtilleryWeapons);
        off.Field.Order(Set(false));
        off.UntilLaunch();
        Assert.True(off.Entities.HasComponent<KeepsSmoke>(off.Tank));
        off.UntilMissileIsGone();
        Assert.Equal((charges, MissileLoss.None), (off.Charges, off.Report.Loss));
        Assert.True(off.Field.Health(off.Tank) < off.Field.FullHealth(off.Tank));
        off.Field.Order(Set(true));
        off.Field.Run(2);
        Assert.False(off.Entities.HasComponent<KeepsSmoke>(off.Tank));
    }

    [Fact]
    public void AMissileFromCloseByIsFasterThanTheSmoke()
    {
        using var field = new Range(90, keepsSmoke: false, distance: 90);
        field.UntilLaunch();
        field.UntilMissileIsGone();
        Assert.Equal(MissileLoss.None, field.Report.Loss);
        Assert.True(field.Field.Health(field.Tank) < field.Field.FullHealth(field.Tank));
    }

    [Theory]
    [InlineData(MissileLoss.Obstacle)]
    [InlineData(MissileLoss.ShooterPinned)]
    [InlineData(MissileLoss.ShooterMoved)]
    [InlineData(MissileLoss.ShooterGone)]
    [InlineData(MissileLoss.TargetGone)]
    public void AMissileIsLostWhenNobodyCanSteerItToTheTarget(MissileLoss loss)
    {
        using var field = new Range(90);
        field.UntilLaunch();
        field.Field.Run(5);
        EntityId missile = field.Missile;
        SimulationTick now = field.Field.Now;
        switch (loss)
        {
            // The house stands in the middle of the field.
            case MissileLoss.Obstacle: field.Entities.SetComponent(field.Tank, field.Entities.GetComponent<WorldTransform>(field.Tank) with { Position = field.Field.Ground(new(70, 0, -35)) + Vector3.UnitY * 1.5f }); break;
            case MissileLoss.ShooterPinned: field.Entities.SetComponent(field.Team, new SuppressionState(.95, SuppressionLevel.Pinned, now, now)); break;
            case MissileLoss.ShooterMoved: field.Field.Order(new MoveEntitiesCommand(Blue, [field.Team], field.Field.Ground(Post + new Vector3(0, 0, 25)), now)); break;
            case MissileLoss.ShooterGone: field.Entities.DestroyEntity(field.Team); break;
            case MissileLoss.TargetGone: field.Entities.DestroyEntity(field.Tank); break;
        }
        for (int tick = 0; tick < 30 && field.Entities.GetComponent<GuidedMissile>(missile).Loss == MissileLoss.None; tick++) field.Field.Run(1);
        Assert.Equal(loss, field.Entities.GetComponent<GuidedMissile>(missile).Loss);
        if (loss != MissileLoss.ShooterGone) Assert.Equal((missile, loss), (field.Report.Missile, field.Report.Loss));
        field.UntilMissileIsGone();
        if (loss != MissileLoss.TargetGone) Assert.Equal(field.Field.FullHealth(field.Tank), field.Field.Health(field.Tank));
    }

    [Fact]
    public void TheTeamIsHarmlessForSoldiersAndForTanksThatAreTooClose()
    {
        using var field = new Range(90, distance: 28);
        EntityId squad = field.Field.Unit(UnitIds.RifleSquad, Red, Post + new Vector3(100, 0, 12));
        field.Entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        field.Field.Run(120);
        Assert.Equal((FireObstacle.TooClose, FireObstacle.CannotHurt), (field.Field.Obstacle(field.Team, field.Tank), field.Field.Obstacle(field.Team, squad)));
        Assert.InRange(field.Field.Match.Services.FireObstacles.Find(field.Entities, field.Field.Now, field.Team, field.Tank).Meters, 10, 14);
        Assert.Equal((field.Field.FullHealth(field.Tank), field.Field.FullHealth(squad)), (field.Field.Health(field.Tank), field.Field.Health(squad)));
        Assert.Equal(40, field.Ammunition);
    }

    [Fact]
    public void FourMissilesAreAllUntilASupplyTruckComes()
    {
        using var field = new Range(0);
        for (int shot = 1; shot <= 4; shot++)
        {
            field.UntilLaunch();
            Assert.Equal(40 - 10 * shot, field.Ammunition);
            field.UntilMissileIsGone();
            field.Entities.SetComponent(field.Tank, new HealthState(field.Field.FullHealth(field.Tank), field.Field.FullHealth(field.Tank)));
        }
        field.Field.Run(200);
        Assert.Equal((0, FireObstacle.NoAmmunition), (field.Ammunition, field.Field.Obstacle(field.Team, field.Tank)));

        EntityId truck = field.Field.Unit(UnitIds.SupplyTruck, Blue, Post - new Vector3(10, 0, 0));
        field.Load(truck, 100);
        field.Field.Order(new ResupplyCommand(Blue, [field.Team], field.Field.Now));
        field.Until(() => field.Ammunition >= 40, 1200);
        Assert.True(field.Stock(truck) <= 60);
    }

    [Fact]
    public void AMissileInFlightSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7565);
        MatchComposition basis = settings.Composition;
        EntityId scout = default;
        MatchComposition composition = basis with { Key = "guided-missile-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            factory.Create(content.Units[UnitIds.AntiTankTeam], place, Blue);
            scout = factory.Create(content.Units[UnitIds.ScoutVehicle], place + new Vector3(12, 0, 0), Blue);
            EntityId tank = factory.Create(content.Units[UnitIds.MainBattleTank], place + new Vector3(0, 0, 110), Red);
            entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        Assert.True(gateway.SubmitAutomaticSmoke(Blue, [scout], false, original.Simulation.CurrentTick).Accepted);
        for (int tick = 0; tick < 200 && !Flying(original).IsValid; tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.True(Flying(original).IsValid);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.True(runtime.Simulation.Entities.HasComponent<KeepsSmoke>(scout));
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(40, TestContext.Current.CancellationToken);
            Assert.False(Flying(runtime).IsValid);
        }
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Throws<MatchPersistenceException>(() => MatchPersistenceService.Restore(save with { SchemaVersion = 18 }, Resolve));

        static EntityId Flying(MatchRuntime runtime)
        {
            foreach (EntityId missile in runtime.Simulation.Entities.Query<GuidedMissile>()) return missile;
            return EntityId.Invalid;
        }
    }

    [Fact]
    public void ATeamBeatsATankFromTheSideMoreOftenThanFromTheFront()
    {
        int side = Wins(90), front = Wins(0), charged = Wins(0, charges: true);
        Assert.True(side >= 25 && front <= 10 && charged <= 5, $"side {side}, front {front}, charged {charged} of 50");

        // The tank uses its smoke. Whatever still stands after a minute and a half has won.
        static int Wins(int degrees, bool charges = false)
        {
            int wins = 0;
            for (int seed = 0; seed < 50; seed++)
            {
                var random = new Random(seed);
                using var field = new Range(degrees + random.Next(-25, 26), keepsSmoke: false, distance: random.Next(110, 260));
                if (charges) field.Field.Order(new AttackMoveCommand(Red, [field.Tank], field.Field.Position(field.Team), field.Field.Now));
                field.Field.Run(random.Next(0, 40));
                for (int tick = 0; tick < 1800 && field.Lives(field.Tank); tick += 5)
                {
                    field.Field.Run(5);
                    if (charges && Vector3.Distance(field.Field.Position(field.Tank), field.Field.Position(field.Team)) < 30) break;
                }
                if (!field.Lives(field.Tank)) wins++;
            }
            return wins;
        }
    }

    [Fact]
    public void ARifleSquadAlwaysBeatsTheTeam()
    {
        int wins = 0;
        for (int seed = 0; seed < 50; seed++)
        {
            var random = new Random(seed);
            using var field = new Range(90, distance: 280);
            field.Entities.DestroyEntity(field.Scout);
            float angle = random.NextSingle() * 1.2f - .6f, distance = random.Next(100, 200);
            EntityId squad = field.Field.Unit(UnitIds.RifleSquad, Red, Post + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * distance);
            field.Field.Order(new AttackMoveCommand(Red, [squad], field.Field.Position(field.Team), field.Field.Now));
            for (int tick = 0; tick < 1800 && field.Lives(field.Team); tick += 5) field.Field.Run(5);
            Assert.Equal(field.Field.FullHealth(squad), field.Field.Health(squad));
            if (!field.Lives(field.Team)) wins++;
        }
        Assert.Equal(50, wins);
    }

    /// <summary>A team in the open and a tank that only stands there, seen from the side that the angle names.</summary>
    private sealed class Range : IDisposable
    {
        internal Range(int degrees, bool keepsSmoke = true, float distance = 200)
        {
            Field = new();
            Team = Field.Unit(UnitIds.AntiTankTeam, Blue, Post);
            Tank = Field.Unit(UnitIds.MainBattleTank, Red, Post + Vector3.UnitX * distance);
            Field.Aim(Team, Vector3.UnitX);
            float heading = (degrees - 90) * MathF.PI / 180;
            Entities.SetComponent(Tank, Entities.GetComponent<GroundMovementState>(Tank) with { HeadingRadians = heading });
            Entities.SetComponent(Tank, Entities.GetComponent<WorldTransform>(Tank) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            Entities.SetComponent(Tank, new FirePolicyState(FirePolicy.HoldFire));
            if (keepsSmoke) Entities.AddComponent(Tank, new KeepsSmoke());
            // The tank is known without a scout.
            Scout = Field.Unit(UnitIds.ScoutVehicle, Blue, Post + new Vector3(distance * .5f, 0, 25));
            Entities.SetComponent(Scout, new FirePolicyState(FirePolicy.HoldFire));
        }

        internal WeaponSetupTests.Field Field { get; }
        internal EntityRegistry Entities => Field.Entities;
        internal EntityId Team { get; }
        internal EntityId Tank { get; }
        internal EntityId Scout { get; }
        internal int Charges => Entities.GetComponent<SmokeLauncher>(Tank).Charges;
        internal MissileReport Report => Entities.GetComponent<MissileReport>(Team);
        internal double Ammunition => Stock(Team);

        internal EntityId Missile
        {
            get
            {
                foreach (EntityId missile in Entities.Query<GuidedMissile>()) return missile;
                return EntityId.Invalid;
            }
        }

        internal double Stock(EntityId unit) => Field.Match.Inventories.GetAvailableQuantity(Entities.TryGetComponent(unit, out SupplyProvider provider)
            ? provider.InventoryId : Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition);
        internal void Load(EntityId truck, double quantity) =>
            Assert.True(Field.Match.Inventories.Add(Entities.GetComponent<SupplyProvider>(truck).InventoryId, ResourceIds.Ammunition, quantity).Succeeded);
        internal void Cloud(Vector3 place)
        {
            EntityId cloud = Entities.CreateEntity();
            Entities.AddComponent(cloud, new SmokeCloud(place, 10, Field.Now, new(Field.Now.Value + 200)));
        }

        internal bool Lives(EntityId unit) => Entities.IsAlive(unit) && Field.Health(unit) > 0;
        internal void UntilLaunch() => Until(() => Missile.IsValid);
        internal void UntilMissileIsGone() => Until(() => !Missile.IsValid);
        internal void Until(Func<bool> done, int ticks = 400)
        {
            for (int tick = 0; tick < ticks; tick++)
            {
                if (done()) return;
                Field.Run(1);
            }
            Assert.Fail("It never happened.");
        }

        public void Dispose() => Field.Dispose();
    }
}
