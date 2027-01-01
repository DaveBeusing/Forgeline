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

public sealed class GunshipTests
{
    private const int Second = FixedTickClock.DefaultTicksPerSecond;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Definition = DirectorateContent.CreateUnitCatalog()[UnitIds.Gunship];
    private static readonly WeaponCatalog Weapons = DirectorateContent.CreateWeaponCatalog();

    [Fact]
    public void ItsRoundsFillItsStockAndItCostsMoreThanTwoTanks()
    {
        GunshipArms arms = Definition.Arms!.Value;
        Assert.Equal(Definition.AmmunitionCapacity, new[] { arms.Missiles, arms.Rockets, arms.Gun }.Select(Weapons.GetRequired).Sum(weapon => weapon.MagazineSize * weapon.AmmunitionPerShot), 6);
        Assert.Equal(8, Weapons.GetRequired(arms.Missiles).MagazineSize);
        double tank = DirectorateContent.CreateUnitCatalog()[UnitIds.MainBattleTank].Costs.Sum(static cost => cost.Quantity);
        Assert.InRange(Definition.Costs.Sum(static cost => cost.Quantity) / tank, 2.1, 2.3);
        // Rifles do not get through its armour.
        ArmorProfileDefinition armor = DirectorateContent.CreateArmorCatalog().GetRequired(Definition.ArmorProfileId);
        double rifle = Weapons.GetRequired(DirectorateContent.CreateUnitCatalog()[UnitIds.RifleSquad].WeaponId).Effectiveness.Penetration;
        Assert.True(new[] { armor.Front, armor.Side, armor.Rear, armor.Top }.All(part => part > rifle));
    }

    [Theory]
    [InlineData(UnitIdName.Tank, GunshipWeapon.Crew, GunshipWeapon.Missiles)]
    [InlineData(UnitIdName.Squad, GunshipWeapon.Crew, GunshipWeapon.Gun)]
    [InlineData(UnitIdName.Truck, GunshipWeapon.Crew, GunshipWeapon.Gun)]
    [InlineData(UnitIdName.Truck, GunshipWeapon.Missiles, GunshipWeapon.Missiles)]
    [InlineData(UnitIdName.Squad, GunshipWeapon.Rockets, GunshipWeapon.Rockets)]
    public void TheCrewSavesMissilesForArmourUnlessThePlayerChooses(UnitIdName kind, GunshipWeapon chosen, GunshipWeapon expected)
    {
        using var field = new FortificationTests.Field();
        EntityId unit = Fly(field, field.Center);
        field.Submit(new SetGunshipCommand(Blue, [unit], chosen, null, field.Match.Simulation.CurrentTick));
        Gunship full = State(field, unit);
        Dummy(field, kind, field.VisibleFrom(field.Guard, 130));
        Until(field, 20 * Second, () => State(field, unit).Of(expected) < full.Of(expected), "a shot");
        field.Run(4 * Second);
        foreach (GunshipWeapon other in new[] { GunshipWeapon.Missiles, GunshipWeapon.Rockets, GunshipWeapon.Gun })
            if (other != expected) Assert.Equal(full.Of(other), State(field, unit).Of(other));
    }

    [Fact]
    public void BehindAHillItIsSeenOnlyWhileItRises()
    {
        using var field = new FortificationTests.Field();
        (Vector3 place, Vector3 goal) = FindHill(field);
        EntityId unit = Fly(field, place), tank = Dummy(field, UnitIdName.Tank, goal);
        Watch(field, tank);
        field.Submit(new AttackCommand(Blue, [unit], tank, field.Match.Simulation.CurrentTick));
        int risen = 0, seen = 0;
        float farthest = 0;
        double before = Health(field, tank);
        var heights = new List<GunshipStep> { GunshipStep.Free };
        for (int tick = 0; tick < 60 * Second; tick++)
        {
            field.Run(1);
            Gunship state = State(field, unit);
            if (heights[^1] != state.Step) heights.Add(state.Step);
            farthest = MathF.Max(farthest, Flat(field.Position(unit) - place));
            bool visible = field.Match.Intelligence.IsEntityCurrentlyIdentified(new((uint)Red.Value), unit);
            bool open = field.Position(unit).Y > field.Ground(field.Position(unit)).Y + 52;
            if (open) risen++;
            if (visible) { seen++; Assert.True(open, $"tick {tick}, {state.Step}, {field.Position(unit).Y - field.Ground(field.Position(unit)).Y}"); }
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"{string.Join(' ', heights)}; up {risen}, seen {seen}, hits {before - Health(field, tank)}, moved {farthest}");
        Assert.True(heights.Count(static step => step == GunshipStep.Risen) >= 2);
        Assert.True(seen > 0);
        Assert.InRange(farthest, 0, 25);
        Assert.True(before - Health(field, tank) >= 2 * 290 * .5);
    }

