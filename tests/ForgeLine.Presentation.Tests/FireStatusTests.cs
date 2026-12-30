using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class FireStatusTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void EveryReasonHasATextInBothLanguagesThatFitsAtDoubleSize()
    {
        var seen = new HashSet<string>();
        foreach (string language in (string[])["en", "de"])
            In(language, () =>
            {
                foreach (FireObstacle obstacle in Enum.GetValues<FireObstacle>())
                {
                    if (obstacle == FireObstacle.None) { Assert.Equal("", FireObstacleText.Get(default, 3, 8)); continue; }
                    string single = FireObstacleText.Get(new(obstacle, 1234)), group = FireObstacleText.Get(new(obstacle, 1234), 88, 188);
                    Assert.True(seen.Add(single), single);
                    Assert.DoesNotContain(obstacle.ToString(), single, StringComparison.Ordinal);
                    Assert.DoesNotContain("{", group, StringComparison.Ordinal);
                    foreach (float scale in (float[])[1, 2])
                        Assert.True(UiFontMetrics.Default.Measure(group, 13 * scale) * 1.1f <= SelectedUnitOrderStatusSurface.ReasonWidth * scale, group);
                    Assert.Equal(1, FireObstacleText.Symbol(obstacle).Length);
                }
            });
    }

    [Fact]
    public void TheTextNamesTheUnitsTheReasonAndWhatHelps()
    {
        In("en", () =>
        {
            Assert.Equal("OUT OF RANGE / MOVE 40 M CLOSER", FireObstacleText.Get(new(FireObstacle.OutOfRange, 37)));
            Assert.Equal("OUT OF RANGE / IS MOVING CLOSER", FireObstacleText.Get(new(FireObstacle.OutOfRange, 37), closing: true));
            Assert.StartsWith("3 OF 8: NO LINE OF FIRE", FireObstacleText.Get(new(FireObstacle.NoLineOfFire), 3, 8), StringComparison.Ordinal);
        });
        In("de", () => Assert.StartsWith("3 VON 8: KEINE SCHUSSLINIE", FireObstacleText.Get(new(FireObstacle.NoLineOfFire), 3, 8), StringComparison.Ordinal));
    }

    [Fact]
    public void ATankOrderedToFireThroughAHouseSaysSoWithinASecond() => In("en", () =>
    {
        using var scene = new Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0));
        EntityId enemy = scene.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 0));
        scene.Interaction.SetSelection([tank]);

        // Before the enemy is identified the texts say only that.
        scene.Attack(tank, enemy);
        for (int tick = 0; tick < 20; tick++)
        {
            FireStatusSnapshot status = scene.Next().FireStatus!;
            Assert.True(status.Summary.Length == 0 || status.Summary.StartsWith("TARGET NOT IDENTIFIED", StringComparison.Ordinal), status.Summary);
            Assert.Equal("", status.Hover);
        }
        EntityId scout = scene.Unit(UnitIds.ScoutVehicle, Blue, new(45, 0, -40));
        scene.Match.Simulation.Entities.SetComponent(scout, new FirePolicyState(FirePolicy.HoldFire));
        for (int tick = 0; tick < 3; tick++) scene.Next();

        scene.Attack(tank, enemy);
        int second = (int)Math.Ceiling(1 / scene.Match.Simulation.Clock.TickDuration.TotalSeconds), shown = 0;
        PresentationSnapshot last = scene.Next();
        for (int tick = 1; tick <= second; tick++)
        {
            last = scene.Next();
            if (shown == 0 && last.FireStatus!.Summary.StartsWith("NO LINE OF FIRE", StringComparison.Ordinal)) shown = tick;
        }
        Assert.InRange(shown, 1, second);
        Assert.Equal(FireObstacle.NoLineOfFire, last.FireStatus!.Find(tank));
    });

    [Fact]
    public void ThePointerTellsBeforeTheClickHowManyCannotFire() => In("en", () =>
    {
        using var scene = new Scene();
        EntityId[] tanks = [scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0)), scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, -4)),
            scene.Unit(UnitIds.MainBattleTank, Blue, new(45, 0, -45))];
        EntityId enemy = scene.Unit(UnitIds.MainBattleTank, Red, new(45, 0, 0));
        foreach (EntityId tank in tanks) scene.Match.Simulation.Entities.AddComponent(tank, new StayInPlace(scene.Match.Simulation.CurrentTick));
        scene.Interaction.SetSelection(tanks);
        for (int tick = 0; tick < 5; tick++) scene.Next();
        scene.Interaction.SetHover(enemy, scene.Match.Simulation.SessionId);
        PresentationSnapshot first = scene.Next();
        Assert.Equal((enemy, "", 3), (first.FireStatus!.HoverTarget, first.FireStatus.Hover, first.FireStatus.Armed));
        for (int tick = 0; tick < 12; tick++) first = scene.Next();
        Assert.StartsWith("2 OF 3: NO LINE OF FIRE", first.FireStatus!.Hover, StringComparison.Ordinal);
    });

    [Fact]
    public void UnitsWithoutATargetOnlyNameWhatKeepsThemFromFiringAtAll() => In("en", () =>
    {
        using var scene = new Scene();
        EntityId tank = scene.Unit(UnitIds.MainBattleTank, Blue, new(-45, 0, 0));
        scene.Interaction.SetSelection([tank]);
        PresentationSnapshot last = scene.Next();
        for (int tick = 0; tick < 12; tick++) last = scene.Next();
        Assert.Equal("", last.FireStatus!.Summary);
        InventoryId stock = scene.Match.Simulation.Entities.GetComponent<AmmunitionState>(tank).InventoryId;
        Assert.True(scene.Match.Inventories.Remove(stock, ResourceIds.Ammunition, scene.Match.Inventories.GetAvailableQuantity(stock, ResourceIds.Ammunition)).Succeeded);
        Assert.Equal("", scene.Next().FireStatus!.Summary);
        for (int tick = 0; tick < 12; tick++) last = scene.Next();
        Assert.Equal("NO AMMUNITION / RESUPPLY", last.FireStatus!.Summary);
    });

    [Fact]
    public void TwoSoldiersAimTheirMissileAndSayWhyItMissed() => In("en", () =>
    {
        using var scene = new Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId team = scene.Unit(UnitIds.AntiTankTeam, Blue, new(-60, 0, -45)), tank = scene.Unit(UnitIds.MainBattleTank, Red, new(60, 0, -45));
        entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
        entities.AddComponent(tank, new KeepsSmoke());
        entities.SetComponent(scene.Unit(UnitIds.ScoutVehicle, Blue, new(45, 0, -65)), new FirePolicyState(FirePolicy.HoldFire));
        scene.Interaction.SetSelection([team]);
        PresentationSnapshot last = scene.Next();
        for (int tick = 0; tick < 5; tick++) scene.Next();
        scene.Attack(team, tank);
        for (int tick = 0; tick < 200 && !Flies(); tick++) last = scene.Next();
        Assert.True(Flies());
        bool Flies() { foreach (EntityId _ in entities.Query<GuidedMissile>()) return true; return false; }

        SquadSoldiers Crew() => last.Instances.ToArray().Single(instance => instance.Entity == team).MechanicalPose.Infantry.Soldiers!;
        for (int tick = 0; tick < 8; tick++) last = scene.Next();
        Assert.Equal([true, true, false, false], Enumerable.Range(0, SquadSoldiers.Count).Select(i => Crew()[i].IsPresent));
        Assert.Equal(InfantryAction.LauncherAim, Crew()[0].Pose.Action);
        Assert.Contains(last.Instances.ToArray(), static instance => instance.VfxFeature.Kind == VfxEffectKind.MissileTrail);
        Assert.DoesNotContain("MISSILE", last.FireStatus!.Summary, StringComparison.Ordinal);

        // Whoever walks away lets go of the missile.
        Vector3 back = entities.GetComponent<WorldTransform>(team).Position - Vector3.UnitX * 20;
        scene.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [team], back, scene.Match.Simulation.CurrentTick), scene.Match.Simulation.CurrentTick.Next());
        for (int tick = 0; tick < 4; tick++) last = scene.Next();
        Assert.Equal("MISSILE LOST / CREW MOVED", last.FireStatus!.Summary);
        for (int tick = 0; tick < 100; tick++) last = scene.Next();
        Assert.DoesNotContain("MISSILE", last.FireStatus!.Summary, StringComparison.Ordinal);
    });

    [Fact]
    public void AMortarStandsBeforeItsCrewAndThePlayerSeesItsScatter() => In("en", () =>
    {
        using var scene = new Scene();
        EntityRegistry entities = scene.Match.Simulation.Entities;
        EntityId team = scene.Unit(UnitIds.MortarTeam, Blue, new(-60, 0, -45));
        Vector3 place = entities.GetComponent<WorldTransform>(team).Position;
        Assert.False(GarrisonRules.CanEnter(entities, team));
        scene.Interaction.SetSelection([team]);
        PresentationSnapshot last = scene.Next();
        for (int tick = 0; tick < 70; tick++) last = scene.Next();
        SquadSoldiers crew = last.Instances.ToArray().Single(instance => instance.Entity == team).MechanicalPose.Infantry.Soldiers!;
        Assert.Equal([true, true, true, false], Enumerable.Range(0, SquadSoldiers.Count).Select(i => crew[i].IsPresent));
        Assert.Equal(InfantryAction.LauncherAim, crew[0].Pose.Action);
        Assert.NotEqual(InfantryAction.LauncherAim, crew[1].Pose.Action);

        // The arc reaches as far as the mortar does.
        Assert.Equal(350, Assert.Single(last.SelectedSight!.WeaponArcs).RangeMeters);
        Assert.Equal(6, FireMissionOverlay.ScatterMeters(last, place));
        Assert.Equal(12, FireMissionOverlay.ScatterMeters(last, place + new Vector3(330, 0, 0)));
        scene.Interaction.SetSelection([]);
        for (int tick = 0; tick < 3; tick++) last = scene.Next();
        Assert.Equal(0, FireMissionOverlay.ScatterMeters(last, place));
    });

    [Fact]
    public void EveryLossOfAMissileHasATextInBothLanguages()
    {
        var seen = new HashSet<string>();
        foreach (string language in (string[])["en", "de"])
            In(language, () =>
            {
                foreach (MissileLoss loss in Enum.GetValues<MissileLoss>())
                {
                    string text = FireObstacleText.Of(loss);
                    if (loss is MissileLoss.None or MissileLoss.ShooterGone) { Assert.Equal("", text); continue; }
                    Assert.True(seen.Add(text), text);
                    Assert.DoesNotContain(loss.ToString(), text, StringComparison.Ordinal);
                    foreach (float scale in (float[])[1, 2])
                        Assert.True(UiFontMetrics.Default.Measure(text, 13 * scale) * 1.1f <= SelectedUnitOrderStatusSurface.ReasonWidth * scale, text);
                }
            });
    }

    [Fact]
    public void ACrewLosesItsLoaderFirst()
    {
        for (uint seed = 0; seed < 500; seed++)
            foreach (int crew in (int[])[2, 3])
                for (int strength = 1; strength <= crew; strength++)
                {
                    bool[] stands = [.. Enumerable.Range(0, SquadSoldiers.Count).Select(i => SquadSoldiers.Stands(i, strength, SquadSoldiers.CrewSeed(seed, crew)))];
                    Assert.True(stands[0]);
                    Assert.Equal(strength, stands.Take(crew).Count(static present => present));
                }
    }

    private static void In(string language, Action test)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); test(); }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    /// <summary>One house on open ground with space for units on both sides.</summary>
    internal sealed class Scene : IDisposable
    {
        private readonly PresentationSnapshotBuffer _buffer;
        private readonly Vector3 _middle;

        internal Scene()
        {
            Match = WorldHoverExtractionTests.CreateScenario();
            _buffer = WorldHoverExtractionTests.Observe(Match, Interaction);
            var random = new Random(563);
            for (int attempt = 0; attempt < 20000; attempt++)
            {
                Vector3 place = Ground(new(random.Next(-1500, 1500), 0, random.Next(-1500, 1500)));
                if (float.IsNaN(place.Y) || Match.BattlefieldRuntime is null) continue;
                bool flat = true;
                for (int x = -70; flat && x <= 70; x += 14)
                    for (int z = -70; flat && z <= 70; z += 14) flat = MathF.Abs(Ground(place + new Vector3(x, 0, z)).Y - place.Y) < 1.2f;
                foreach (EntityId unit in Match.Simulation.Entities.Query<ControllableEntity>())
                    flat &= !Match.Simulation.Entities.TryGetComponent(unit, out WorldTransform at) || Vector3.Distance(at.Position, place) > 500;
                if (!flat) continue;
                _middle = place;
                break;
            }
            Assert.NotEqual(default, _middle);
            Match.Services.Obstacles.SetFixed([new(new(_middle.X, _middle.Z), Vector2.UnitX, new(12, 20), _middle.Y - 2, _middle.Y + 15)]);
        }

        internal MatchRuntime Match { get; }
        internal PresentationInteractionState Interaction { get; } = new();

        private Vector3 Ground(Vector3 place) => Match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? place with { Y = height } : place with { Y = float.NaN };

        internal EntityId Unit(UnitId kind, PlayerId owner, Vector3 offset)
        {
            EntityId unit = Match.UnitFactory.Create(Match.Services.UnitDefinitions[kind], Ground(_middle + offset), owner);
            if (owner == Red) Match.Simulation.Entities.SetComponent(unit, new FirePolicyState(FirePolicy.HoldFire));
            return unit;
        }

        /// <summary>A finished building with everything that the simulation gives it.</summary>
        internal EntityId Building(BuildingId kind, Vector3 offset, uint progress = 100)
        {
            EntityRegistry entities = Match.Simulation.Entities;
            BuildingDefinition definition = Match.Services.BuildingDefinitions[kind];
            EntityId deposit = default;
            foreach (EntityId found in entities.Query<ResourceDeposit>()) deposit = found;
            var size = new Vector3(definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth);
            EntityId site = entities.CreateEntity();
            entities.AddComponent(site, new WorldTransform(Ground(_middle + offset), Quaternion.Identity, size));
            entities.AddComponent(site, new VisualIdentity(definition.VisualId));
            entities.AddComponent(site, new ControllableEntity(Blue, ControllableEntityCategory.Building));
            entities.AddComponent(site, new SpatialPresence(size * .5f, new SpatialEntryMetadata(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Static)));
            if (definition.LoadingDock is { } dock) entities.AddComponent(site, dock);
            entities.AddComponent(site, new ConstructionSite(kind, Blue, Match.GetBase(Blue).StartingInventory, Match.Simulation.CurrentTick, 100, progress, ResourceIds.FerrousOre, deposit) { MaterialsWaived = true });
            return site;
        }

        internal void Attack(EntityId unit, EntityId target) =>
            Match.Simulation.SubmitCommand(new AttackCommand(Blue, [unit], target, Match.Simulation.CurrentTick), Match.Simulation.CurrentTick.Next());

        internal PresentationSnapshot Next()
        {
            Match.Simulation.AdvanceOneTick();
            Assert.True(_buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }

        public void Dispose() => Match.Dispose();
    }
}
