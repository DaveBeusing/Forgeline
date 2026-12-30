using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ArmouredCarrierTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly MatchContent Content = CentralDivideScenario.CreateContent();
    private static readonly UnitDefinition Carrier = Content.Units[UnitIds.ArmouredCarrier], Fighting = Content.Units[UnitIds.InfantryFightingVehicle];

    [Fact]
    public void ItCostsLittleMoreThanHalfOfAFightingVehicleAndNeedsTheFirstResearch()
    {
        Assert.InRange(Carrier.Costs.Sum(static cost => cost.Quantity) / Fighting.Costs.Sum(static cost => cost.Quantity), .5, .6);
        TechnologyDefinition research = Content.Technologies.Definitions.Single(item => item.Unlocks.Contains(Carrier.RequiredTechnologyCapability));
        Assert.Equal(TechnologyIds.IndustrialStandardization, research.Id);
        Assert.Contains(Carrier.DisplayName, research.EffectDescription);
        Assert.Equal([Carrier.Id], Content.Units.Definitions.Where(static unit => unit.SideDoors).Select(static unit => unit.Id));
        Assert.Throws<InvalidOperationException>(() => (Carrier with { PassengerCapacity = 0 }).Validate());
    }

    [Fact]
    public void MachineGunsDoNotStopItAndOneMissileDoes()
    {
        Assert.False(Content.Weapons.GetRequired(DirectorateContent.WeaponIds.MachineGun).Effectiveness.CanEngage(Carrier.TargetClass));
        ArmorProfileDefinition armor = Content.Armor.GetRequired(Carrier.ArmorProfileId);
        Assert.All(Enum.GetValues<ArmorZone>(), zone => Assert.True(ArmorDamageResolver.Resolve(Content.Weapons.GetRequired(DirectorateContent.WeaponIds.AntiTankMissile).Damage,
            Content.Weapons.GetRequired(DirectorateContent.WeaponIds.AntiTankMissile).Effectiveness, armor, zone).AppliedDamage >= Carrier.MaximumHealth));

        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        EntityId vehicle = town.Unit(Carrier.Id, Blue, new(-60, 0, -40));
        foreach (int side in (int[])[-1, 1]) town.Unit(UnitIds.MachineGunTeam, Red, new(-60 + side * 8, 0, 60));
        Order(town, [vehicle], new(-60, 0, 40), null);
        town.Run(300);
        Assert.Equal(Carrier.MaximumHealth, town.Health(vehicle));
        Assert.InRange(Flat(town.Position(vehicle) - town.Ground(new(-60, 0, 40))), 0, 5);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(45, 0)]
    [InlineData(-80, 0)]
    [InlineData(0, -100)]
    public void ThreeSquadsAreOutAfterTwoSecondsAndTheHullIsBetweenThemAndTheEnemy(int x, int z)
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        (EntityId vehicle, EntityId[] squads) = Loaded(town, new(-60, 0, 0));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Red, new Vector3(-60 + x, 0, z));
        town.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        foreach (EntityId unit in squads.Append(vehicle)) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        town.Run(20);
        Order(town, [vehicle], new(-60, 0, 0), new() { Transport = TransportOrder.Unload });
        Until(town, 60, () => town.Entities.GetComponent<TroopCarrier>(vehicle).RampOpen);
        ulong opened = town.Match.Simulation.CurrentTick.Value;
        Until(town, 60, () => !squads.Any(town.Entities.HasComponent<Passenger>));
        Assert.InRange(town.Match.Simulation.CurrentTick.Value - opened, 1UL, 40UL);
        town.Run(2);
        foreach (EntityId squad in squads)
        {
            InfantryProtection protection = town.Match.Services.Cover.ProtectionAt(town.Position(squad), town.Position(squad) - town.Position(enemy));
            Assert.True(protection.DamageMultiplier <= CoverSpot.HeavyMultiplier, $"{town.Position(squad) - town.Position(vehicle)}");
            // It does not help against fire from behind.
            Assert.Equal(1, town.Match.Services.Cover.ProtectionAt(town.Position(squad), town.Position(enemy) - town.Position(squad)).DamageMultiplier);
        }
        // Without an order it stays there as cover. A moving hull protects nobody.
        Vector3 place = town.Position(vehicle);
        town.Run(200);
        Assert.InRange(Flat(town.Position(vehicle) - place), 0, .5f);
        Assert.Equal("VEHICLE", town.Match.Services.Cover.NameOf(town.Match.Services.Cover.ProtectionAt(town.Position(squads[0])).AreaKey));
        Order(town, [vehicle], new(20, 0, 60), null);
        town.Run(30);
        Assert.Equal(1, town.Match.Services.Cover.ProtectionAt(town.Position(squads[0])).DamageMultiplier);
    }

    [Theory]
    [InlineData(AdvanceBehaviour.Careful, 0, 100)]
    [InlineData(AdvanceBehaviour.Careful, 45, 0)]
    [InlineData(AdvanceBehaviour.Careful, 0, -100)]
    [InlineData(AdvanceBehaviour.Fast, 0, 100)]
    [InlineData(AdvanceBehaviour.Fast, 45, 0)]
    public void ARetreatingOrFollowingCarrierNeverPushesItsSquads(AdvanceBehaviour behaviour, int x, int z)
    {
        using var town = new SolidObstacleTests.Town("shed_wood", 0);
        (EntityId vehicle, EntityId[] squads) = Loaded(town, new(-60, 0, 0));
        EntityId enemy = town.Unit(UnitIds.RifleSquad, Red, new Vector3(-60 + x, 0, z));
        foreach (EntityId unit in (EntityId[])[enemy, vehicle, .. squads]) town.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        Assert.True(Submit(town, PlayerTacticalActionCommand.SetAdvance(Blue, [vehicle], behaviour, town.Match.Simulation.CurrentTick, town.Match.Intelligence,
            town.Match.Services.Weapons, town.Match.Services.ArtilleryWeapons)).AcceptedTargetCount == 1);
        Vector3 start = town.Position(vehicle);
        Order(town, [vehicle], new(-60, 0, 0), new() { Transport = TransportOrder.Unload });
        Until(town, 120, () => !squads.Any(town.Entities.HasComponent<Passenger>));
        Vector3[] places = [.. squads.Select(town.Position)];
        if (behaviour == AdvanceBehaviour.Careful)
        {
            for (int tick = 0; tick < 500; tick++) { town.Run(1); Check(); }
            Assert.All(squads, squad => Assert.InRange(Flat(town.Position(squad) - places[Array.IndexOf(squads, squad)]), 0, .3f));
            Assert.InRange(Flat(town.Position(vehicle) - start), CarrierConduct.WithdrawMeters - 12, CarrierConduct.WithdrawMeters + 20);
            Assert.True(Flat(town.Position(vehicle) - town.Position(enemy)) > Flat(start - town.Position(enemy)) + 50);
            Assert.False(town.Entities.HasComponent<WithdrawOrder>(vehicle));
            return;
        }

        // It waits while they stand, and drives behind them when they go.
        for (int tick = 0; tick < 100; tick++) { town.Run(1); Check(); }
        Assert.InRange(Flat(town.Position(vehicle) - start), 0, 1);
        Assert.True(town.Entities.HasComponent<ProtectOrder>(vehicle));
        Order(town, squads, new(-60, 0, -90), null);
        for (int tick = 0; tick < 500; tick++) { town.Run(1); Check(); }
        Assert.All(squads, squad => Assert.InRange(Flat(town.Position(squad) - town.Ground(new(-60, 0, -90))), 0, 14));
        Assert.InRange(squads.Min(squad => Flat(town.Position(squad) - town.Position(vehicle))), 8, 50);

        void Check()
        {
            // The hull keeps off every squad.
            WorldTransform hull = town.Entities.GetComponent<WorldTransform>(vehicle);
            foreach (EntityId squad in squads)
            {
                Vector3 local = Vector3.Transform(town.Position(squad) - hull.Position, Quaternion.Conjugate(hull.Rotation));
                Assert.False(MathF.Abs(local.X) < hull.Scale.X * .5f && MathF.Abs(local.Z) < hull.Scale.Z * .5f, $"{town.Match.Simulation.CurrentTick.Value}: {local}");
            }
        }
    }

    [Fact]
    public void ACompanyWithCarriersTakesAVillageWithHalfTheLossesOfOneOnFoot()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);
        UnitDuels.Arena arena = UnitDuels.Arena.Find(map);
        var results = new (double Losses, bool Taken)[60];
        Parallel.For(0, 60, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => results[i] = Assault(arena, i / 2, i % 2 == 1));
        double walking = results.Where(static (_, i) => i % 2 == 0).Sum(static item => item.Losses), riding = results.Where(static (_, i) => i % 2 == 1).Sum(static item => item.Losses);
        TestContext.Current.TestOutputHelper?.WriteLine($"on foot {walking / 30:0.00} squads, {results.Where(static (_, i) => i % 2 == 0).Count(static item => item.Taken)} villages; with carriers {riding / 30:0.00} squads, {results.Where(static (_, i) => i % 2 == 1).Count(static item => item.Taken)} villages");
        Assert.True(results.Where(static (_, i) => i % 2 == 1).All(static item => item.Taken), string.Join(' ', results.Select(static item => $"{item.Losses:0.0}{(item.Taken ? "+" : "-")}")));
        Assert.True(riding <= walking * .5, $"{riding / 30:0.00} squads with carriers, {walking / 30:0.00} on foot: " + string.Join(' ', results.Select(static item => $"{item.Losses:0.0}")));
    }

    // Six squads against three machine guns in a village. The carriers bring them close under smoke.
    private static (double Losses, bool Taken) Assault(UnitDuels.Arena arena, int seed, bool ride)
    {
        using MatchRuntime match = arena.Create(DuelPlace.Village, seed);
        EntityRegistry entities = match.Simulation.Entities;
        var random = new Random(696 + seed);
        (float sine, float cosine) = MathF.SinCos(random.NextSingle() * MathF.Tau);
        Vector2 village = arena.Middle(DuelPlace.Village), ahead = new(sine, cosine), across = new(cosine, -sine);
        EntityId[] guns = [.. Enumerable.Range(-1, 3).Select(i => Unit(UnitIds.MachineGunTeam, village + across * i * 25, Red, -ahead))];
        EntityId[] squads = [.. Enumerable.Range(0, 6).Select(i => Unit(UnitIds.RifleSquad, village - ahead * 280 + across * (i - 2.5f) * 12, Blue, ahead))];
        Run(20);
        if (!ride) Attack(squads);
        else
        {
            EntityId[] carriers = [.. Enumerable.Range(0, 2).Select(i => Unit(UnitIds.ArmouredCarrier, village - ahead * 262 + across * (i * 2 - 1) * 14, Blue, ahead))];
            Submit([.. squads, .. carriers], village - ahead * 262, new() { Transport = TransportOrder.Board });
            for (int tick = 0; tick < 800 && !squads.All(entities.HasComponent<Passenger>); tick++) Run(1);
            // Whoever found no way to the vehicle walks.
            Submit(carriers, village - ahead * 45, new() { Transport = TransportOrder.UnloadUnderSmoke });
            for (int tick = 0; tick < 1600 && squads.Any(squad => entities.IsAlive(squad) && entities.HasComponent<Passenger>(squad)); tick++) Run(1);
            Attack([.. squads.Where(entities.IsAlive)]);
        }
        for (int tick = 0; tick < 2400 && guns.Any(Lives) && squads.Any(Lives); tick += 5) Run(5);
        return (squads.Sum(squad => Lives(squad) ? 1 - entities.GetComponent<HealthState>(squad).Current / entities.GetComponent<HealthState>(squad).Maximum : 1), !guns.Any(Lives));

        bool Lives(EntityId unit) => entities.IsAlive(unit) && !(entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted);
        void Run(int ticks) => match.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        void Attack(EntityId[] units) => match.Simulation.SubmitCommand(new AttackMoveCommand(Blue, units, UnitDuels.Ground(match.Terrain, village), match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        void Submit(EntityId[] units, Vector2 place, MoveShape shape) =>
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, UnitDuels.Ground(match.Terrain, place), match.Simulation.CurrentTick, shape: shape), match.Simulation.CurrentTick.Next());
        EntityId Unit(UnitId kind, Vector2 place, PlayerId owner, Vector2 way)
        {
            Vector2 free = place;
            for (int step = 0; step < 200; step++)
            {
                float turn = step * 2.4f, away = MathF.Sqrt(step) * 2.5f;
                free = place + new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * away;
                if (match.Services.Navigation.World.Grid.IsOpenGround(UnitDuels.Ground(match.Terrain, free), Navigation.NavigationCapabilities.For(match.Services.UnitDefinitions[kind].MovementClass))) break;
            }
            EntityId unit = match.UnitFactory.Create(match.Services.UnitDefinitions[kind], UnitDuels.Ground(match.Terrain, free), owner);
            float heading = MathF.Atan2(way.X, way.Y);
            entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            entities.SetComponent(unit, entities.GetComponent<GroundMovementState>(unit) with { HeadingRadians = heading });
            entities.SetComponent(unit, new FirePolicyState(FirePolicy.FireAtWill));
            return unit;
        }
    }

    [Theory]
    [InlineData(AdvanceBehaviour.Careful)]
    [InlineData(AdvanceBehaviour.Fast)]
    public void ItsConductSurvivesSaveAndReplay(AdvanceBehaviour behaviour)
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7696);
        MatchComposition basis = settings.Composition;
        EntityId vehicle = default;
        EntityId[] squads = [];
        MatchComposition composition = basis with { Key = "carrier-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 30);
            vehicle = factory.Create(content.Units[UnitIds.ArmouredCarrier], place, Blue);
            squads = [.. Enumerable.Range(0, 3).Select(i => factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(i * 6 - 6, 0, -22), Blue))];
            EntityId enemy = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 110), Red);
            foreach (EntityId unit in (EntityId[])[vehicle, .. squads]) entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            return result;
        } };
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        Run(5);
        EntityRegistry entities = original.Simulation.Entities;
        Vector3 at = entities.GetComponent<WorldTransform>(vehicle).Position;
        Assert.True(gateway.SubmitAdvance(Blue, [vehicle], behaviour, original.Simulation.CurrentTick).Accepted);
        Assert.True(gateway.SubmitMovement(Blue, [.. squads, vehicle], at, original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Transport = TransportOrder.Board }).Accepted);
        for (int tick = 0; tick < 500 && !squads.All(entities.HasComponent<Passenger>); tick++) Run(1);
        Assert.True(gateway.SubmitMovement(Blue, [vehicle], at + new Vector3(0, 0, 15), original.Simulation.CurrentTick, FormationTemplate.Compact, new() { Transport = TransportOrder.Unload }).Accepted);
        for (int tick = 0; tick < 400 && squads.Count(entities.HasComponent<Passenger>) != 1; tick++) Run(1);
        Check(() => squads.Count(entities.HasComponent<Passenger>) == 1);
        Run(25);
        Check(() => behaviour == AdvanceBehaviour.Fast ? entities.HasComponent<ProtectOrder>(vehicle) : entities.HasComponent<WithdrawOrder>(vehicle));

        void Run(int ticks) => original.Simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);
        void Check(Func<bool> stage)
        {
            Assert.True(stage());
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
            using var restored = MatchPersistenceService.Restore(save, Resolve);
            using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
            Assert.All((MatchRuntime[])[original, restored, replayed], runtime => Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256()));
            // The saved match goes on in the same way.
            restored.Simulation.RunTicks(30, TestContext.Current.CancellationToken);
            Run(30);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        }
    }

    private static (EntityId Vehicle, EntityId[] Squads) Loaded(SolidObstacleTests.Town town, Vector3 place)
    {
        EntityId vehicle = town.Unit(Carrier.Id, Blue, place);
        EntityId[] squads = [.. Enumerable.Range(0, 3).Select(i => town.Unit(UnitIds.RifleSquad, Blue, place + new Vector3(i * 6 - 6, 0, -16)))];
        Order(town, [vehicle, .. squads], place, new() { Transport = TransportOrder.Board });
        Until(town, 400, () => squads.All(town.Entities.HasComponent<Passenger>));
        Until(town, 100, () => !town.Entities.GetComponent<TroopCarrier>(vehicle).RampOpen);
        return (vehicle, squads);
    }

    private static PlayerTacticalActionCommand Submit(SolidObstacleTests.Town town, PlayerTacticalActionCommand command)
    {
        town.Match.Simulation.SubmitCommand(command, town.Match.Simulation.CurrentTick.Next());
        town.Run(1);
        return command;
    }

    private static void Order(SolidObstacleTests.Town town, EntityId[] units, Vector3 place, MoveShape? shape) =>
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, units, town.Ground(place), town.Match.Simulation.CurrentTick, shape: shape), town.Match.Simulation.CurrentTick.Next());

    private static void Until(SolidObstacleTests.Town town, int ticks, Func<bool> done)
    {
        for (int tick = 0; tick < ticks && !done(); tick++) town.Run(1);
        Assert.True(done());
    }

    private static float Flat(Vector3 way) => MathF.Sqrt(way.X * way.X + way.Z * way.Z);
}
