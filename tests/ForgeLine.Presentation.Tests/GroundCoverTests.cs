using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

[Collection("Native scene output")]
public sealed class GroundCoverTests
{
    private sealed record Map(BattlefieldDefinition Definition, TerrainWorld Terrain, TerrainPresentationProfile Materials)
    {
        internal GroundCoverField Field() => new(Terrain, Materials, Definition.Settlement);
    }

    private static readonly Lazy<Map> Settled = new(() =>
    {
        var composition = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey);
        TerrainWorld terrain = composition.CreateTerrain(composition.Battlefield);
        return new(composition.Battlefield, terrain, AuthoredGroundDetail.CreateTerrainProfile(composition.Battlefield, terrain));
    });

    [Fact]
    public void TheSameMapAlwaysGrowsTheSameCoverInAnyOrder()
    {
        (int X, int Z)[] cells = [.. Enumerable.Range(0, 60).Select(i => (i * 7 % 96, i * 13 % 96))];
        GroundCoverField first = Settled.Value.Field(), second = Settled.Value.Field();
        var forward = cells.ToDictionary(c => c, c => first.Build(c.X, c.Z)!);
        foreach (var (x, z) in cells.Reverse()) Assert.Equal(forward[(x, z)].Patches, second.Build(x, z)!.Patches);
        Assert.Contains(forward.Values, cell => cell.Patches.Length > 0);
        Assert.Null(first.Build(-1, 0));
    }

    [Fact]
    public void FieldsGrowTheirCropAndStreetsAndHousesStayBare()
    {
        Map map = Settled.Value;
        GroundCoverField field = map.Field();
        SettlementPlan plan = map.Definition.Settlement;
        foreach (SettlementStreet street in plan.Streets.Take(40)) Assert.Empty(At(field, (street.Start + street.End) / 2));
        foreach (SettlementObject house in Objects(plan, m => m.Role == SettlementRole.Building).Take(60)) Assert.Empty(At(field, Point(house)));
        Expect("field_wheat", GroundCoverKind.Wheat);
        Expect("field_crop", GroundCoverKind.LowCrop);
        Expect("field_furrow", null);
        // A field with bales, but without crop tiles, has been harvested.
        SettlementGround harvested = plan.Grounds.First(g => g.Kind == SettlementGroundKind.Field &&
            !Objects(plan, m => m.Role == SettlementRole.Crop).Any(o => Vector2.Distance(Point(o), new Vector2(g.X, g.Z) / 1000) < 60));
        Assert.Contains(GroundCoverKind.Stubble, At(field, new Vector2(harvested.X, harvested.Z) / 1000));

        void Expect(string model, GroundCoverKind? kind)
        {
            SettlementObject[] tiles = [.. Objects(plan, m => m.Name == model)];
            Assert.NotEmpty(tiles);
            foreach (var kinds in tiles.Where((_, i) => i % 37 == 0).Select(tile => At(field, Point(tile))))
                Assert.True(kinds.Length == 0 && kind is null || kinds.Length == 1 && kinds[0] == kind || kinds.Length == 0);
            Assert.Equal(kind is not null, tiles.Any(tile => At(field, Point(tile)).Length > 0));
        }
    }

    [Fact]
    public void CropModelsRiseWhereThePlantsOfTheCoverEnd()
    {
        GroundCoverSettings settings = new(GroundCoverDensity.Medium);
        Assert.Equal(.2f, settings.CropHeight(0));
        Assert.Equal(.2f, settings.CropHeight(settings.RangeMeters * GroundCoverSettings.FadeStart), 3);
        Assert.Equal(1, settings.CropHeight(settings.RangeMeters), 3);
        float previous = 0;
        for (float distance = 0; distance < 500; distance += 2)
        {
            float height = settings.CropHeight(distance);
            Assert.InRange(height - previous, 0, distance == 0 ? .2f : .04f);
            previous = height;
        }
        Assert.Equal(1, new GroundCoverSettings(GroundCoverDensity.Off).CropHeight(10));
    }

    [Fact]
    public void PavedAndRockyGroundGrowsNothing()
    {
        static Vector3 Growth(params (TerrainMaterialSlot Slot, float Share)[] ground)
        {
            var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
            foreach (var (slot, share) in ground) weights[(int)slot] = share;
            return GroundCoverField.Growth(weights, BiomeLook.Temperate.Meadow);
        }
        Assert.Equal(1, Growth((TerrainMaterialSlot.GrassGround, .8f), (TerrainMaterialSlot.Dirt, .2f)).X, 3);
        Assert.InRange(Growth((TerrainMaterialSlot.Dirt, 1)).Y, .3f, .6f);
        Assert.InRange(Growth((TerrainMaterialSlot.Mud, 1)).Z, .2f, .6f);
        foreach (TerrainMaterialSlot slot in (TerrainMaterialSlot[])[TerrainMaterialSlot.Concrete, TerrainMaterialSlot.IndustrialGround, TerrainMaterialSlot.Gravel, TerrainMaterialSlot.Rock])
            Assert.Equal(Vector3.Zero, Growth((slot, .7f), (TerrainMaterialSlot.GrassGround, .3f)));
    }

    [Fact]
    public void MatchTracesStayAndOnlyComeFromWhatIsShown()
    {
        var session = new SimulationSessionId(7);
        var traces = new GroundCoverTraces();
        var tank = new RenderInstance(new(1, 1), new(new(10, 0, 10), Quaternion.Identity, new(3, 2, 6)), new(1), default, RenderVisibilityMask.World,
            UnitFeature: new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact));
        var squad = tank with { Entity = new(2, 1), Transform = tank.Transform with { Position = new(24, 0, 24) }, UnitFeature = new(UnitIds.RifleSquad, UnitPresentationDamageState.Intact) };
        var house = tank with { Entity = new(3, 1), Transform = tank.Transform with { Position = new(-20, 0, -20) }, UnitFeature = default,
            BuildingFeature = new(BuildingIds.CommandCore, BuildingPresentationState.Operational) };
        var road = house with { Entity = new(4, 1), Transform = house.Transform with { Position = new(-40, 0, -40) }, BuildingFeature = default,
            InfrastructureFeature = new(InfrastructurePresentationKind.RoadSegment, InfrastructurePresentationState.Operational) };
        var engineer = squad with { Entity = new(5, 1), Transform = squad.Transform with { Position = new(-60, 0, -60) },
            UnitFeature = new(UnitIds.CombatEngineer, UnitPresentationDamageState.Intact) };
        var belt = house with { Entity = new(6, 1), Transform = house.Transform with { Position = new(-80, 0, -80) }, BuildingFeature = default,
            ConveyorFeature = new(new(ConveyorModule.Standard, new(-80, 0, -80), default, 1), "flowing") };
        var deposit = house with { Entity = new(7, 1), Transform = house.Transform with { Position = new(-100, 0, -100) }, BuildingFeature = default,
            WorldFeature = new(WorldVisualId.ResourceFerrousOre, WorldPresentationKind.ResourceDeposit, ResourceDepositPresentationState.Untouched, true) };
        var prop = house with { Entity = new(8, 1), Transform = house.Transform with { Position = new(-120, 0, -120) }, BuildingFeature = default };
        var marks = new GroundMarkField();
        marks.Add(new(GroundMarkKind.Crater, new(50, 0, 50), Vector3.UnitY, 4, 1));
        Observe(1, session, tank, squad, house, road, engineer, belt, deposit, prop);
        Assert.Equal((false, true), At(10, 10));
        Assert.Equal((false, false), At(24, 24));
        Assert.Equal((true, false), At(-20, -20));
        Assert.Equal((true, false), At(-40, -40));
        Assert.Equal((false, false), At(-60, -60));
        Assert.Equal((true, false), At(-80, -80));
        Assert.Equal((true, false), At(-100, -100));
        Assert.Equal((false, false), At(-120, -120));
        Assert.Equal((true, true), At(50, 50));
        Assert.Equal((false, true), At(53, 50));
        int version = traces.Version;
        Observe(2, session, tank, house);
        Assert.Equal(version, traces.Version);
        Observe(3, session, tank with { Transform = tank.Transform with { Position = new(10, 0, 14) } });
        Assert.Equal((false, true), At(10, 16.5f));
        Assert.Equal((false, true), At(10, 7.5f));
        Assert.Equal((true, false), At(-20, -20));
        Observe(1, new(8));
        Assert.Equal((false, false), At(10, 10));
        Assert.Equal((false, false), At(-100, -100));

        void Observe(ulong tick, SimulationSessionId id, params RenderInstance[] instances) => traces.Observe(
            new(new SimulationTick(tick), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: id) { GroundMarks = marks.Capture() });
        (bool Bare, bool Flat) At(float x, float z)
        {
            int cellX = (int)MathF.Floor(x / 32), cellZ = (int)MathF.Floor(z / 32);
            if (traces.Find(cellX, cellZ) is not { } cell) return default;
            int sx = (int)((x - cellX * 32) * 2), sz = (int)((z - cellZ * 32) * 2), patch = sz / 8 * 8 + sx / 8;
            ulong bit = 1UL << sz % 8 * 8 + sx % 8;
            return ((cell.Bare[patch] & bit) != 0, (cell.Flat[patch] & bit) != 0);
        }
    }

    [Fact]
    public void FewerBladesFollowWithDistanceAndEveryStepDrawsEnough()
    {
        foreach (GroundCoverDensity density in Enum.GetValues<GroundCoverDensity>().Where(d => d != GroundCoverDensity.Off))
        {
            var settings = new GroundCoverSettings(density);
            float previous = float.PositiveInfinity;
            for (float distance = 0; distance < settings.RangeMeters; distance += 2.5f)
            {
                float blades = settings.VisibleBlades(distance);
                Assert.InRange(blades, 1, previous);
                Assert.True(settings.VisibleBlades(GroundCoverRenderer.Steps[GroundCoverRenderer.Step(distance)]) >= blades);
                previous = blades;
            }
        }
        // The first blades alone already cover the patch evenly.
        var quarters = new int[4];
        for (int blade = 0; blade < 40; blade++) { Vector2 place = GroundCoverMesh.Place(blade); quarters[(place.X < .5f ? 0 : 1) + (place.Y < .5f ? 0 : 2)]++; }
        Assert.All(quarters, count => Assert.InRange(count, 9, 11));
    }

    [Fact]
    public void NoPlantHidesTheUpperHalfOfASoldier()
    {
        string table = PresentationShaders.Text("GroundCover.vs.hlsl").Split("Plants[6] =")[1].Split("};")[0];
        float[] heights = [.. Regex.Matches(table, @"^\s*\{ (\.\d+),", RegexOptions.Multiline).Select(m => float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        Assert.Equal(Enum.GetValues<GroundCoverKind>().Length, heights.Length);
        Assert.All(heights, height => Assert.InRange(height, .1f, GroundCoverSettings.MaximumHeightMeters));
    }

    [Fact]
    public void CoverDrawsRepeatablyWithinItsBudget()
    {
        Map map = Settled.Value;
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Ground Cover", 160, 90));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        var world = ChunkDecorationFixture.World(new ChunkDecorationSnapshot([], map.Definition.Settlement));
        SettlementObject wheat = Objects(map.Definition.Settlement, m => m.Name == "field_wheat").First();
        Assert.True(map.Terrain.TrySampleHeight(Point(wheat).X, Point(wheat).Y, out float height));
        byte[]? empty = null;
        foreach (float distance in (float[])[40, 200, 1000])
        {
            var camera = ChunkDecorationFixture.Camera(new(Point(wheat).X, height, Point(wheat).Y), distance);
            byte[][] pictures = new byte[2][];
            for (int i = 0; i < 2; i++)
            {
                using var cover = new GroundCoverRenderer(graphics, map.Terrain, map.Materials, SceneLightingSettings.Default, new(GroundCoverDensity.Medium), new(), wind: true) { Complete = true };
                pictures[i] = graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => cover.Render(context, camera, world, 3));
                Assert.Equal(0, cover.Diagnostics.MissingCells);
                Assert.Equal(0, cover.Diagnostics.SkippedPatches);
                Assert.InRange(cover.Diagnostics.Triangles, distance > 400 ? 0 : 1, distance > 400 ? 0 : 2_500_000);
            }
            Assert.Equal(pictures[0], pictures[1]);
            if (distance == 200)
            {
                using var relieved = new GroundCoverRenderer(graphics, map.Terrain, map.Materials, SceneLightingSettings.Default, new(GroundCoverDensity.Medium), new(), wind: true) { Complete = true };
                byte[] Draw() => graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => relieved.Render(context, camera, world, 3));
                Assert.Equal(pictures[0], Draw());
                long all = relieved.Diagnostics.Triangles;
                relieved.Shortened = true;
                Assert.NotEqual(pictures[0], Draw());
                Assert.InRange(relieved.Diagnostics.Triangles, 0, all - 1);
                relieved.Shortened = false;
                Assert.Equal(pictures[0], Draw());

                // A measured flight does not wait for cells, and the picture after it does. Cells under way must not be missing then.
                using var flight = new GroundCoverRenderer(graphics, map.Terrain, map.Materials, SceneLightingSettings.Default, new(GroundCoverDensity.Medium), new(), wind: true);
                graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => flight.Render(context, camera, world, 3));
                Assert.NotEqual(0, flight.Diagnostics.MissingCells);
                flight.Complete = true;
                Assert.Equal(pictures[0], graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => flight.Render(context, camera, world, 3)));
                Assert.Equal(0, flight.Diagnostics.MissingCells);
            }
            if (distance > 400) empty = pictures[0]; else Assert.NotEqual(pictures[0], empty ?? []);
        }
        // Beyond its range the cover is gone.
        Assert.Single(empty!.Chunk(4).Select(p => (p[0], p[1], p[2])).Distinct());
    }

    private static IEnumerable<SettlementObject> Objects(SettlementPlan plan, Func<SettlementModel, bool> wanted) =>
        plan.Objects.Where(o => wanted(SettlementCatalog.Models[o.Model]));

    private static Vector2 Point(SettlementObject item) => new(item.X / 1000f, item.Z / 1000f);

    private static GroundCoverKind[] At(GroundCoverField field, Vector2 point)
    {
        GroundCoverCell cell = field.Build((int)MathF.Floor(point.X / 32), (int)MathF.Floor(point.Y / 32))!;
        return [.. cell.Patches.Where(patch =>
        {
            Vector2 local = (point - patch.Origin) / GroundCoverPatch.SquareMeters;
            return local.X >= 0 && local.X < 8 && local.Y >= 0 && local.Y < 8 && (patch.Present >> ((int)local.Y * 8 + (int)local.X) & 1) != 0;
        }).Select(patch => patch.Kind)];
    }
}