    [Fact]
    public void InARunItFliesOverTheTargetFiresRocketsAndComesBack()
    {
        using var field = new FortificationTests.Field();
        EntityId unit = Fly(field, field.Center + new Vector3(0, 0, -200));
        EntityId[] squads = [.. Enumerable.Range(0, 3).Select(index => Dummy(field, UnitIdName.Squad, field.Ground(field.Center + new Vector3(index * 7 - 7, 0, 60)), 900))];
        Watch(field, squads[1]);
        field.Submit(new SetGunshipCommand(Blue, [unit], null, GunshipAttack.Run, field.Match.Simulation.CurrentTick));
        field.Submit(new AttackCommand(Blue, [unit], squads[1], field.Match.Simulation.CurrentTick));
        int passes = 0;
        GunshipStep last = GunshipStep.Free;
        for (int tick = 0; tick < 90 * Second && State(field, unit).Rockets > 0; tick++)
        {
            int rockets = State(field, unit).Rockets;
            field.Run(1);
            Gunship state = State(field, unit);
            if (state.Rockets < rockets) Assert.True(Flat(field.Entities.GetComponent<AirMovementState>(unit).Velocity) > 8 && (state.Step == GunshipStep.Run || state.Rockets == 0), $"{state.Step}");
            if (last == GunshipStep.Run && state.Step == GunshipStep.Passed) passes++;
            last = state.Step;
        }

        field.Run(3 * Second);
        TestContext.Current.TestOutputHelper!.WriteLine($"passes {passes}, rockets {State(field, unit).Rockets}, {string.Join(' ', squads.Select(squad => 900 - Health(field, squad)))}");
        Assert.True(passes >= 1);
        Assert.Equal(0, State(field, unit).Rockets);
        // The rockets hurt everybody around the target.
        Assert.All(squads, squad => Assert.True(Health(field, squad) < 900));
        Assert.Equal(8, State(field, unit).Missiles);
    }

    [Fact]
    public void ItKeepsOutOfKnownAirDefenceUnlessItIsOrderedToAttackIt()
    {
        using var field = new FortificationTests.Field();
        EntityId tank = Dummy(field, UnitIdName.Tank, field.Center), team = Dummy(field, UnitIdName.AirDefence, field.Center + new Vector3(10, 0, 0));
        field.Entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
        Watch(field, tank);
        float reach = Weapons.GetRequired(DirectorateContent.WeaponIds.ShoulderMissile).RangeMeters;
        Vector3 away = Inwards(field);
        EntityId unit = Fly(field, field.Center + away * (reach + 160));
        field.Submit(new AttackCommand(Blue, [unit], tank, field.Match.Simulation.CurrentTick));
        float nearest = float.MaxValue;
        for (int tick = 0; tick < 25 * Second; tick++)
        {
            field.Run(1);
            nearest = MathF.Min(nearest, Flat(field.Position(unit) - field.Position(team)));
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"nearest {nearest}, {State(field, unit)}");
        Assert.InRange(nearest, reach, reach + 100);
        Assert.Equal(GunshipStep.Waiting, State(field, unit).Step);
        // It comes into reach by a move and leaves again when it has nothing else to do.
        field.Submit(new MoveEntitiesCommand(Blue, [unit], field.Ground(field.Center + away * (reach - 120)), field.Match.Simulation.CurrentTick));
        Until(field, 30 * Second, () => Flat(field.Position(unit) - field.Position(team)) < reach - 100, "the player's order counts");
        Until(field, 30 * Second, () => Flat(field.Position(unit) - field.Position(team)) > reach + 20, "it leaves");
        // Ordered against the team it goes in.
        double before = Health(field, team);
        field.Submit(new AttackCommand(Blue, [unit], team, field.Match.Simulation.CurrentTick));
        Until(field, 60 * Second, () => Health(field, team) < before, "the attack");
    }

