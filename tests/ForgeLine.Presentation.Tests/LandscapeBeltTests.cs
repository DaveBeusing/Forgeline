using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class LandscapeBeltTests
{
    private sealed record Country(TerrainWorld Terrain, TerrainPresentationProfile Profile)
    {
        internal LandscapeBelt Belt => Profile.Surroundings!;
    }

    private static Country Load(string map)
    {
        TerrainWorld terrain;
        TerrainPresentationProfile profile;
        if (ulong.TryParse(map, out ulong seed))
        {
            var recipe = new GeneratedMapRecipe();
            recipe = recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
            var package = GeneratedMapCompiler.Compile(recipe, new string('a', 64), TestContext.Current.CancellationToken);
            terrain = package.CreateTerrain();
            profile = TerrainVisualProfileResolver.Resolve(package.Definition.TerrainVisual, terrain,
                TerrainVisualProfileResolver.CreateEnvironment(terrain, package.Manifest.Recipe.Terrain.Generation), TerrainInfrastructureMask.ForGeneratedMap(package.Definition), null);
        }
        else
        {
            MatchComposition composition = ScenarioRegistry.Default.Resolve(map);
            terrain = composition.CreateTerrain(composition.Battlefield);
            profile = AuthoredGroundDetail.CreateTerrainProfile(composition.Battlefield, terrain);
        }
        return new(terrain, profile.WithSurroundings(terrain));
    }

    public static TheoryData<string> Authored => [CentralDivideScenario.CompositionKey, SplitBasinBattlefield.CompositionKey];
    public static TheoryData<string> All => [CentralDivideScenario.CompositionKey, SplitBasinBattlefield.CompositionKey, "1", "2", "3", "4", "5"];

    [Theory]
    [MemberData(nameof(All))]
    public void NoAllowedCameraPositionSeesAnEndOfTheGround(string map)
    {
        Country country = Load(map);
        LandscapeBelt belt = country.Belt;
        AxisAlignedBounds bounds = country.Terrain.WorldBounds;
        Assert.True(belt.Reach >= LandscapeBelt.ReachMeters);
        float highest = belt.Ground.Chunks.Concat(country.Terrain.Chunks).Max(static c => c.Bounds.Maximum.Y);
        RtsCameraSettings settings = new RtsCameraSettings().WithOverviewOf(bounds);
        int onBelt = 0, onMap = 0;
        foreach (float distance in (ReadOnlySpan<float>)[settings.MinimumDistance, 120, 400, 1_200, settings.MaximumDistance])
        foreach (Vector2 place in (ReadOnlySpan<Vector2>)[new(0, 0), new(.5f, 0), new(1, 0), new(1, .5f), new(1, 1), new(.5f, 1), new(0, 1), new(0, .5f), new(.5f, .5f)])
        for (int turn = 0; turn < 4; turn++)
        {
            var camera = new RtsCamera(settings with { InitialDistance = MathF.Min(distance, settings.MaximumDistance), InitialYawRadians = turn * MathF.PI / 2 + .3f });
            camera.AttachTerrain(country.Terrain);
            camera.CenterOn(new(float.Lerp(bounds.Minimum.X, bounds.Maximum.X, place.X), 0, float.Lerp(bounds.Minimum.Z, bounds.Maximum.Z, place.Y)));
            for (int row = 0; row <= 4; row++)
            for (int column = 0; column <= 4; column++)
            {
                CameraRay ray = camera.ScreenPointToWorldRay(new(column * 480, row * 270), 1920, 1080);
                if (Follow(ray) is not { } end) continue;
                Assert.True(belt.Haze(end.X, end.Z) > .99f, $"{end} from {camera.Target} at {distance}");
            }
        }
        Assert.True(onBelt > 100 && onMap > 100);

        // Gives the place where the view leaves the land above the ground, or null when it ends on the ground.
        Vector3? Follow(CameraRay ray)
        {
            for (float way = 0; way < 12_000; way += 12)
            {
                Vector3 point = ray.Origin + ray.Direction * way;
                bool inside = country.Terrain.TrySampleHeight(point.X, point.Z, out float height);
                if (!inside && !belt.Ground.TrySampleHeight(point.X, point.Z, out height))
                {
                    if (belt.Outside(point.X, point.Z) < 1) continue;
                    return point;
                }
                if (point.Y > height) { if (point.Y > highest && ray.Direction.Y >= 0) return null; continue; }
                if (inside) onMap++; else onBelt++;
                return null;
            }
            return null;
        }
    }

    [Theory]
    [MemberData(nameof(Authored))]
    public void TheCountryIsRepeatableAndMeetsTheMapWithoutAStep(string map)
    {
        Country country = Load(map), again = Load(map);
        LandscapeBelt belt = country.Belt;
        Assert.Equal(belt.Chunks.Length, again.Belt.Chunks.Length);
        for (int i = 0; i < belt.Chunks.Length; i++)
        {
            Assert.True(belt.Chunks[i].Vertices.AsSpan().SequenceEqual(again.Belt.Chunks[i].Vertices));
            Assert.Equal(belt.Chunks[i].Terrain.Coordinate, again.Belt.Chunks[i].Terrain.Coordinate);
        }
        AxisAlignedBounds bounds = country.Terrain.WorldBounds;
        for (float along = bounds.Minimum.X + 1; along < bounds.Maximum.X - 1; along += 7)
            foreach ((Vector2 inside, Vector2 outside) in ((Vector2, Vector2)[])
                [(new(along, bounds.Minimum.Z + .02f), new(along, bounds.Minimum.Z - .02f)), (new(along, bounds.Maximum.Z - .02f), new(along, bounds.Maximum.Z + .02f)),
                 (new(bounds.Minimum.X + .02f, along), new(bounds.Minimum.X - .02f, along)), (new(bounds.Maximum.X - .02f, along), new(bounds.Maximum.X + .02f, along))])
            {
                // The banks of the river are drawn joined instead, see CreateVertices.
                if (belt.River(outside.X, outside.Y) is { } river && river.Across < river.Width / 2 + 45) continue;
                Assert.True(belt.MapGround.TrySampleHeight(inside.X, inside.Y, out float near));
                Assert.InRange(belt.Height(outside.X, outside.Y) - near, -.1f, .1f);
            }
    }

    [Theory]
    [MemberData(nameof(Authored))]
    public void WoodsStandOnTheGroundAroundTheMapAndLeaveFieldsAndRiverFree(string map)
    {
        Country country = Load(map);
        CancellationToken token = TestContext.Current.CancellationToken;
        EnvironmentScatterChunk[] woods = [.. country.Profile.CreateSurroundingPlants(country.Terrain, token)];
        Assert.InRange(woods.Length + country.Terrain.Chunks.Count, country.Terrain.Chunks.Count + 1, 256);
        var chunks = new ChunkDecorationSnapshot(woods).Chunks;
        Assert.True(chunks.Sum(static c => c.Instances.Length) > 1_000);
        foreach (ChunkDecorationChunk chunk in chunks)
            foreach (ScatterInstance item in chunk.Instances)
            {
                Vector3 place = chunk.Transform(item).PositionMeters;
                Assert.False(country.Terrain.TrySampleHeight(place.X, place.Z, out _));
                Assert.False(country.Belt.IsOpen(place.X, place.Z));
                Assert.InRange(place.Y - country.Belt.Height(place.X, place.Z), -.05f, 40);
            }
        EnvironmentScatterChunk[] again = [.. country.Profile.CreateSurroundingPlants(country.Terrain, token)];
        Assert.True(woods.Zip(again).All(static pair => pair.First.Instances.SequenceEqual(pair.Second.Instances)));
    }

    [Fact]
    public void TheBorderLineOnlyShowsNearTheCameraOrANewOrder()
    {
        Country country = Load(SplitBasinBattlefield.CompositionKey);
        AxisAlignedBounds bounds = country.Terrain.WorldBounds;
        var line = new MapBorderLine(country.Belt);
        var camera = new RtsCamera(new RtsCameraSettings { InitialDistance = 120 });
        camera.AttachTerrain(country.Terrain);
        var second = TimeSpan.FromSeconds(1);

        camera.CenterOn(bounds.Center);
        Assert.Empty(Lines(default));
        Assert.Empty(Lines(new(true, bounds.Center, true, RtsCommandMarkerKind.Move)));

        // An order at the east border, far from the camera.
        Vector3 target = new(bounds.Maximum.X - 20, 0, bounds.Center.Z);
        DebugLine[] shown = Lines(new(true, target, true, RtsCommandMarkerKind.Move));
        Assert.NotEmpty(shown);
        Assert.All(shown, item => Assert.Equal(bounds.Maximum.X, item.Start.X, .01f));
        Assert.All(shown, item => Assert.InRange(MathF.Abs(item.Start.Z - target.Z), 0, 125));
        Assert.NotEmpty(Lines(default));
        Assert.NotEmpty(Lines(default));
        Assert.Empty(Lines(default));

        camera.CenterOn(new(bounds.Minimum.X + 10, 0, bounds.Center.Z));
        Assert.All(Lines(default), item => Assert.Equal(bounds.Minimum.X, item.Start.X, .01f));
        Assert.True(line.LastLineCount > 0);

        DebugLine[] Lines(RtsCommandMarkerView order)
        {
            var draw = new DebugDraw { Enabled = true };
            line.Draw(draw, camera, order, second);
            return draw.Lines.ToArray();
        }
    }

    [Fact]
    public void ARealPlaceContinuesWithItsRealGround()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "ForgeLine.sln"))) root = Path.GetDirectoryName(root)!;
        PlaceTerrainOutput place = PlaceTerrainFactory.Create(PlaceSource.Load(Path.Combine(root, "assets/source/maps/cologne")));
        TerrainPresentationProfile plain = TerrainPresentationProfile.CreateCentralDivide();
        LandscapeBelt belt = new TerrainPresentationProfile(plain.Materials, []) { Place = place }.WithSurroundings(place.Terrain).Surroundings!;
        float edge = place.Terrain.WorldBounds.Maximum.X;
        for (float along = 0; along <= edge; along += 64)
            foreach (float outside in (ReadOnlySpan<float>)[0, 32, 128, place.MarginMeters / 2])
            {
                Assert.Equal(place.Height(-outside, along), belt.Height(-outside, along), .02f);
                Assert.Equal(place.Height(edge + outside, along), belt.Height(edge + outside, along), .02f);
                Assert.Equal(place.Height(along, -outside), belt.Height(along, -outside), .02f);
                Assert.Equal(place.Height(along, edge + outside), belt.Height(along, edge + outside), .02f);
            }
    }
}
