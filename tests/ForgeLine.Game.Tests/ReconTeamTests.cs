using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Logistics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class ReconTeamTests
{
    private const int Ready = 81, Quiet = Concealment.QuietTicks + 1;
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly FactionId BlueSide = new(1), RedSide = new(2);
    private static readonly UnitDefinitionCatalog Units = DirectorateContent.CreateUnitCatalog();

    [Fact]
    public void TheDefinitionFollowsTheRules()
    {
        UnitDefinition team = Units[UnitIds.ReconTeam], rifles = Units[UnitIds.RifleSquad];
        Assert.Equal(TechnologyCapabilityId.None, team.RequiredTechnologyCapability);
        // With its drone. Without it, the team costs 1.2 times as much as rifles.
        Assert.Equal(1.5, team.Costs.Sum(static cost => cost.Quantity) / rifles.Costs.Sum(static cost => cost.Quantity), 1);
        Assert.Throws<InvalidOperationException>(() => (team with { StillDetectionFactor = 1 }).Validate());
        Assert.Throws<InvalidOperationException>(() => (team with { Observation = new(80, 0, 360) }).Validate());
        Assert.Throws<InvalidOperationException>(() => (team with { Observation = new(80, 120, 200) }).Validate());
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(90, false)]
    public void AStillTeamIsFoundOnlyFromCloseBy(float distance, bool found)
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        land.Add(UnitIds.RifleSquad, new(400, 0, 400 + distance), Red);
        land.Run(Quiet + 5);
        Assert.Equal(found, land.Knowledge.IsEntityCurrentlyIdentified(RedSide, team));
    }

    [Fact]
    public void MovingAndFiringGiveTheTeamAwayUntilItIsQuietAgain()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        land.Add(UnitIds.RifleSquad, new(400, 0, 490), Red);
        land.Run(Quiet + 5);
        Assert.False(Seen());

        land.Move(team, 3);
        land.Run(5);
        Assert.True(Seen());
        land.Move(team, 0);
        land.Run(Concealment.QuietTicks - 10);
        Assert.True(Seen());
        land.Run(15);
        Assert.False(Seen());

        WeaponState weapon = land.Entities.GetComponent<WeaponState>(team);
        land.Entities.SetComponent(team, weapon with { NextFireTick = new(land.Now.Value + 7) });
        land.Run(3);
        Assert.True(Seen());
        land.Run(Quiet + 10);
        Assert.False(Seen());

        bool Seen() => land.Knowledge.IsEntityCurrentlyIdentified(RedSide, team);
    }

    [Theory]
    [InlineData(0, 340, true)]
    [InlineData(55, 340, true)]
    [InlineData(65, 340, false)]
    [InlineData(180, 340, false)]
    [InlineData(180, 210, true)]
    [InlineData(0, 380, false)]
    public void ThePostSeesFartherOnlyAhead(float degrees, float distance, bool seen)
    {
        var land = new Land();
        land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        float angle = degrees * MathF.PI / 180;
        Vector3 place = new(400 + MathF.Sin(angle) * distance, 0, 400 + MathF.Cos(angle) * distance);
        EntityId enemy = land.Add(UnitIds.RifleSquad, place, Red);
        land.Run(Ready - 5);
        Assert.Equal(distance < 220, Seen());
        land.Run(12);
        Assert.Equal(seen, Seen());
        Assert.Equal(seen, land.Knowledge.GetTerrainState(BlueSide, land.Knowledge.WorldToCell(place)) == IntelligenceState.Visible);

        bool Seen() => land.Knowledge.IsEntityCurrentlyIdentified(BlueSide, enemy);
    }

    [Fact]
    public void WhoeverTurnsOrMovesLosesThePostAtOnce()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        EntityId ahead = land.Add(UnitIds.RifleSquad, new(400, 0, 700), Red), beside = land.Add(UnitIds.RifleSquad, new(700, 0, 400), Red);
        land.Run(Ready + 5);
        Assert.Equal((true, false), (Seen(ahead), Seen(beside)));
        land.Turn(team, MathF.PI / 2);
        land.Run(5);
        Assert.Equal((false, false), (Seen(ahead), Seen(beside)));
        land.Run(Ready);
        Assert.Equal((false, true), (Seen(ahead), Seen(beside)));
        land.Move(team, 3);
        land.Run(5);
        Assert.False(Seen(beside));

        bool Seen(EntityId enemy) => land.Knowledge.IsEntityCurrentlyIdentified(BlueSide, enemy);
    }

    [Fact]
    public void AMarkEndsInTheTickInWhichTheTeamLosesSight()
    {
        var land = new Land(new TacticalAreaDefinition("wood", "Wood", new(new(500, 0, 460), new(560, 10, 500)), 1, true));
        EntityId team = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        // A friend beside the enemy still sees it afterwards.
        land.Add(UnitIds.RifleSquad, new(400, 0, 560), Blue);
        EntityId enemy = land.Add(UnitIds.CargoTruck, new(400, 0, 540), Red);
        land.Run(15);
        Assert.Equal(enemy, land.Entities.GetComponent<TargetMarker>(team).Target);
        TargetMark mark = Assert.Single(land.Knowledge.Marks);
        Assert.Equal((BlueSide, enemy), (mark.Faction, mark.Target));

        // Behind the wood.
        land.Entities.SetComponent(enemy, land.Entities.GetComponent<WorldTransform>(enemy) with { Position = new(560, 0, 540) });
        land.Run(1);
        Assert.Empty(land.Knowledge.Marks);
        Assert.False(land.Entities.GetComponent<TargetMarker>(team).Target.IsValid);
    }

    [Fact]
    public void TheTeamMarksWhatIsWorthMostAndTwoTeamsTakeDifferentTargets()
    {
        var land = new Land();
        EntityId first = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue), second = land.Add(UnitIds.ReconTeam, new(410, 0, 400), Blue);
        land.Add(UnitIds.RifleSquad, new(400, 0, 500), Red);
        EntityId tank = land.Add(UnitIds.MainBattleTank, new(400, 0, 590), Red), gun = land.Add(UnitIds.MobileArtillery, new(420, 0, 590), Red);
        land.Run(25);
        EntityId[] marked = [land.Entities.GetComponent<TargetMarker>(first).Target, land.Entities.GetComponent<TargetMarker>(second).Target];
        Assert.Equal(new[] { tank, gun }.Order(), marked.Order());
        // Nobody marks for the other side.
        Assert.All(land.Knowledge.Marks, static mark => Assert.Equal(BlueSide, mark.Faction));
    }

    [Theory]
    [InlineData(21_001)]
    [InlineData(21_002)]
    public void AMarkHalvesTheScatterOfMortarsAndArtillery(uint weaponId)
    {
        ArtilleryWeaponDefinition weapon = DirectorateContent.CreateArtilleryWeaponCatalog().GetRequired(new(weaponId));
        var land = new Land();
        land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        EntityId enemy = land.Add(UnitIds.RifleSquad, new(400, 0, 560), Red);
        land.Run(5);
        Vector3 place = new(400, 0, 560);
        // The team sees the target from the first tick on, so only the mark makes the difference.
        land.Entities.DestroyEntity(enemy);
        land.Run(1);
        float seen = Scatter(BlueSide);
        land.Add(UnitIds.RifleSquad, place, Red);
        land.Run(15);
        Assert.Equal(weapon.ObservedDispersionRadiusMeters, seen);
        Assert.Equal(seen / 2, Scatter(BlueSide));
        Assert.Equal(weapon.DispersionRadiusMeters, ArtilleryFireMissionSystem.ScatterRadius(land.Knowledge, new(3), weapon, place));
        Assert.Equal(seen, ArtilleryFireMissionSystem.ScatterRadius(land.Knowledge, BlueSide, weapon, place + Vector3.UnitX * 50));

        float Scatter(FactionId side) => ArtilleryFireMissionSystem.ScatterRadius(land.Knowledge, side, weapon, place);
    }

    [Fact]
    public void OwnGunsDecideWhatTheTeamMarksAndTheirRoundsComeDownCloser()
    {
        using var field = new WeaponSetupTests.Field();
        EntityId team = field.Unit(UnitIds.ReconTeam, Blue, new(-60, 0, 60)), mortar = field.Unit(UnitIds.MortarTeam, Blue, new(-100, 0, 60));
        EntityId squad = field.Unit(UnitIds.RifleSquad, Red, new(80, 0, 60)), other = field.Unit(UnitIds.MortarTeam, Red, new(60, 0, 10));
        foreach (EntityId unit in (EntityId[])[team, squad]) field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        field.Aim(team, Vector3.UnitX);
        field.Aim(mortar, Vector3.UnitX);
        field.Run(70);
        Assert.Equal(other, field.Entities.GetComponent<TargetMarker>(team).Target);
        field.Order(new FireMissionCommand(Blue, [mortar], field.Position(squad), 6, field.Now));
        field.Run(15);
        Assert.Equal(squad, field.Entities.GetComponent<TargetMarker>(team).Target);

        ArtilleryWeaponDefinition weapon = DirectorateContent.CreateArtilleryWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.Mortar);
        Vector3 target = field.Position(squad);
        var misses = new Dictionary<EntityId, float>();
        for (int tick = 0; tick < 700 && misses.Count < 6 && field.Entities.IsAlive(squad); tick++)
        {
            field.Run(1);
            foreach (EntityId shell in field.Entities.Query<IndirectFireProjectileState>())
            {
                Vector3 miss = field.Entities.GetComponent<IndirectFireProjectileState>(shell).TargetPosition - target;
                misses[shell] = new Vector2(miss.X, miss.Z).Length();
            }
        }

        Assert.InRange(misses.Count, 3, 6);
        Assert.All(misses.Values, miss => Assert.InRange(miss, 0, weapon.ObservedDispersionRadiusMeters / 2 + .01f));
    }

    [Fact]
    public void TheTeamAnswersFireButDoesNotStartIt()
    {
        var land = new Land();
        EntityId team = land.Add(UnitIds.ReconTeam, new(400, 0, 400), Blue);
        Assert.Equal(FirePolicy.ReturnFire, land.Entities.GetComponent<FirePolicyState>(team).Policy);
        Assert.Equal(FirePolicy.FireAtWill, land.Entities.GetComponent<FirePolicyState>(land.Add(UnitIds.RifleSquad, new(400, 0, 500), Red)).Policy);
    }

    [Fact]
    public void AnObservationPostSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7691);
        MatchComposition basis = settings.Composition;
        EntityId team = default, target = default;
        MatchComposition composition = basis with { Key = "recon-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            team = factory.Create(content.Units[UnitIds.ReconTeam], place, Blue);
            target = factory.Create(content.Units[UnitIds.CargoTruck], place + new Vector3(0, 0, 60), Red);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(50, TestContext.Current.CancellationToken);
        Assert.False(original.Simulation.Entities.GetComponent<ObservationPost>(team).IsReady(original.Simulation.CurrentTick));
        Assert.Equal(target, original.Simulation.Entities.GetComponent<TargetMarker>(team).Target);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(60, TestContext.Current.CancellationToken);
            Assert.True(runtime.Simulation.Entities.GetComponent<ObservationPost>(team).IsReady(runtime.Simulation.CurrentTick));
            Assert.Equal(target, Assert.Single(runtime.Intelligence.Marks).Target);
            if (!ReferenceEquals(runtime, replayed)) ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }

        Assert.Single(ends);
    }

    /// <summary>Flat ground on which the test itself says who moves.</summary>
    private sealed class Land
    {
        private readonly UnitFactory _factory;

        internal Land(params TacticalAreaDefinition[] areas)
        {
            var ground = new Flat();
            var index = new SpatialGridIndex();
            var inventories = new InventoryStore();
            _factory = new UnitFactory(Entities, inventories, new CargoTransportSystem(new LogisticsNetwork(), inventories), ground);
            Simulation.RegisterSystem(new ReconnaissanceSystem());
            Simulation.RegisterSystem(new SpatialIndexSystem(new SpatialIndexSynchronizer(index)));
            Simulation.RegisterSystem(new BattlefieldIntelligenceSystem(Knowledge, index, visualOcclusion: new VisualOcclusionPolicy(ground, new TacticalAreaSet(areas))));
        }

        internal FactionIntelligenceStore Knowledge { get; } = new();
        internal SimulationCoordinator Simulation { get; } = new(ticksPerSecond: 20);
        internal EntityRegistry Entities => Simulation.Entities;
        internal SimulationTick Now => Simulation.CurrentTick;

        internal EntityId Add(UnitId id, Vector3 position, PlayerId side) => _factory.Create(Units[id], position, side);

        internal void Run(int ticks)
        {
            for (int tick = 0; tick < ticks; tick++) Simulation.AdvanceOneTick();
        }

        internal void Move(EntityId unit, float speed) =>
            Entities.SetComponent(unit, Entities.GetComponent<GroundMovementState>(unit) with { Velocity = Vector3.UnitX * speed });

        internal void Turn(EntityId unit, float heading) =>
            Entities.SetComponent(unit, Entities.GetComponent<GroundMovementState>(unit) with { HeadingRadians = heading });

        private sealed class Flat : ITerrainQuery
        {
            public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(1000, 400, 1000));
            public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
            public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
        }
    }
}