    [Fact]
    public void WithoutMissilesItReturnsAndIsReadyInTime()
    {
        using var field = new AirSupplyTests.Field();
        EntityId pad = field.Pad(), unit = field.Unit(UnitIds.Gunship, Blue, field.Position(pad) + new Vector3(0, 0, 250));
        Lift(field.Entities, field.Inventories, unit, field.Match.Terrain, field.Position(unit));
        field.Run(2);
        Assert.Equal(8, field.Entities.GetComponent<Gunship>(unit).Missiles);
        // Its missiles are gone, and with them their share of the stock.
        WeaponState weapon = field.Entities.GetComponent<WeaponState>(unit);
        field.Entities.SetComponent(unit, weapon with { MagazineShotsRemaining = 0 });
        field.Inventories.Remove(field.Entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition, 96);
        int down = -1, ready = -1;
        for (int tick = 0; tick < 120 * Second && ready < 0; tick++)
        {
            field.Run(1);
            Helicopter state = field.Entities.GetComponent<Helicopter>(unit);
            if (down < 0 && state.Step == HelicopterStep.Service) down = tick;
            if (down >= 0 && state.Step == HelicopterStep.Ready) ready = tick;
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"on the pad after {down / (float)Second} s, ready after {(ready - down) / (float)Second} s");
        Assert.True(down >= 0 && ready >= 0);
        Assert.InRange(ready - down, 1, 45 * Second);
        Assert.Equal(pad, field.Entities.GetComponent<Helicopter>(unit).Pad);
        Assert.Equal(8, field.Entities.GetComponent<Gunship>(unit).Missiles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoGunshipsStopATankPlatoonOnlyWithoutAirDefence(bool airDefence)
    {
        using var field = new FortificationTests.Field();
        Vector3 away = Inwards(field), start = field.Center;
        EntityId[] tanks = [.. Enumerable.Range(0, 4).Select(index => field.Unit(UnitIds.MainBattleTank, start + new Vector3(index * 14 - 21, 0, 0), Red))];
        EntityId[] cover = airDefence ? [field.Unit(UnitIds.FlakTank, start + new Vector3(-7, 0, 14), Red), field.Unit(UnitIds.AirDefenceTeam, start + new Vector3(7, 0, 14), Red)] : [];
        field.Entities.DestroyEntity(field.Guard);
        EntityId[] units = [Fly(field, start + away * 420 + new Vector3(-30, 0, 0)), Fly(field, start + away * 420 + new Vector3(30, 0, 0))];
        // Only the gunships look, so the platoon is not known before.
        field.Submit(new AttackMoveCommand(Blue, units, field.Ground(start), field.Match.Simulation.CurrentTick));
        for (int tick = 0; tick < 150 * Second && units.Any(field.Entities.IsAlive) && tanks.Any(field.Entities.IsAlive); tick++) field.Run(1);
        int lostTanks = tanks.Count(tank => !field.Entities.IsAlive(tank)), lost = units.Count(unit => !field.Entities.IsAlive(unit));
        TestContext.Current.TestOutputHelper!.WriteLine($"air defence {airDefence}: tanks lost {lostTanks}, gunships lost {lost}, {string.Join(' ', units.Where(field.Entities.IsAlive).Select(unit => $"{State(field, unit)} {Health(field, unit)}"))}");
        if (airDefence) Assert.True(lostTanks <= 1 && cover.Any(field.Entities.IsAlive));
        else Assert.True(lostTanks >= 3 && lost == 0);
    }

    [Fact]
    public void OnAnAttackMoveItStopsInTheReachOfItsMissilesAndFliesOnAfterwards()
    {
        using var field = new FortificationTests.Field();
        Vector3 away = Inwards(field), start = field.Center;
        EntityId[] tanks = [.. Enumerable.Range(0, 2).Select(index => field.Unit(UnitIds.MainBattleTank, start + new Vector3(index * 22 - 11, 0, 0), Red))];
        foreach (EntityId tank in tanks) field.Entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
        field.Entities.DestroyEntity(field.Guard);
        EntityId unit = Fly(field, start + away * 600);
        field.Submit(new AttackMoveCommand(Blue, [unit], field.Ground(start), field.Match.Simulation.CurrentTick));
        float nearest = float.MaxValue;
        for (int tick = 0; tick < 150 * Second && tanks.Any(field.Entities.IsAlive); tick++)
        {
            field.Run(1);
            if (tanks.Any(field.Entities.IsAlive)) nearest = MathF.Min(nearest, Flat(field.Position(unit) - start));
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"nearest {nearest:0} m, missiles {State(field, unit).Missiles}");
        Assert.DoesNotContain(tanks, field.Entities.IsAlive);
        Assert.InRange(nearest, 100, 420);
        // Nothing is left there, so it flies to its destination.
        for (int tick = 0; tick < 60 * Second && Flat(field.Position(unit) - start) > 30 && State(field, unit).Missiles > 0; tick++) field.Run(1);
        Assert.True(Flat(field.Position(unit) - start) <= 30 || State(field, unit).Missiles == 0);
    }

    [Fact]
    public void ARunSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7714);
        MatchComposition basis = settings.Composition;
        EntityId unit = default, tank = default;
        MatchComposition composition = basis with { Key = "gunship-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position;
            unit = factory.Create(content.Units[UnitIds.Gunship], place, Blue);
            entities.SetComponent(unit, default(Helicopter));
            tank = factory.Create(content.Units[UnitIds.MainBattleTank], place + new Vector3(0, 0, 90), Red);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        SimulationTick now = original.Simulation.CurrentTick;
        original.Simulation.SubmitCommand(new SetGunshipCommand(Blue, [unit], GunshipWeapon.Rockets, GunshipAttack.Run, now), now.Next());
        original.Simulation.SubmitCommand(PlayerTacticalActionCommand.Attack(Blue, [unit], tank, now, original.Intelligence, original.Services.Weapons, original.Services.ArtilleryWeapons), now.Next());
        for (int tick = 0; tick < 600 && !original.Simulation.Entities.GetComponent<Gunship>(unit).Runs; tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.True(original.Simulation.Entities.GetComponent<Gunship>(unit).Runs);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(200, TestContext.Current.CancellationToken);
            Assert.Equal((GunshipWeapon.Rockets, GunshipAttack.Run), (runtime.Simulation.Entities.GetComponent<Gunship>(unit).Weapon, runtime.Simulation.Entities.GetComponent<Gunship>(unit).Attack));
        }

        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(original).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(replayed).ComputeSha256());
    }

