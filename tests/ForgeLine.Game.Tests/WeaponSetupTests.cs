using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class WeaponSetupTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly UnitDefinition Team = DirectorateContent.CreateUnitCatalog()[UnitIds.MachineGunTeam];

    [Fact]
    public void TheDefinitionNeedsAWeaponAndASensibleSetup()
    {
        Team.Validate();
        Assert.Equal((60, 90f), (Team.Setup!.Value.Ticks, Team.Setup.Value.ArcDegrees));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeaponSetup(0, 90));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeaponSetup(60, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeaponSetup(60, 361));
        Assert.Throws<InvalidOperationException>(() => (Team with { WeaponId = default }).Validate());
        Assert.Throws<InvalidOperationException>(() => (Team with { Setup = default(WeaponSetup) }).Validate());
    }

    [Fact]
    public void ACrewSetsUpWhereItStandsAndPacksUpWhenItMoves()
    {
        using var field = new Field();
        EntityId team = field.Unit(UnitIds.MachineGunTeam, Blue, new(-60, 0, 60));
        field.Run(1);
        Assert.Equal(WeaponSetupStatus.SettingUp, field.Setup(team).Status);
        field.Run(59);
        Assert.Equal(WeaponSetupStatus.SettingUp, field.Setup(team).Status);
        field.Run(1);
        Assert.Equal(WeaponSetupStatus.Ready, field.Setup(team).Status);
        field.Order(new MoveEntitiesCommand(Blue, [team], field.Ground(new(-20, 0, 60)), field.Now));
        field.Run(10);
        Assert.Equal(WeaponSetupStatus.Packed, field.Setup(team).Status);
        for (int tick = 0; tick < 400 && field.Setup(team).Status != WeaponSetupStatus.Ready; tick++) field.Run(1);
        Assert.Equal(WeaponSetupStatus.Ready, field.Setup(team).Status);
        Assert.True(Vector3.Distance(field.Position(team), field.Ground(new(-20, 0, 60))) < 5);
    }

    [Fact]
    public void NobodyFiresBeforeTheWeaponIsReadyOrOutsideItsArc()
    {
        using var field = new Field();
        EntityId team = field.Unit(UnitIds.MachineGunTeam, Blue, new(-60, 0, 60));
        EntityId ahead = field.Unit(UnitIds.RifleSquad, Red, new(60, 0, 60)), aside = field.Unit(UnitIds.RifleSquad, Red, new(-60, 0, -60));
        foreach (EntityId enemy in (EntityId[])[ahead, aside]) field.Entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        field.Aim(team, Vector3.UnitX);
        double full = field.Health(ahead);
        field.Run(50);
        Assert.Equal(full, field.Health(ahead));
        Assert.Equal(FireObstacle.NotSetUp, field.Obstacle(team, ahead));
        field.Run(60);
        Assert.True(field.Health(ahead) < full);
        // The squad at the side stands closer and is never shot at.
        Assert.Equal(field.FullHealth(aside), field.Health(aside));
        Assert.Equal(FireObstacle.OutsideArc, field.Obstacle(team, aside));
        Assert.True(Vector3.Dot(Vector3.UnitX, field.Setup(team).Direction) > .999f);
    }

    [Fact]
    public void AnOrderTurnsTheWeaponWhichTakesAsLongAsSettingItUp()
    {
        using var field = new Field();
        EntityId team = field.Unit(UnitIds.MachineGunTeam, Blue, new(-60, 0, 60)), aside = field.Unit(UnitIds.RifleSquad, Red, new(-60, 0, -40));
        field.Entities.SetComponent(aside, new FirePolicyState(FirePolicy.HoldFire));
        field.Aim(team, Vector3.UnitX);
        field.Run(70);
        field.Order(new AttackCommand(Blue, [team], aside, field.Now));
        field.Run(5);
        Assert.Equal(WeaponSetupStatus.SettingUp, field.Setup(team).Status);
        Assert.True(Vector3.Dot(field.Setup(team).Direction, -Vector3.UnitZ) > .99f);
        double full = field.Health(aside);
        field.Run(50);
        Assert.Equal(full, field.Health(aside));
        field.Run(60);
        Assert.True(field.Health(aside) < full);
    }

    [Fact]
    public void ACrewUnderFireFromTheSideTurnsByItself()
    {
        using var field = new Field();
        EntityId team = field.Unit(UnitIds.MachineGunTeam, Blue, new(-60, 0, 60));
        field.Aim(team, Vector3.UnitX);
        field.Run(70);
        SimulationTick now = field.Match.Simulation.CurrentTick;
        field.Entities.SetComponent(team, new SuppressionState(.05, SuppressionLevel.Normal, now, now) { FireDirection = Vector3.UnitZ });
        field.Run(2);
        Assert.Equal(WeaponSetupStatus.SettingUp, field.Setup(team).Status);
        Assert.True(Vector3.Dot(field.Setup(team).Direction, -Vector3.UnitZ) > .99f);
    }

    [Fact]
    public void ATeamInCoverPinsAnAdvancingSquadBeforeItIsClose()
    {
        using var field = new Field();
        for (int seed = 0; seed < 50; seed++)
        {
            float closest = field.Advance(seed);
            Assert.True(closest > 60, $"Seed {seed}: the squad came as close as {closest:0} m before it was pinned.");
        }
    }

    [Fact]
    public void ATeamLosesAgainstASquadFromOutsideItsArc()
    {
        using var field = new Field();
        for (int seed = 0; seed < 50; seed++)
        {
            (double team, double squad) = field.Flank(seed);
            Assert.True(team <= 0 && squad > 0, $"Seed {seed}: the team has {team:P0} left, the squad {squad:P0}.");
        }
    }

    [Fact]
    public void TheSetupSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7564);
        MatchComposition basis = settings.Composition;
        EntityId team = default;
        MatchComposition composition = basis with { Key = "weapon-setup-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player == Blue)
                team = factory.Create(content.Units[UnitIds.MachineGunTeam], entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14), Blue);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        original.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        WeaponSetupState half = original.Simulation.Entities.GetComponent<WeaponSetupState>(team);
        Assert.Equal(WeaponSetupStatus.SettingUp, half.Status);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(half, runtime.Simulation.Entities.GetComponent<WeaponSetupState>(team));
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(45, TestContext.Current.CancellationToken);
            Assert.Equal(WeaponSetupStatus.Ready, runtime.Simulation.Entities.GetComponent<WeaponSetupState>(team).Status);
        }
    }

    internal sealed class Field : IDisposable
    {
        private (CoverSpot, Vector3)[]? _corners;
        private readonly SolidObstacleTests.Town _town = new("apartment_brick", 3000);

        internal MatchRuntime Match => _town.Match;
        internal EntityRegistry Entities => _town.Entities;
        internal SimulationTick Now => Match.Simulation.CurrentTick;
        internal WeaponSetupState Setup(EntityId unit) => Entities.GetComponent<WeaponSetupState>(unit);
        internal Vector3 Position(EntityId unit) => _town.Position(unit);
        internal Vector3 Ground(Vector3 offset) => _town.Ground(offset);
        internal double Health(EntityId unit) => _town.Health(unit);
        internal double FullHealth(EntityId unit) => _town.FullHealth(unit);
        internal void Run(int ticks) => _town.Run(ticks);
        internal void Order(ISimulationCommand command) => Match.Simulation.SubmitCommand(command, Now.Next());
        internal FireObstacle Obstacle(EntityId unit, EntityId target) => Match.Services.FireObstacles.Find(Entities, Now, unit, target).Obstacle;
        public void Dispose() => _town.Dispose();

        internal EntityId Unit(UnitId kind, PlayerId owner, Vector3 offset)
        {
            EntityId unit = _town.Unit(kind, owner, offset);
            // Nobody leaves the fight to fetch supplies.
            if (Entities.HasComponent<AutomaticResupplyPolicy>(unit)) Entities.RemoveComponent<AutomaticResupplyPolicy>(unit);
            return unit;
        }

        internal void Aim(EntityId unit, Vector3 direction) =>
            Entities.SetComponent(unit, Entities.GetComponent<GroundMovementState>(unit) with { HeadingRadians = MathF.Atan2(direction.X, direction.Z) });

        /// <summary>Places in cover beside the house and the ways on which nothing hides an attacker.</summary>
        private (CoverSpot Spot, Vector3 Ahead)[] Corners()
        {
            if (_corners is not null) return _corners;
            var sight = new TerrainLineOfFirePolicy(Match.Terrain, solid: Match.Services.Obstacles);
            var found = new List<(CoverSpot, Vector3)>();
            foreach (CoverSpot spot in _town.Around(static spot => spot.IsHeavy))
                for (int degrees = -40; degrees <= 40; degrees += 5)
                {
                    float angle = MathF.Atan2(spot.Facing.X, spot.Facing.Y) + degrees * MathF.PI / 180;
                    Vector3 ahead = new(MathF.Sin(angle), 0, MathF.Cos(angle));
                    Vector3 centre = (spot.Position - Ground(Vector3.Zero)) with { Y = 0 };
                    if (MathF.Abs(centre.X + ahead.X * 145) > 170 || MathF.Abs(centre.Z + ahead.Z * 145) > 100) continue;
                    if (Enumerable.Range(1, 14).All(step => Enumerable.Range(-1, 3).All(side => sight.HasLineOfFire(spot.Position + Vector3.UnitY * 1.2f,
                        Ground(centre + ahead * (step * 10) + new Vector3(-ahead.Z, 0, ahead.X) * (side * step * .5f)) + Vector3.UnitY * 1.2f)))) found.Add((spot, ahead));
                }
            Assert.NotEmpty(found);
            return _corners = [.. found];
        }

        /// <summary>A squad attacks a ready team in cover over open ground. Returns how close it is when it is first pinned.</summary>
        internal float Advance(int seed)
        {
            var random = new SimulationRandom((ulong)seed * 7919 + 17);
            (CoverSpot spot, Vector3 ahead) = Corners()[seed % Corners().Length];
            Vector3 centre = spot.Position - Ground(Vector3.Zero);
            EntityId team = Unit(UnitIds.MachineGunTeam, Red, centre);
            Aim(team, ahead);
            Run(70);
            EntityId squad = Unit(UnitIds.RifleSquad, Blue, centre with { Y = 0 } + ahead * 140 + new Vector3(-ahead.Z, 0, ahead.X) * ((Next() - .5f) * 10));
            Order(new AttackCommand(Blue, [squad], team, Now));
            Order(new AttackMoveCommand(Blue, [squad], Ground(centre), Now));
            float closest = float.MaxValue;
            for (int tick = 0; tick < 1200; tick += 2)
            {
                Run(2);
                if (!Entities.IsAlive(squad) || !Entities.IsAlive(team)) break;
                closest = MathF.Min(closest, Vector3.Distance(Position(squad), Position(team)));
                if (Entities.GetComponent<SuppressionState>(squad).Level == SuppressionLevel.Pinned) break;
            }
            if (!Entities.IsAlive(team)) closest = 0;
            Remove(team, squad);
            return closest;

            float Next() => random.NextUInt32() / (float)uint.MaxValue;
        }

        /// <summary>A squad attacks a ready team from the side or from behind. Returns the shares of health left.</summary>
        internal (double Team, double Squad) Flank(int seed)
        {
            var random = new SimulationRandom((ulong)seed * 7919 + 17);
            EntityId team = Unit(UnitIds.MachineGunTeam, Red, new((Next() - .5f) * 40, 0, 60));
            Aim(team, Vector3.UnitX);
            Run(70);
            float angle = MathF.PI * (.55f + Next() * .45f);
            Vector3 way = new(MathF.Cos(angle), 0, MathF.Sin(angle) * .3f);
            Vector3 place = Position(team) - Ground(Vector3.Zero) + way * 90;
            EntityId squad = Unit(UnitIds.RifleSquad, Blue, place with { Y = 0 });
            Order(new AttackMoveCommand(Blue, [squad], Position(team), Now));
            for (int tick = 0; tick < 2400 && Entities.IsAlive(team) && Entities.IsAlive(squad) && Health(team) > 0 && Health(squad) > 0; tick += 5) Run(5);
            (double, double) left = (Share(team), Share(squad));
            Remove(team, squad);
            return left;

            double Share(EntityId unit) => Entities.IsAlive(unit) ? Health(unit) / FullHealth(unit) : 0;
            float Next() => random.NextUInt32() / (float)uint.MaxValue;
        }

        internal void Remove(params EntityId[] units)
        {
            foreach (EntityId unit in units) if (Entities.IsAlive(unit)) Entities.DestroyEntity(unit);
            Run(3);
        }
    }
}
