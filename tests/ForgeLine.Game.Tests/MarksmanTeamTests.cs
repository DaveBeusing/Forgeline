using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class MarksmanTeamTests
{
    private const int Ready = 45, Seeds = 50;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();
    private static readonly WeaponDefinition Rifle = DirectorateContent.CreateWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.MarksmanRifle);

    [Fact]
    public void TheDefinitionFollowsTheRules()
    {
        UnitDefinition team = Units[UnitIds.MarksmanTeam];
        Assert.Equal(TechnologyCapabilityIds.FieldEngineering, team.RequiredTechnologyCapability);
        Assert.Equal(1.8, UnitDuels.Cost(team) / UnitDuels.Cost(Units[UnitIds.RifleSquad]), 1);
        Assert.Equal((320f, 4 * FixedTickClock.DefaultTicksPerSecond), (Rifle.RangeMeters, Rifle.FireIntervalTicks));
        Assert.All(Enum.GetValues<TargetClass>(), static target => Assert.Equal(target == TargetClass.Infantry, Rifle.Effectiveness.CanEngage(target)));
        // It has to see as far as it shoots.
        Assert.True(team.Observation!.RangeMeters >= Rifle.RangeMeters);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(8u)]
    public void EachHitTakesAtLeastOneSoldierOut(uint unit)
    {
        UnitDefinition target = Units[new UnitId(unit)];
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field), enemy = Enemy(field, target.Id, 200);
        Assert.True(RunUntilHurt(field, enemy) < 200);
        double lost = field.FullHealth(enemy) - field.Health(enemy);
        Assert.True(lost >= target.MaximumHealth / target.Soldiers, $"{target.DisplayName} lost only {lost}.");
        if (field.Entities.IsAlive(enemy)) Assert.NotEqual(SuppressionLevel.Normal, field.Entities.GetComponent<SuppressionState>(enemy).Level);
        Assert.True(field.Entities.HasComponent<LoudShot>(team));
    }

    [Theory]
    [InlineData(TargetChoice.CrewsFirst, 0)]
    [InlineData(TargetChoice.SpecialistsFirst, 1)]
    [InlineData(TargetChoice.Nearest, 2)]
    public void TheTeamTakesItsTargetsInTheChosenOrder(TargetChoice choice, int expected)
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field);
        field.Order(Choose(field, team, choice));
        EntityId[] enemies = [Enemy(field, UnitIds.MortarTeam, 210), Enemy(field, UnitIds.FieldMedic, 190), Enemy(field, UnitIds.RifleSquad, 170)];
        field.Run(4);
        Assert.Equal(enemies[expected], field.Entities.GetComponent<WeaponState>(team).Target);
    }

    [Fact]
    public void SomebodyMoreValuableReplacesAnOrdinaryTargetButNotAnOrderedOne()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field), squad = Enemy(field, UnitIds.RifleSquad, 170);
        field.Run(4);
        Assert.Equal(squad, Target());
        EntityId crew = Enemy(field, UnitIds.MortarTeam, 210);
        field.Run(12);
        Assert.Equal(crew, Target());
        field.Order(new AttackCommand(Blue, [team], squad, field.Now));
        field.Run(15);
        Assert.Equal(squad, Target());

        EntityId Target() => field.Entities.GetComponent<WeaponState>(team).Target;
    }

    [Fact]
    public void AnAttackMoveFollowsTheSameOrder()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field);
        Enemy(field, UnitIds.RifleSquad, 140);
        EntityId medic = Enemy(field, UnitIds.FieldMedic, 160);
        field.Order(new AttackMoveCommand(Blue, [team], field.Position(team) + new Vector3(60, 0, 0), field.Now));
        field.Run(8);
        Assert.Equal(medic, field.Entities.GetComponent<WeaponState>(team).Target);
    }

    [Fact]
    public void OnlyWeaponsWithGroupsOfTargetsTakeTheChoice()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId squad = field.Unit(UnitIds.RifleSquad, Blue, new(-120, 0, 60));
        PlayerTacticalActionCommand command = Choose(field, squad, TargetChoice.Nearest);
        field.Order(command);
        field.Run(2);
        Assert.Equal(PlayerTacticalActionFailureReason.NoEligibleUnits, command.FailureReason);
        Assert.False(field.Entities.HasComponent<TargetChoiceState>(squad));
    }

    [Fact]
    public void AShotGivesThePlaceAwayForThreeSecondsToEnemiesNearby()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field), target = Enemy(field, UnitIds.RifleSquad, 260);
        FactionId red = new((uint)Red.Value);
        // Nobody of the target's side is near enough to hear it.
        RunUntilHurt(field, target);
        field.Run(2);
        Assert.False(field.Match.Intelligence.TryGetContact(red, IntelligenceContactKey.FromEntity(team), out _));

        EntityId listener = Enemy(field, UnitIds.CargoTruck, 200);
        double before = field.Health(target);
        for (int tick = 0; tick < 100 && field.Health(target) == before; tick++) field.Run(1);
        field.Run(2);
        Assert.True(field.Match.Intelligence.TryGetContact(red, IntelligenceContactKey.FromEntity(team), out IntelligenceContact heard));
        Assert.True(heard is { IsHeard: true, IsSignal: false, IsAir: false, State: IntelligenceState.Detected, IdentityKey: 0 });
        Vector3 miss = heard.LastKnownPosition - field.Position(team);
        Assert.InRange(new Vector2(miss.X, miss.Z).Length(), 0, FactionIntelligenceStore.HeardShotCellMeters);
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyIdentified(red, team));

        field.Entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(LoudShot.NoticedTicks + 5);
        SimulationTick last = Seen();
        field.Run(20);
        Assert.Equal(last, Seen());

        SimulationTick Seen()
        {
            Assert.True(field.Match.Intelligence.TryGetContact(red, IntelligenceContactKey.FromEntity(team), out IntelligenceContact contact));
            return contact.LastSeenTick;
        }
    }

    [Fact]
    public void WhoeverSeesTheTeamFiringKnowsItForThreeSeconds()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = Team(field), target = Enemy(field, UnitIds.RifleSquad, 130);
        FactionId red = new((uint)Red.Value);
        field.Entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(Concealment.QuietTicks + 5);
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyIdentified(red, team));
        field.Entities.SetComponent(team, FirePolicyState.FireAtWill);
        RunUntilHurt(field, target);
        field.Entities.SetComponent(team, new FirePolicyState(FirePolicy.HoldFire));
        field.Run(3);
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(red, team));
        field.Run(LoudShot.NoticedTicks - 10);
        Assert.True(field.Match.Intelligence.IsEntityCurrentlyIdentified(red, team));
        field.Run(15);
        Assert.False(field.Match.Intelligence.IsEntityCurrentlyIdentified(red, team));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SmokeAndBuildingsStopTheShot(bool building)
    {
        using var field = new WeaponSetupTests.Field();
        // The house stands in the middle.
        float row = building ? 0 : 60;
        EntityId team = field.Unit(UnitIds.MarksmanTeam, Blue, new(-100, 0, row));
        field.Aim(team, Vector3.UnitX);
        EntityId enemy = field.Unit(UnitIds.RifleSquad, Red, new(100, 0, row));
        field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        // Behind the house somebody else sees the enemy, so that only the line of fire counts.
        if (building) field.Entities.SetComponent(field.Unit(UnitIds.CargoTruck, Blue, new(100, 0, row - 30)), new VisualSensorState(new((uint)Blue.Value), 200, 1));
        else field.Entities.AddComponent(field.Entities.CreateEntity(), new SmokeCloud(field.Position(team) + new Vector3(100, 0, 0), 15, default, new(field.Now.Value + 200)));
        field.Run(150);
        Assert.Equal(field.FullHealth(enemy), field.Health(enemy));
        if (building) return;
        field.Run(200);
        Assert.True(field.Health(enemy) < field.FullHealth(enemy));
    }

    [Fact]
    public void InCoverItStopsAMachineGunTeamOnOpenGroundButLosesToARifleSquadThatComesClose()
    {
        MatchComposition map = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey);
        IReadOnlyList<DuelBattle> guns = UnitDuels.Attack(map, UnitIds.MachineGunTeam, 1, UnitIds.MarksmanTeam, 1, DuelPlace.Cover, 300, Seeds, TestContext.Current.CancellationToken);
        IReadOnlyList<DuelBattle> rifles = UnitDuels.Attack(map, UnitIds.RifleSquad, 1, UnitIds.MarksmanTeam, 1, DuelPlace.Cover, 80, Seeds, TestContext.Current.CancellationToken);
        Assert.True(guns.Count(static battle => battle is { AttackerLeft: <= 0, DefenderLeft: > 0 }) >= Seeds * .9, Show(guns));
        Assert.True(rifles.Count(static battle => battle is { AttackerLeft: > 0, DefenderLeft: <= 0 }) >= Seeds * .9, Show(rifles));

        static string Show(IReadOnlyList<DuelBattle> battles) => string.Join("; ", battles.Select(static battle => $"{battle.AttackerLeft:0.00}/{battle.DefenderLeft:0.00} {battle.Seconds:0}s"));
    }

    [Fact]
    public void TheChoiceAndTheShotSurviveSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7692);
        MatchComposition basis = settings.Composition;
        EntityId team = default, squad = default;
        MatchComposition composition = basis with { Key = "marksman-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            team = factory.Create(content.Units[UnitIds.MarksmanTeam], place, Blue);
            squad = factory.Create(content.Units[UnitIds.RifleSquad], place + new Vector3(0, 0, 50), Red);
            EntityId crew = factory.Create(content.Units[UnitIds.MortarTeam], place + new Vector3(0, 0, 70), Red);
            foreach (EntityId enemy in (EntityId[])[squad, crew])
                if (entities.HasComponent<FirePolicyState>(enemy)) entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        Assert.True(gateway.SubmitTargetChoice(Blue, [team], TargetChoice.Nearest, original.Simulation.CurrentTick).Accepted);
        for (int tick = 0; tick < 200 && !original.Simulation.Entities.HasComponent<LoudShot>(team); tick++) original.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
        Assert.True(original.Simulation.Entities.HasComponent<LoudShot>(team));
        Assert.Equal(squad, original.Simulation.Entities.GetComponent<WeaponState>(team).Target);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            Assert.Equal(TargetChoice.Nearest, TargetPreference.ChoiceOf(runtime.Simulation.Entities, team));
            runtime.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            if (!ReferenceEquals(runtime, replayed)) ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }

        Assert.Single(ends);
    }

    /// <summary>A team that is set up and looks along the row in front of the house.</summary>
    private static EntityId Team(WeaponSetupTests.Field field)
    {
        EntityId team = field.Unit(UnitIds.MarksmanTeam, Blue, new(-130, 0, 60));
        field.Aim(team, Vector3.UnitX);
        field.Run(Ready);
        return team;
    }

    private static EntityId Enemy(WeaponSetupTests.Field field, UnitId unit, float distance)
    {
        EntityId enemy = field.Unit(unit, Red, new(distance - 130, 0, 60));
        if (field.Entities.HasComponent<FirePolicyState>(enemy)) field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        return enemy;
    }

    private static int RunUntilHurt(WeaponSetupTests.Field field, EntityId enemy)
    {
        int ticks = 0;
        for (; ticks < 200 && field.Health(enemy) == field.FullHealth(enemy); ticks++) field.Run(1);
        return ticks;
    }

    private static PlayerTacticalActionCommand Choose(WeaponSetupTests.Field field, EntityId unit, TargetChoice choice) =>
        PlayerTacticalActionCommand.SetTargetChoice(Blue, [unit], choice, field.Now, field.Match.Intelligence, field.Match.Services.Weapons, field.Match.Services.ArtilleryWeapons);
}