    [Fact]
    public void TheSettingsOfACommandFitInOneNumber()
    {
        foreach (GunshipWeapon? weapon in new GunshipWeapon?[] { null, GunshipWeapon.Crew, GunshipWeapon.Missiles, GunshipWeapon.Rockets, GunshipWeapon.Gun })
            foreach (GunshipAttack? attack in new GunshipAttack?[] { null, GunshipAttack.Hover, GunshipAttack.Run })
            {
                if (weapon is null && attack is null) continue;
                int code = new SetGunshipCommand(Blue, [new EntityId(1, 1)], weapon, attack, default).Code;
                Assert.True(SetGunshipCommand.IsValid(code));
                SetGunshipCommand read = SetGunshipCommand.Decode(Blue, [new EntityId(1, 1)], code, default);
                Assert.Equal((weapon, attack), (read.Weapon, read.Attack));
            }

        Assert.All(new[] { -1, 0, 3, 13, 50, 100 }, code => Assert.False(SetGunshipCommand.IsValid(code)));
    }

    public enum UnitIdName { Tank, Squad, Truck, AirDefence }

    private static Gunship State(FortificationTests.Field field, EntityId unit) => field.Entities.GetComponent<Gunship>(unit);

    private static double Health(FortificationTests.Field field, EntityId unit) => field.Entities.IsAlive(unit) ? field.Entities.GetComponent<HealthState>(unit).Current : 0;

    private static float Flat(Vector3 value) => new Vector2(value.X, value.Z).Length();

    /// <summary>The way to the middle of the map, where there is room.</summary>
    private static Vector3 Inwards(FortificationTests.Field field)
    {
        AxisAlignedBounds map = field.Match.Terrain.WorldBounds;
        return Vector3.Normalize(((map.Minimum + map.Maximum) / 2 - field.Center) with { Y = 0 });
    }

