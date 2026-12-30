using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SightPreviewTests
{
    private const float SightRange = 150, FireRange = 95;
    private static readonly SimulationSessionId Session = new(3);
    private static readonly RidgeTerrain Terrain = new();
    // The first screen is close enough for the 32 m exception, the second one is not.
    private static readonly TacticalAreaSet Areas = new([Area("near", -30, -30, -10, -10, 1, true),
        Area("far", -20, 60, 20, 75, 1, true), Area("wall", 20, -60, 40, -50, .65, false)]);

    [Fact]
    public void PreviewAgreesWithTheSensorAndWeaponRulesOfTheSimulation()
    {
        Vector3 source = Terrain.At(0, 0, 1.2f);
        var simulation = new SimulationCoordinator();
        var store = new FactionIntelligenceStore();
        simulation.RegisterSystem(new BattlefieldIntelligenceSystem(store, visualOcclusion: new VisualOcclusionPolicy(Terrain, Areas)));
        var blue = new FactionId(1);
        EntityId sensor = simulation.Entities.CreateEntity();
        simulation.Entities.AddComponent(sensor, new WorldTransform(source, Quaternion.Identity, Vector3.One));
        simulation.Entities.AddComponent(sensor, new VisualSensorState(blue, SightRange));
        var targets = new List<(EntityId Entity, Vector3 Ground)>();
        for (int x = -5; x <= 5; x++)
            for (int z = -5; z <= 5; z++)
            {
                if (x == 0 && z == 0) continue;
                Vector3 ground = Terrain.At(x * 22, z * 22 + 4);
                EntityId target = simulation.Entities.CreateEntity();
                simulation.Entities.AddComponent(target, new WorldTransform(ground + Vector3.UnitY * SightPreview.TargetHeightMeters, Quaternion.Identity, Vector3.One));
                simulation.Entities.AddComponent(target, new IntelligenceSignature(new FactionId(2), (uint)targets.Count + 1));
                targets.Add((target, ground));
            }
        simulation.AdvanceOneTick();

        var preview = new SightPreview(Terrain, Areas);
        var fire = new TerrainLineOfFirePolicy(Terrain);
        var seen = new HashSet<SightPreviewCell>();
        foreach ((EntityId entity, Vector3 ground) in targets)
        {
            SightPreviewCell cell = preview.Evaluate(source, ground, SightRange, FireRange);
            seen.Add(cell);
            Assert.Equal(store.IsEntityCurrentlyIdentified(blue, entity), cell is SightPreviewCell.SightAndFire or SightPreviewCell.SightOnly);
            Vector3 position = ground + Vector3.UnitY * SightPreview.TargetHeightMeters;
            Assert.Equal(Vector3.Distance(source, position) <= FireRange && fire.HasLineOfFire(sensor, entity, source, position),
                cell is SightPreviewCell.SightAndFire or SightPreviewCell.FireOnly);
        }
        Assert.Equal(Enum.GetValues<SightPreviewCell>().Length, seen.Count);

        // The screen does not hide what stands within 32 m, but everything behind it.
        Assert.Equal(SightPreviewCell.SightAndFire, preview.Evaluate(source, Terrain.At(-20, -20), SightRange, FireRange));
        Assert.Equal(SightPreviewCell.FireOnly, preview.Evaluate(source, Terrain.At(-40, -40), SightRange, FireRange));
        // Behind the ridge neither rule is met.
        Assert.Equal(SightPreviewCell.Blocked, preview.Evaluate(source, Terrain.At(80, 0), SightRange, FireRange));
    }

    [Fact]
    public void TheShadowOfAHouseLiesWhereTheSimulationBlocks()
    {
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            composition: ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey)), TestContext.Current.CancellationToken);
        var snapshots = new PresentationSnapshotBuffer();
        match.Simulation.AttachTickObserver(new PresentationExtractor(snapshots, new PresentationExtractionContext(match, new PlayerId(1),
            new PresentationInteractionState(), new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity))));
        var preview = new SightPreview(match.Terrain, match.Battlefield.TacticalAreas);
        SolidObstacleSet solid = match.Services.Obstacles;
        var sight = new VisualOcclusionPolicy(match.Terrain, match.Battlefield.TacticalAreas, solid: solid);
        var fire = new TerrainLineOfFirePolicy(match.Terrain, solid: solid);
        Vector3 core = match.Simulation.Entities.GetComponent<WorldTransform>(match.GetBase(new PlayerId(1)).CommandCore).Position;
        SolidBox walls = solid.Fixed[0];

        int Compare(Vector2 middle)
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(snapshots.TryReadLatest(out PresentationSnapshot snapshot));
            preview.SetObstacles(snapshot);
            int hidden = 0;
            for (int i = 0; i < 400; i++)
            {
                (float sine, float cosine) = MathF.SinCos(i * .37f);
                Vector2 from = middle + new Vector2(cosine, sine) * (28 + i % 7 * 5), to = middle - new Vector2(sine, cosine) * (20 + i % 11 * 6);
                if (!match.Terrain.TrySampleHeight(from.X, from.Y, out float low) || !match.Terrain.TrySampleHeight(to.X, to.Y, out float high)) continue;
                Vector3 source = new(from.X, low + 1.2f, from.Y), ground = new(to.X, high, to.Y), target = ground + Vector3.UnitY * SightPreview.TargetHeightMeters;
                float ducks = i % 3 == 0 ? InfantryEyes.LyingMeters : 0;
                bool sees = sight.Evaluate(source, target, ducks) == VisualTraceResult.Clear, hits = fire.HasLineOfFire(source, target, ducks);
                Assert.Equal((sees, hits) switch { (true, true) => SightPreviewCell.SightAndFire, (true, false) => SightPreviewCell.SightOnly,
                    (false, true) => SightPreviewCell.FireOnly, _ => SightPreviewCell.Blocked }, preview.Evaluate(source, ground, 500, 500, ducks));
                if (solid.Blocks(source + Vector3.UnitY, target + Vector3.UnitY)) hidden++;
            }
            return hidden;
        }
        Assert.InRange(Compare(walls.Middle), 20, 380);
        Assert.InRange(Compare(new(core.X, core.Z)), 20, 380);

        // The picture is drawn again once a house has fallen, and its shadow is gone.
        Vector2 across = walls.Middle + walls.Across * (walls.Half.X + 12), beyond = walls.Middle - walls.Across * (walls.Half.X + 12);
        Assert.True(match.Terrain.TrySampleHeight(across.X, across.Y, out float near));
        Assert.True(match.Terrain.TrySampleHeight(beyond.X, beyond.Y, out float far));
        SelectedSightSnapshot unit = Unit(new(across.X, near + 1.2f, across.Y));
        Vector3 behind = new(beyond.X, far, beyond.Y);
        Assert.NotEqual(SightPreviewCell.SightAndFire, preview.Evaluate(unit.Position, behind, SightRange, SightRange));
        for (int i = 0; i < 6; i++) preview.Update(true, unit, null);
        SightPreviewSurface? shaded = preview.Surface;
        Assert.NotNull(shaded);
        preview.Update(true, unit, null);
        Assert.Same(shaded, preview.Surface);
        preview.SetObstacles(new PresentationSnapshot(new(900), TimeSpan.FromMilliseconds(50), 0, default(ReadOnlySpan<RenderInstance>)) { MapObstacles = [.. solid.Fixed.Skip(1)] });
        for (int i = 0; i < 6; i++) preview.Update(true, unit, null);
        Assert.NotSame(shaded, preview.Surface);
        Assert.Equal(SightPreviewCell.SightAndFire, preview.Evaluate(unit.Position, behind, SightRange, SightRange));
    }

    [Fact]
    public void PreviewIsBoundedPerUpdateAndFollowsUnitAndPointer()
    {
        var preview = new SightPreview(Terrain, Areas);
        SelectedSightSnapshot unit = Unit(Terrain.At(0, 0, 1.2f));
        int cells = SightPreviewSurface.Rays * SightPreviewSurface.Rings, updates = (cells + SightPreview.CellsPerUpdate - 1) / SightPreview.CellsPerUpdate;
        Terrain.Samples = 0;
        Assert.True(preview.Update(true, unit, null));
        // Two rays of at most 65 samples each, the cell center and two corners.
        Assert.InRange(Terrain.Samples, 1, SightPreview.CellsPerUpdate * (2 * 65 + 3));
        Assert.Null(preview.Surface);
        for (int i = 1; i < updates; i++) preview.Update(true, unit, null);
        SightPreviewSurface surface = Assert.IsType<SightPreviewSurface>(preview.Surface);
        Assert.Equal(unit.Position, surface.Source);
        Assert.Equal(SightRange, surface.ReachMeters);
        Assert.Contains(SightPreviewCell.Blocked, surface.Cells.ToArray());
        Vector3 corner = surface.Corner(12, SightPreviewSurface.Rings);
        Assert.Equal(Terrain.At(corner.X, corner.Z).Y, corner.Y, 3);

        // Nothing moved: no work and no new picture.
        Terrain.Samples = 0;
        Assert.False(preview.Update(true, unit, null));
        Assert.Equal(0, Terrain.Samples);

        // The old picture stays until the new one is complete, and the unit's own height applies at the pointer.
        Vector3 ground = Terrain.At(-60, 20);
        Assert.True(preview.Update(true, unit, ground));
        Assert.Same(surface, preview.Surface);
        for (int i = 1; i < updates; i++) preview.Update(true, unit, ground);
        Assert.Equal(ground + Vector3.UnitY * unit.HeightAboveGround, preview.Surface!.Source);

        Assert.True(preview.Update(false, unit, null));
        Assert.False(preview.IsVisible);
        Assert.Null(preview.Surface);
        Assert.False(preview.Update(false, unit, null));
        Assert.False(preview.Update(true, null, null));
    }

    [Fact]
    public void ArtilleryShowsOnlyItsRangeLimits()
    {
        var preview = new SightPreview(Terrain, Areas);
        var artillery = new SelectedSightSnapshot(Session, new(4, 1), Terrain.At(0, 0, 1.4f), 1.4f, 0, 0, 90, 700, false);
        Assert.True(preview.Update(true, artillery, null));
        Assert.Null(preview.Surface);
        var draw = new DebugDraw { Enabled = true };
        preview.DrawRanges(draw);
        Assert.Equal(["ARTILLERY MIN 90 M", "ARTILLERY MAX 700 M"], draw.Labels.Select(label => label.Text));
        Assert.Empty(SightPreview.Legend(artillery));
        Assert.NotEmpty(SightPreview.Legend(Unit(default)));
    }

    [Fact]
    public void SelectionPublishesCopiedRangesOfTheFirstOwnUnitOnly()
    {
        var player = new PlayerId(1);
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed: 9821) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(westComputerControlled: false, eastComputerControlled: false) };
        using MatchRuntime scenario = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        EntityId foreign = scenario.GetBase(new PlayerId(2)).StartingUnits.First(scenario.Simulation.Entities.HasComponent<VisualSensorState>);
        EntityId friendly = scenario.GetBase(player).StartingUnits.First(scenario.Simulation.Entities.HasComponent<VisualSensorState>);
        var interaction = new PresentationInteractionState();
        var gateway = new PlayerCommandGateway(scenario.Simulation, scenario.Services.BuildingCommands, scenario.BattlefieldRuntime.MatchStateEntity);
        var buffer = new PresentationSnapshotBuffer();
        scenario.Simulation.RegisterTickObserver(new PresentationExtractor(buffer, new PresentationExtractionContext(scenario, player, interaction, gateway)));

        interaction.SetSelection([foreign]);
        scenario.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot current));
        Assert.Null(current.SelectedSight);

        interaction.SetSelection([foreign, friendly]);
        scenario.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out current));
        SelectedSightSnapshot sight = Assert.IsType<SelectedSightSnapshot>(current.SelectedSight);
        Assert.Equal(friendly, sight.Entity);
        Assert.Equal(scenario.Simulation.Entities.GetComponent<VisualSensorState>(friendly).RangeMeters, sight.VisualRangeMeters);
        Assert.InRange(sight.HeightAboveGround, .5f, 3);

        // No unit on the ground is lower than the assumed target, so clear ground is clear for each of them.
        Assert.All(scenario.Services.UnitDefinitions.Definitions.Where(static unit => unit.Flight is null), unit => Assert.True(unit.Movement.HeightOffset >= SightPreview.TargetHeightMeters));
    }

    [Fact]
    public void ASelectedSquadShowsThePlacesBesideCoverAndTheirOpenSide()
    {
        var player = new PlayerId(1);
        using MatchRuntime scenario = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, seed: 9821) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(westComputerControlled: false, eastComputerControlled: false) }, TestContext.Current.CancellationToken);
        EntityRegistry entities = scenario.Simulation.Entities;
        bool Walks(EntityId unit) => entities.TryGetComponent(unit, out Targetable target) && target.Class == TargetClass.Infantry;
        EntityId squad = scenario.GetBase(player).StartingUnits.First(Walks), vehicle = scenario.GetBase(player).StartingUnits.First(unit =>
            !Walks(unit) && entities.HasComponent<VisualSensorState>(unit));
        Vector3 place = entities.GetComponent<WorldTransform>(squad).Position;
        var interaction = new PresentationInteractionState();
        var buffer = new PresentationSnapshotBuffer();
        scenario.Simulation.RegisterTickObserver(new PresentationExtractor(buffer, new PresentationExtractionContext(scenario, player, interaction,
            new PlayerCommandGateway(scenario.Simulation, scenario.Services.BuildingCommands, scenario.BattlefieldRuntime.MatchStateEntity))));
        CoverSpot wall = new(place, Vector2.UnitX, CoverKind.Wall, 2), hedge = wall with { Kind = CoverKind.Hedge },
            crater = new(place, Vector2.Zero, CoverKind.Crater, 1);
        scenario.Services.Cover.SetSpots((9, 0), [wall, hedge, crater, wall with { Position = place + Vector3.UnitX * 60 }]);

        interaction.SetSelection([vehicle]);
        scenario.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot current));
        Assert.Empty(current.SelectedSight!.CoverSpots);
        interaction.SetSelection([vehicle, squad]);
        scenario.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out current));
        Assert.InRange(current.SelectedSight!.CoverSpots.Count, 3, SelectedSightSnapshot.MaximumCoverSpots);
        Assert.Contains(wall, current.SelectedSight.CoverSpots);
        Assert.All(current.SelectedSight.CoverSpots, spot => Assert.InRange(Vector3.Distance(spot.Position, place), 0, SelectedSightSnapshot.CoverRadiusMeters + 5));

        int Lines(CoverSpot spot)
        {
            var draw = new DebugDraw { Enabled = true };
            RtsStrategicOverlayVisualization.DrawCoverSpots(draw, [spot]);
            Assert.All(draw.Lines.ToArray(), line => Assert.True(spot.ProtectsAllAround || line.Start.X >= place.X - .01f && line.End.X >= place.X - .01f));
            return draw.Lines.Length;
        }
        Assert.Equal((4, 3, 6), (Lines(wall), Lines(hedge), Lines(crater)));
    }

    [Fact]
    public void CoverMarkersNameTheReductionAndLeaveOutPlainScreens()
    {
        StrategicTacticalAreaReadModel area = Assert.Single(StrategicTacticalAreaReadModel.CaptureCover(Terrain, Areas));
        Assert.Contains("-35%", area.Label, StringComparison.Ordinal);
        var draw = new DebugDraw { Enabled = true };
        RtsStrategicOverlayVisualization.DrawAreas(draw, [area]);
        Assert.Equal(4, draw.Lines.Length);
        Assert.Equal(area.Label, Assert.Single(draw.Labels).Text);
    }

    [Fact]
    public void PreviewKeyIsRebindableAndConflictChecked()
    {
        Assert.Equal(PlatformKey.G, GameplayBindingRegistry.Default.Key(GameplayAction.SightPreview));
        Assert.Equal(PlatformKey.X, new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.SightPreview, PlatformKey.X)).Key(GameplayAction.SightPreview));
        Assert.Throws<InvalidDataException>(() => new GameplayBindingRegistry(new GameplayBindings()
            .With(GameplayAction.Stop, PlatformKey.G).With(GameplayAction.SightPreview, PlatformKey.G)));
        // A key that the player already uses stays with its action.
        var saved = new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Stop, PlatformKey.G));
        Assert.Equal(PlatformKey.G, saved.Key(GameplayAction.Stop));
        Assert.Equal(PlatformKey.Unknown, saved.Key(GameplayAction.SightPreview));
    }

    private static SelectedSightSnapshot Unit(Vector3 position) => new(Session, new(4, 1), position, 1.2f, SightRange, FireRange, 0, 0, false);

    private static TacticalAreaDefinition Area(string key, float x0, float z0, float x1, float z1, double damage, bool screen) =>
        new(key, key, new(new(x0, 0, z0), new(x1, 10, z1)), damage, screen);

    private sealed class RidgeTerrain : ITerrainQuery
    {
        internal int Samples { get; set; }
        public AxisAlignedBounds WorldBounds => new(new(-1000, 0, -1000), new(1000, 50, 1000));
        internal Vector3 At(float x, float z, float above = 0)
        {
            TrySampleHeight(x, z, out float height);
            return new(x, height + above, z);
        }
        public bool TrySampleHeight(float worldX, float worldZ, out float height)
        {
            Samples++;
            height = 5 + 12 * MathF.Exp(-(worldX - 50) * (worldX - 50) / 120);
            return true;
        }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
