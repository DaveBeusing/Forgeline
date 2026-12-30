using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class MortarTeamTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly FactionId BlueSide = new(1);
    private static readonly ArtilleryWeaponDefinition Mortar = DirectorateContent.CreateArtilleryWeaponCatalog().GetRequired(DirectorateContent.WeaponIds.Mortar);
    private static readonly Vector3 Post = new(-100, 0, 60);

    [Fact]
    public void TheDefinitionFollowsTheRulesOfArtilleryAndCrewWeapons()
    {
        UnitDefinition team = DirectorateContent.CreateUnitCatalog()[UnitIds.MortarTeam];
        team.Validate();
        Assert.Equal((24, 60f, 350f), (team.AmmunitionCapacity / Mortar.AmmunitionPerShot, Mortar.MinimumRangeMeters, Mortar.MaximumRangeMeters));
        Assert.False(team.HasDirectWeapon);
        Assert.Throws<InvalidOperationException>(() => (team with { ArtilleryWeaponId = default }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => Weapon(scatter: 4, observed: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => Weapon(entrenched: 0));
        // Without own values nothing changes for a weapon.
        Assert.Equal((4f, null, 1d), (Weapon(4).ObservedDispersionRadiusMeters, Weapon(4).Suppression, Weapon(4).EntrenchedDamageMultiplier));

        static ArtilleryWeaponDefinition Weapon(float scatter = 4, float? observed = null, double entrenched = 1) => new(new(9), 10, 20, 1, 0, 1, new(1), 5, .2, 10, 10,
            scatter, observedDispersionRadiusMeters: observed, entrenchedDamageMultiplier: entrenched);
    }

    [Theory]
    [InlineData(40, false)]
    [InlineData(62, true)]
    [InlineData(200, true)]
    public void TheCrewSetsUpTurnsAndFiresOnlyWithinItsRange(float distance, bool fires)
    {
        using var field = new Range(Post + Vector3.UnitX * distance, facesTarget: false);
        field.Field.Run(70);
        Assert.Equal(WeaponSetupStatus.Ready, field.Field.Setup(field.Team).Status);
        field.Fire(rounds: 1);
        field.Field.Run(50);
        // It points the wrong way and has to set up again first.
        Assert.Equal((0, fires ? WeaponSetupStatus.SettingUp : WeaponSetupStatus.Ready), (field.Mission.RoundsFired, field.Field.Setup(field.Team).Status));
        field.Field.Run(30);
        Assert.Equal((fires ? 1 : 0, fires ? FireMissionStatus.Complete : FireMissionStatus.Cancelled), (field.Mission.RoundsFired, field.Mission.Status));
        Assert.Equal(fires ? 46 : 48, field.Ammunition);
    }

    [Fact]
    public void AMissionStopsTheCrewAndANewMoveEndsTheMission()
    {
        using var field = new Range(new(80, 0, 60));
        field.Field.Order(new MoveEntitiesCommand(Blue, [field.Team], field.Field.Ground(Post + new Vector3(0, 0, 40)), field.Field.Now));
        field.Field.Run(20);
        field.Fire(rounds: 24);
        field.Field.Run(10);
        Vector3 stopped = field.Field.Position(field.Team);
        field.Until(() => field.Mission.RoundsFired == 1);
        Assert.True(Vector3.Distance(stopped, field.Field.Position(field.Team)) < 3);
        field.Field.Order(new MoveEntitiesCommand(Blue, [field.Team], field.Field.Ground(Post), field.Field.Now));
        field.Field.Run(10);
        Assert.Equal(FireMissionStatus.Cancelled, field.Mission.Status);
        field.Field.Run(300);
        Assert.Equal((1, 46d), (field.Mission.RoundsFired, field.Ammunition));
    }

    [Fact]
    public void ScatterIsTheSameForTheSameSeedAndSmallerWhileSomebodySeesTheTarget()
    {
        Vector3[] first = Impacts(watch: true), again = Impacts(watch: true), blind = Impacts(watch: false);
        Assert.Equal(first, again);
        Assert.True(first.Max(Miss) <= Mortar.ObservedDispersionRadiusMeters + .01f);
        Assert.InRange(blind.Max(Miss), Mortar.ObservedDispersionRadiusMeters, Mortar.DispersionRadiusMeters + .01f);

        static float Miss(Vector3 miss) => new Vector2(miss.X, miss.Z).Length();

        static Vector3[] Impacts(bool watch)
        {
            using var field = new Range(new(140, 0, 60));
            var found = new List<Vector3>();
            if (watch) field.Fire(rounds: 12);
            else
            {
                // The squad was seen once. The scout is gone before the first round.
                field.Fire(rounds: 12, contact: true);
                field.Field.Run(2);
                field.Entities.DestroyEntity(field.Scout);
            }
            Vector3 target = field.Field.Position(field.Squad);
            var seen = new HashSet<EntityId>();
            for (int tick = 0; tick < 1400 && found.Count < 12; tick++)
            {
                field.Field.Run(1);
                foreach (EntityId shell in field.Entities.Query<IndirectFireProjectileState>())
                    if (seen.Add(shell)) found.Add(field.Entities.GetComponent<IndirectFireProjectileState>(shell).TargetPosition - target);
            }
            Assert.Equal(12, found.Count);
            return [.. found];
        }
    }

    [Fact]
    public void AMortarPinsASquadInATrenchButRarelyDestroysItAlone()
    {
        int destroyed = 0, late = 0;
        double open = 0, trench = 0;
        for (int seed = 0; seed < 50; seed++)
        {
            (bool pinned, double left) = Shell(seed, inTrench: true);
            if (!pinned) late++;
            if (left <= 0) destroyed++;
            trench += left / 50;
            open += Shell(seed, inTrench: false).Left / 50;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"never pinned {late}, destroyed {destroyed} of 50, health left {trench:P0} in the trench and {open:P0} in the open");
        Assert.True(late == 0 && destroyed <= 3 && open < trench - .3, $"never pinned {late}, destroyed {destroyed} of 50, health left {trench:P0} in the trench and {open:P0} in the open");

        // All 24 rounds on a squad that somebody sees.
        static (bool Pinned, double Left) Shell(int seed, bool inTrench)
        {
            using var field = new Range(new(80, 0, 60), inTrench);
            field.Field.Run(seed);
            field.Fire(rounds: 24);
            bool pinned = false;
            for (int tick = 0; tick < 2700 && field.Entities.IsAlive(field.Squad) && field.Mission.RoundsFired < 24; tick++)
            {
                field.Field.Run(1);
                pinned |= field.Entities.TryGetComponent(field.Squad, out SuppressionState state) && state.Level == SuppressionLevel.Pinned && field.Mission.RoundsFired <= 3;
            }
            if (field.Entities.IsAlive(field.Squad)) field.Field.Run(80);
            return (pinned, field.Field.Health(field.Squad) / field.Field.FullHealth(field.Squad));
        }
    }

    [Fact]
    public void OneBurstSuppressesOnceHoweverManySquadsItHurtsAndNeverTheOwnSide()
    {
        using var field = new Range(new(80, 0, 60));
        EntityId beside = field.Field.Unit(UnitIds.RifleSquad, Red, new(83, 0, 60)), own = field.Field.Unit(UnitIds.RifleSquad, Blue, new(80, 0, 64));
        foreach (EntityId unit in (EntityId[])[beside, own]) field.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
        field.Fire(rounds: 1);
        field.Until(() => field.Entities.GetComponent<SuppressionState>(beside).Value > 0);
        // Being hurt counts too, so no exact value, but never more than one burst and the damage.
        double alone = field.Entities.GetComponent<SuppressionState>(beside).Value;
        Assert.InRange(alone, .3, 1);
        SuppressionState friend = field.Entities.GetComponent<SuppressionState>(own);
        Assert.True(friend.Value <= 3 * (1 - field.Field.Health(own) / field.Field.FullHealth(own)) + 1e-6);
    }

    [Fact]
    public void SmokeRoundsLeaveCloudsWithinTheCommonLimitAndHurtNobody()
    {
        using var field = new Range(new(80, 0, 60));
        for (int i = 0; i < SmokeScreenSet.MaximumClouds; i++)
        {
            EntityId cloud = field.Entities.CreateEntity();
            field.Entities.AddComponent(cloud, new SmokeCloud(field.Field.Ground(new(-160, 0, -90 + i % 10)), 8, field.Field.Now, new(field.Field.Now.Value + 700 + (ulong)i)));
        }
        field.Fire(rounds: 3, smoke: true);
        field.Until(() => field.Mission.Status == FireMissionStatus.Complete);
        field.Field.Run(80);
        Assert.Equal(SmokeScreenSet.MaximumClouds, field.Entities.GetComponentCount<SmokeCloud>());
        int near = 0;
        foreach (EntityId cloud in field.Entities.Query<SmokeCloud>())
            if (Vector3.Distance(field.Entities.GetComponent<SmokeCloud>(cloud).Center, field.Field.Position(field.Squad)) < 20) near++;
        Assert.Equal(3, near);
        Assert.Equal(field.Field.FullHealth(field.Squad), field.Field.Health(field.Squad));
        Assert.Equal(0, field.Entities.GetComponent<SuppressionState>(field.Squad).Value);
    }

    [Fact]
    public void NobodyFiresAtAPlaceThatTheSideDoesNotKnow()
    {
        using var field = new Range(new(140, 0, 60), scout: false);
        field.Field.Run(70);
        Assert.NotEqual(IntelligenceState.Visible, field.Field.Match.Intelligence.GetTerrainState(BlueSide, field.Field.Match.Intelligence.WorldToCell(field.Field.Position(field.Squad))));
        field.Fire(rounds: 3);
        field.Field.Run(200);
        Assert.Equal((FireMissionStatus.Cancelled, 0, 48d), (field.Mission.Status, field.Mission.RoundsFired, field.Ammunition));
    }

    [Fact]
    public void AMissionSurvivesSaveAndReplay()
    {
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 7566);
        MatchComposition basis = settings.Composition;
        EntityId team = default, scout = default;
        MatchComposition composition = basis with { Key = "mortar-persistence", CreateStartingBase = (entities, inventories, factory, terrain, start, content, stock) =>
        {
            var result = basis.CreateStartingBase(entities, inventories, factory, terrain, start, content, stock);
            if (start.Player != Blue) return result;
            Vector3 place = entities.GetComponent<WorldTransform>(result.StartingUnits[0]).Position + new Vector3(0, 0, 14);
            team = factory.Create(content.Units[UnitIds.MortarTeam], place, Blue);
            scout = factory.Create(content.Units[UnitIds.ScoutVehicle], place + new Vector3(0, 0, 60), Blue);
            return result;
        } };
        using var original = MatchRuntime.Create(settings with { Composition = composition, Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var gateway = new PlayerCommandGateway(original.Simulation, original.Services.BuildingCommands, original.BattlefieldRuntime.MatchStateEntity, 8,
            intelligence: original.Intelligence, weapons: original.Services.Weapons, artilleryWeapons: original.Services.ArtilleryWeapons);
        original.Simulation.RegisterTickObserver(gateway);
        original.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        Vector3 target = original.Simulation.Entities.GetComponent<WorldTransform>(scout).Position + new Vector3(0, 0, 40);
        Assert.True(gateway.SubmitFireMission(Blue, [team], target, 6, original.Simulation.CurrentTick).Accepted);
        original.Simulation.RunTicks(220, TestContext.Current.CancellationToken);
        Assert.Equal(2, original.Simulation.Entities.GetComponent<FireMissionState>(team).RoundsFired);
        MatchComposition Resolve(string key) => key == composition.Key ? composition : throw new InvalidOperationException(key);
        MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(original)));
        using var restored = MatchPersistenceService.Restore(save, Resolve);
        using var replayed = MatchPersistenceService.PlayReplay(MatchPersistenceService.CaptureReplay(original), Resolve);
        var ends = new HashSet<string>();
        foreach (MatchRuntime runtime in (MatchRuntime[])[original, restored, replayed])
        {
            Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
            runtime.Simulation.RunTicks(420, TestContext.Current.CancellationToken);
            Assert.Equal(FireMissionStatus.Complete, runtime.Simulation.Entities.GetComponent<FireMissionState>(team).Status);
            if (!ReferenceEquals(runtime, replayed)) ends.Add(MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
        }
        Assert.Single(ends);
    }

    /// <summary>A team, a squad that only stands there and a scout that sees it from the side.</summary>
    private sealed class Range : IDisposable
    {
        internal Range(Vector3 place, bool inTrench = false, bool scout = true, bool facesTarget = true)
        {
            Field = new();
            Team = Field.Unit(UnitIds.MortarTeam, Blue, Post);
            Field.Aim(Team, facesTarget ? Vector3.UnitX : -Vector3.UnitX);
            Squad = Field.Unit(UnitIds.RifleSquad, Red, place);
            Entities.SetComponent(Squad, new FirePolicyState(FirePolicy.HoldFire));
            if (scout)
            {
                Scout = Field.Unit(UnitIds.ScoutVehicle, Blue, place + new Vector3(-20, 0, 35));
                Entities.SetComponent(Scout, new FirePolicyState(FirePolicy.HoldFire));
            }
            if (inTrench)
            {
                EntityId trench = Entities.CreateEntity();
                Entities.AddComponent(trench, new Fortification(FortificationKind.Trench));
                Entities.AddComponent(trench, new WorldTransform(Field.Ground(place), Quaternion.Identity, Vector3.One));
                Entities.AddComponent(trench, new SpatialPresence(new(4, 1, 1.5f), default));
                Entities.AddComponent(trench, new CompletedBuilding(BuildingIds.Trench, Red, default));
            }
            Field.Run(2);
        }

        internal WeaponSetupTests.Field Field { get; }
        internal EntityRegistry Entities => Field.Entities;
        internal EntityId Team { get; }
        internal EntityId Squad { get; }
        internal EntityId Scout { get; }
        internal FireMissionState Mission => Entities.TryGetComponent(Team, out FireMissionState mission) ? mission : default;
        internal double Ammunition => Field.Match.Inventories.GetAvailableQuantity(Entities.GetComponent<AmmunitionState>(Team).InventoryId, ResourceIds.Ammunition);

        internal void Fire(int rounds, bool smoke = false, bool contact = false)
        {
            if (contact)
            {
                IntelligenceContact known = Field.Match.Intelligence.Capture(BlueSide).Contacts.Single(item => Vector3.Distance(item.LastKnownPosition, Field.Position(Squad)) < 3);
                Field.Order(new FireMissionCommand(Blue, [Team], known.ContactKey, rounds, Field.Now));
            }
            else Field.Order(new FireMissionCommand(Blue, [Team], Field.Position(Squad), rounds, Field.Now) { Smoke = smoke });
        }

        internal void Until(Func<bool> done, int ticks = 800)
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