    private static void Until(FortificationTests.Field field, int ticks, Func<bool> reached, string what)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            if (reached()) return;
            field.Run(1);
        }

        Assert.Fail(what);
    }

    /// <summary>A gunship in the air with full tanks and all rounds.</summary>
    private static EntityId Fly(FortificationTests.Field field, Vector3 place)
    {
        EntityId unit = field.Unit(UnitIds.Gunship, place, Blue);
        Lift(field.Entities, field.Match.Inventories, unit, field.Match.Terrain, place);
        field.Run(2);
        return unit;
    }

    private static void Lift(EntityRegistry entities, InventoryStore inventories, EntityId unit, TerrainWorld terrain, Vector3 place)
    {
        Assert.True(terrain.TrySampleHeight(place.X, place.Z, out float ground));
        place.Y = ground + 45;
        entities.SetComponent(unit, entities.GetComponent<WorldTransform>(unit) with { Position = place });
        entities.SetComponent(unit, AirMovementState.At(place));
        entities.SetComponent(unit, default(Helicopter));
        if (entities.HasComponent<LandingOrder>(unit)) entities.RemoveComponent<LandingOrder>(unit);
        foreach ((InventoryId inventory, ResourceId resource, double capacity) in new[]
            { (entities.GetComponent<AmmunitionState>(unit).InventoryId, ResourceIds.Ammunition, Definition.AmmunitionCapacity), (entities.GetComponent<UnitFuelState>(unit).InventoryId, ResourceIds.Fuel, Definition.FuelCapacity) })
            inventories.Add(inventory, resource, capacity - inventories.GetQuantity(inventory, resource));
    }

    /// <summary>An enemy that does not fire and takes many hits.</summary>
    private static EntityId Dummy(FortificationTests.Field field, UnitIdName kind, Vector3 place, double health = 5_000)
    {
        EntityId unit = field.Unit(kind switch { UnitIdName.Tank => UnitIds.MainBattleTank, UnitIdName.Squad => UnitIds.RifleSquad, UnitIdName.Truck => UnitIds.CargoTruck, _ => UnitIds.AirDefenceTeam }, place, Red);
        field.Entities.SetComponent(unit, new HealthState(health, health));
        if (field.Entities.HasComponent<FirePolicyState>(unit)) field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        return unit;
    }

    /// <summary>Somebody of the own side sees the target.</summary>
    private static void Watch(FortificationTests.Field field, EntityId target)
    {
        EntityId eyes = field.Entities.CreateEntity();
        field.Entities.AddComponent(eyes, new WorldTransform(field.Position(target) + new Vector3(0, 30, 10), Quaternion.Identity, Vector3.One));
        field.Entities.AddComponent(eyes, new VisualSensorState(new((uint)Blue.Value), 100));
        field.Run(2);
    }

    /// <summary>Two places between which a hill blocks the line at the usual flight height, but not from high up.</summary>
    private static (Vector3 Place, Vector3 Goal) FindHill(FortificationTests.Field field)
    {
        var policy = new TerrainLineOfFirePolicy(field.Match.Terrain);
        TerrainWorld terrain = field.Match.Terrain;
        for (float x = 100; x <= 1600; x += 80)
            for (float z = 100; z <= 1600; z += 80)
                for (int step = 0; step < 8; step++)
                {
                    Vector2 way = new(MathF.Cos(step * MathF.PI / 4), MathF.Sin(step * MathF.PI / 4)), end = new Vector2(x, z) + way * 230;
                    if (!terrain.TrySampleHeight(x, z, out float low) || !terrain.TrySampleHeight(end.X, end.Y, out float other)) continue;
                    Vector3 place = new(x, low, z), goal = new(end.X, other, end.Y);
                    if (!field.IsOpen(goal) || !field.IsOpen(place)) continue;
                    if (!policy.HasLineOfFire(place + Vector3.UnitY * 58, goal + Vector3.UnitY * 2) && policy.HasLineOfFire(place + Vector3.UnitY * 98, goal + Vector3.UnitY)) return (place, goal);
                }

        throw new InvalidOperationException("No hill.");
    }
}
