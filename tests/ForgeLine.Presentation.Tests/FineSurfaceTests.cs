using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation.Tests.WorldSelection;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>From near an object shows what it is made of, with dust and damage. From far away nothing changes.</summary>
[Collection("Native scene output")]
public sealed class FineSurfaceTests
{
    private const int Width = 480, Height = 360;

    [Fact]
    public void ATankShowsItsPaintFromNearAndStaysTheSameFromFarAway()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer fine = stage.Create(true), plain = stage.Create(false);
        RenderInstance tank = Tank(UnitPresentationDamageState.Intact);
        double before = Detail(stage.Draw(plain, tank, 14)), after = Detail(stage.Draw(fine, tank, 14));
        TestContext.Current.TestOutputHelper?.WriteLine($"detail {before:F2} -> {after:F2}");
        Assert.True(after > before * 1.05, $"{before:F2} -> {after:F2}");
        Assert.Equal(stage.Draw(plain, tank, 160), stage.Draw(fine, tank, 160));
    }

    [Fact]
    public void DamageScrapesThePaintButLeavesTheUniformsAlone()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer fine = stage.Create(true), plain = stage.Create(false);
        // The damaged tank has the mesh of the intact one here, so that only its surface differs.
        byte[] intact = stage.Draw(fine, Tank(UnitPresentationDamageState.Intact), 14), critical = stage.Draw(fine, Tank(UnitPresentationDamageState.Critical), 14);
        Assert.True(Brightness(critical) < Brightness(intact) - 2, $"{Brightness(intact):F1} -> {Brightness(critical):F1}");
        // The damage travels with the number of the team and must not change its color.
        RenderInstance squad = Tank(UnitPresentationDamageState.Critical) with { UnitFeature = new(UnitIds.RifleSquad, UnitPresentationDamageState.Critical) };
        foreach (uint player in (uint[])[1, 2])
        {
            fine.ConfigureHighlights(new(new(player)), new() { UnitHighlights = UnitHighlightMode.Off }, 1);
            plain.ConfigureHighlights(new(new(player)), new() { UnitHighlights = UnitHighlightMode.Off }, 1);
            Vector3 with = Mean(stage.Draw(fine, squad, 160)), without = Mean(stage.Draw(plain, squad, 160));
            Assert.Equal(without, with);
        }
    }

    [Fact]
    public void DustHasTheColorOfTheGround()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer mud = stage.Create(true, new(.2f, .1f, .05f)), snow = stage.Create(true, new(.8f, .9f, 1));
        RenderInstance tank = Tank(UnitPresentationDamageState.Intact);
        Vector3 brown = Mean(stage.Draw(mud, tank, 14)), white = Mean(stage.Draw(snow, tank, 14));
        Assert.True(white.Z - brown.Z > white.X - brown.X && white.X > brown.X + 1, $"{brown:F1} {white:F1}");
        // Snow never gets as bright as a thick cover, or units would be hard to tell apart.
        Assert.True(white.X < brown.X + 60, $"{brown:F1} {white:F1}");
    }

    [Fact]
    public void HighlightsStayCalmWhileTheCameraMovesSlowly()
    {
        using var stage = new Stage();
        using SimpleInstanceRenderer renderer = stage.Create(true);
        // The large roofs have far more surface than edges, which only antialiasing can calm.
        RenderInstance plant = new(new(8, 1), new(new(0, 6, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), new(24, 12, 24)),
            new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World) { BuildingFeature = new(BuildingIds.PowerPlant, BuildingPresentationState.Operational) };
        // A twentieth of a pixel from one picture to the next.
        byte[][] pictures = [.. Enumerable.Range(0, 24).Select(i => stage.Draw(renderer, plant, 140, i * .012f))];
        int flashes = 0, seen = 0;
        for (int at = 1; at < pictures[0].Length; at += 4)
        {
            if (pictures[0][at] != pictures[0][1]) seen++;
            for (int i = 1; i < pictures.Length - 1; i++)
                if (pictures[i][at] - Math.Max(pictures[i - 1][at], pictures[i + 1][at]) > 6) flashes++;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"flashes {flashes} on {seen} pixels");
        Assert.True(seen > 100);
        Assert.True(flashes < seen * .05, $"{flashes} of {seen}");
    }

    [Fact]
    public void AllPicturesFitIntoTheStartupLimits()
    {
        var prepared = new PreparedAssetSet(CardSelectionTests.Assets.Value);
        while (!prepared.PrepareStep(TestContext.Current.CancellationToken)) { }
        prepared.RequireSuccess();
        TestContext.Current.TestOutputHelper?.WriteLine($"payload {prepared.PayloadBytes} of {PreparedAssetSet.MaximumPayloadBytes}");
        // The next models need some room, and nobody should notice the limit only when they are added.
        Assert.True(prepared.PayloadBytes < PreparedAssetSet.MaximumPayloadBytes * .95, prepared.PayloadBytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (FineSurface surface in Enum.GetValues<FineSurface>())
            if (surface != FineSurface.None) Assert.True(prepared.Textures.ContainsKey(FineSurfaces.TextureOf(surface)), surface.ToString());
    }

    private static RenderInstance Tank(UnitPresentationDamageState damage) => new(new(7, 1), new(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), new(4, 3, 7)),
        new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World) { UnitFeature = new(UnitIds.MainBattleTank, damage) };

    private static double Detail(byte[] picture)
    {
        double sum = 0; int count = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 1; x < Width - 1; x++)
            {
                int at = (y * Width + x) * 4 + 1;
                if (picture[at] == picture[1] && picture[at + 1] == picture[2]) continue;
                sum += Math.Abs(2 * picture[at] - picture[at - 4] - picture[at + 4]); count++;
            }
        return sum / Math.Max(count, 1);
    }

    private static double Brightness(byte[] picture) => Mean(picture) is var mean ? (mean.X + mean.Y + mean.Z) / 3 : 0;

    private static Vector3 Mean(byte[] picture)
    {
        Vector3 sum = default; int count = 0;
        for (int at = 0; at < picture.Length; at += 4)
        {
            // The first pixel shows the empty background.
            if (picture[at] == picture[0] && picture[at + 1] == picture[1] && picture[at + 2] == picture[2]) continue;
            sum += new Vector3(picture[at], picture[at + 1], picture[at + 2]); count++;
        }
        Assert.True(count > 0);
        return sum / count;
    }

    private sealed class Stage : IDisposable
    {
        private readonly WindowsPlatform _platform = new();
        private readonly Platform.IWindow _window;
        private readonly IGraphicsDevice _graphics;

        internal Stage()
        {
            _window = _platform.CreateWindow(new("FORGELINE Fine Surfaces", Width, Height));
            _graphics = GraphicsDeviceFactory.CreateForWindow(_window, new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
            _graphics.Resize(Width, Height);
        }

        internal SimpleInstanceRenderer Create(bool fine, Vector3? dust = null) => new(_graphics, CardSelectionTests.Assets.Value,
            environment: new() { FineSurfaces = fine }) { Dust = dust ?? BiomeLook.Temperate.Dust };

        internal byte[] Draw(SimpleInstanceRenderer renderer, RenderInstance item, float distance, float moved = 0)
        {
            var camera = new RtsCamera(new() { InitialTarget = new(moved, 1, moved * .7f), InitialDistance = distance, MinimumDistance = 1, MaximumDistance = 1000, InitialPitchRadians = -.6f });
            var snapshots = new PresentationSnapshotBuffer();
            snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), 1, new[] { item }));
            var world = new RenderWorld();
            Assert.True(world.Update(snapshots));
            byte[] picture = _graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera, world, 1));
            Assert.Equal(0, _graphics.Diagnostics.Resources.TextureBindingFailureCount);
            return picture;
        }

        public void Dispose() { _graphics.Dispose(); _window.Dispose(); _platform.Dispose(); }
    }
}
