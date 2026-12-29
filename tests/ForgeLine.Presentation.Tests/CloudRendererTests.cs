using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class CloudRendererTests
{
    [Fact]
    public void CloudsGustsAndSmokeMoveInTheSameDirection()
    {
        Vector3 wind = WindField.Direction;
        Vector2 moved = WindField.CloudOffset(10) - WindField.CloudOffset(0);
        Assert.Equal(1, Vector2.Dot(Vector2.Normalize(moved), new(wind.X, wind.Z)), 4);
        Assert.Equal(WindField.SpeedMetersPerSecond * 10, moved.Length() * GraphicsCloudFrame.TileMeters, 2);
        // A gust that bends a tree now bends the one further downwind a moment later.
        Matrix4x4 now = Tree(Vector3.Zero, 3), later = Tree(wind * WindField.SpeedMetersPerSecond, 4);
        Assert.True(Vector3.Distance(Top(now), Top(later) - wind * WindField.SpeedMetersPerSecond) < .02f);
        // The top leans along the wind and not across it.
        Vector3 furthest = Enumerable.Range(0, 16).Select(i => Top(Tree(Vector3.Zero, i * .5)) with { Y = 0 }).MaxBy(static lean => lean.LengthSquared());
        Assert.InRange(MathF.Abs(Vector3.Dot(Vector3.Normalize(furthest), wind)), .999f, 1.001f);

        static Matrix4x4 Tree(Vector3 position, double seconds) => VegetationVisualMotion.Transform(new RenderInstance(new EntityId(1, 1),
            new(position, Quaternion.Identity, new Vector3(4, 12, 4)), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.Default,
            WorldFeature: new(WorldVisualId.VegetationBroadleaf, WorldPresentationKind.Vegetation, default, false)), 100, seconds);
        static Vector3 Top(Matrix4x4 tree) => Vector3.Transform(Vector3.UnitY, tree);
    }

    [Fact]
    public void TheShadersUseTheSameWind()
    {
        string place = PresentationShaders.Text("Placement.hlsli"), cover = PresentationShaders.Text("GroundCover.vs.hlsl"), clouds = PresentationShaders.Text("CloudLayer.hlsl");
        Assert.Equal(WindField.BendAxis, Numbers(place, @"axis = float3\(([^)]*)\)") is [var x, var y, var z] ? new(x, y, z) : default, new Near());
        Assert.Equal(WindField.Direction, Numbers(cover, @"Downwind = float2\(([^)]*)\)") is [var a, var b] ? new(a, 0, b) : default, new Near());
        Assert.Equal(GraphicsCloudFrame.HeightMeters, Numbers(clouds, @"CloudHeight = ([\d.]+)")[0]);

        static float[] Numbers(string text, string pattern) =>
            [.. Regex.Match(text, pattern).Groups[1].Value.Split(',').Select(static part => float.Parse(part, CultureInfo.InvariantCulture))];
    }

    [Fact]
    public void AnOffsetIsAlwaysAShareOfTheMap()
    {
        foreach (double seconds in (double[])[0, .05, 249.4, 86_400, 1e7])
            new GraphicsCloudFrame(WindField.CloudOffset(seconds), .3f).Validate();
        Assert.Equal(WindField.CloudOffset(123.4), WindField.CloudOffset(123.4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsCloudFrame(new(1, 0), .3f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsCloudFrame(default, .5f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new GraphicsCloudFrame(default, float.NaN).Validate());
    }

    [Fact]
    public void EveryPresetHasQuietShadowsAndCloudsOnlyShowFarOut()
    {
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
            Assert.InRange(CloudRenderer.Shadow(MatchDaylightPresets.Lighting(daylight, SceneLightingSettings.Default), 1), .1f, GraphicsCloudFrame.MostShadow);
        Assert.Equal(0, SceneLightingSettings.Default.CloudShadow);
        Assert.Equal(0, CloudRenderer.LayerOpacity(CloudRenderer.LayerStartMeters));
        Assert.Equal(CloudRenderer.MostOpacity, CloudRenderer.LayerOpacity(5000));
        Assert.InRange(CloudRenderer.LayerOpacity(1600), .03f, CloudRenderer.MostOpacity);
    }

    private sealed class Near : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;
        public int GetHashCode(Vector3 value) => 0;
    }
}
