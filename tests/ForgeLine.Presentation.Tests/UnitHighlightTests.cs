using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitHighlightTests
{
    [Fact]
    public void UniformsWearTheColorOfTheirSideEvenWithoutHighlights()
    {
        PlayerId player = new(1), opponent = new(2);
        var highlights = new UnitHighlights();
        highlights.Configure(new(player), new() { UnitHighlights = UnitHighlightMode.Off }, 1);
        RenderInstance own = Squad(player, UnitPresentationDamageState.Intact);
        Assert.Equal(1, highlights.TeamOf(own));
        Assert.Equal(2, highlights.TeamOf(Squad(opponent, UnitPresentationDamageState.Critical)));
        Assert.Equal(0, highlights.TeamOf(Squad(opponent, UnitPresentationDamageState.Wreck)));
        Assert.Equal(0, highlights.TeamOf(own with { Selectable = default }));

        (float ownColor, float enemyColor) = highlights.TeamColors();
        Assert.Equal(0x00EBD157u, BitConverter.SingleToUInt32Bits(ownColor));
        Assert.Equal(0x00334CF2u, BitConverter.SingleToUInt32Bits(enemyColor));
        highlights.Configure(new(player), new() { TeamPalette = TacticalTeamPalette.BlueOrange }, 1);
        Assert.NotEqual((ownColor, enemyColor), highlights.TeamColors());

        static RenderInstance Squad(PlayerId owner, UnitPresentationDamageState state) =>
            new(new(1, 1), new(Vector3.Zero, Quaternion.Identity, Vector3.One), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                Selectable: new(owner, ControllableEntityCategory.Unit), UnitFeature: new(UnitIds.RifleSquad, state));
    }

    [Theory]
    [InlineData(UnitCamouflage.Temperate, "material.directorate.unit.rifle_squad")]
    [InlineData(UnitCamouflage.Winter, "material.directorate.unit.infantry.winter")]
    [InlineData(UnitCamouflage.Desert, "material.directorate.unit.infantry.desert")]
    public void OnlyUniformsFollowTheClimate(UnitCamouflage camouflage, string uniform)
    {
        foreach (UnitId squad in (UnitId[])[UnitIds.RifleSquad, UnitIds.CombatEngineer])
            Assert.Equal(uniform, UnitCamouflageMaterials.Resolve(UnitPresentationCatalog.Get(squad).MaterialAssetId, camouflage));
        string tank = UnitPresentationCatalog.Get(UnitIds.MainBattleTank).MaterialAssetId;
        Assert.Equal(tank, UnitCamouflageMaterials.Resolve(tank, camouflage));
    }

    private static readonly PlayerId Player = new(1);

    [Fact]
    public void ColorsFollowOwnerPaletteAndPointer()
    {
        var highlights = new UnitHighlights();
        RenderInstance own = Unit(1, Player), enemy = Unit(2, new PlayerId(2)), neutral = Unit(3, default);
        Assert.False(highlights.Active);
        Assert.Equal(default, highlights.Resolve(own));

        highlights.Configure(new(Player, Hovered: enemy.Entity, Selected: [own.Entity]), new(), 1);
        var ownColors = highlights.Resolve(own);
        Assert.Equal(ownColors.Silhouette, ownColors.Outline);
        var enemyColors = highlights.Resolve(enemy);
        Assert.NotEqual(ownColors.Silhouette, enemyColors.Silhouette);
        Assert.NotEqual(enemyColors.Silhouette, enemyColors.Outline);
        Assert.Equal(default, highlights.Resolve(neutral));

        var blueOrange = new TacticalDisplaySettings { TeamPalette = TacticalTeamPalette.BlueOrange, HighContrast = true };
        float standardWidth = highlights.OutlineWidth;
        highlights.Configure(new(Player), blueOrange, 1);
        Assert.Equal(blueOrange.TeamColor(false, Vector4.One), highlights.Resolve(own).Silhouette);
        Assert.Null(highlights.Resolve(own).Outline);
        Assert.True(highlights.OutlineWidth > standardWidth);
    }

    [Fact]
    public void AGroupCardMarksItsMembersAndLargeSelectionsUseFewerCopies()
    {
        var highlights = new UnitHighlights();
        highlights.Configure(new(Player, HoveredGroup: [new(7, 1)]), new() { UnitHighlights = UnitHighlightMode.SelectedOnly }, 1);
        Assert.NotNull(highlights.Resolve(Unit(7, Player)).Outline);
        Assert.Equal(default, highlights.Resolve(Unit(8, Player)));
        Assert.Equal(8, highlights.OutlineDirections.Length);
        highlights.Configure(new(Player, Selected: [.. Enumerable.Range(1, 60).Select(i => new EntityId((uint)i, 1))]), new(), 1);
        Assert.Equal(4, highlights.OutlineDirections.Length);
    }

    [Fact]
    public void PointerFindsTheGroupCardUnderIt()
    {
        GameplayHudLayout layout = GameplayHudLayout.Create(1920, 1080, 96);
        var groups = new CombatGroupOverviewView([Group(1, 3), Group(2, 0), Group(5, 2)], []);
        HudRect panel = layout.GroupOverviewBounds(groups);
        Assert.False(panel.IsEmpty);
        float scale = layout.GroupOverviewScale, x = panel.X + panel.Width / 2;
        Assert.Equal(-1, layout.GroupSlotAt(new(x, panel.Y + 5 * scale), groups));
        Assert.Equal(1, layout.GroupSlotAt(new(x, panel.Y + 40 * scale), groups));
        Assert.Equal(5, layout.GroupSlotAt(new(x, panel.Y + 83 * scale), groups));
        Assert.Equal(-1, layout.GroupSlotAt(new(x, panel.Bottom + 5), groups));

        static CombatGroupSummaryReadModel Group(int slot, int members) => default(CombatGroupSummaryReadModel) with
        { Slot = slot, Label = "TEST", MemberCount = members };
    }

    internal static RenderInstance Unit(uint index, PlayerId owner, Vector3 position = default, float size = 4) =>
        new(new(index, 1), new RenderTransform(position, Quaternion.Identity, new Vector3(size)), new RenderMeshHandle(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, index)
        {
            Selectable = new(owner, ControllableEntityCategory.Unit),
            UnitFeature = new(UnitIds.MainBattleTank, UnitPresentationDamageState.Intact)
        };
}

[Collection("Native scene output")]
public sealed class UnitHighlightNativeTests
{
    private const int Width = 320, Height = 200;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenUnitsShowTheirTeamColorAndOutlinesKeepTheirWidth(bool linearScene)
    {
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE Unit Highlights", Width, Height));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window,
            new() { ForceSoftwareAdapter = true, EnableVSync = false, EnableDebugLayer = false });
        if (linearScene) graphics.ConfigureSceneOutput(new(true, 1.15f, true));
        using var renderer = new SimpleInstanceRenderer(graphics, unitHighlights: true);
        var player = new PlayerId(1);

        // A wall between the camera and the unit hides it completely.
        var camera = new RtsCamera(new() { InitialDistance = 80 });
        Vector3 toCamera = Vector3.Normalize(camera.Position - camera.Target);
        RenderInstance unit = UnitHighlightTests.Unit(1, player, camera.Target, 6);
        RenderInstance wall = unit with
        {
            Entity = new(2, 1), DebugIdentity = 2, Selectable = default, UnitFeature = default,
            Transform = new(camera.Target + toCamera * 25, Quaternion.Identity, new Vector3(18))
        };
        byte[] off = Capture(new(player), new() { UnitHighlights = UnitHighlightMode.Off }, unit, wall);
        byte[] own = Capture(new(player), new(), unit, wall);
        byte[] enemy = Capture(new(new PlayerId(2)), new(), unit, wall);
        int center = (Height / 2 * Width + Width / 2) * 4;
        AssertColor(own, 87, 209, 235);
        AssertColor(enemy, 242, 77, 51);
        Assert.NotEqual(off.AsSpan(center, 3).ToArray(), own.AsSpan(center, 3).ToArray());
        // The wall around the hidden unit is unchanged.
        Assert.Equal(off.AsSpan(0, 4).ToArray(), own.AsSpan(0, 4).ToArray());
        Assert.Equal(off, Capture(new(player), new() { UnitHighlights = UnitHighlightMode.SelectedOnly }, unit, wall));

        // A visible unit is not tinted. Only its outline differs, equally wide near and far.
        int near = OutlinePixels(60), far = OutlinePixels(160);
        Assert.InRange(near, 2, 12);
        Assert.InRange(far, near - 3, near + 3);

        int OutlinePixels(float distance)
        {
            camera.ApplyState(camera.CaptureState() with { Distance = distance });
            Assert.Equal(Capture(new(player), new() { UnitHighlights = UnitHighlightMode.Off }, unit), Capture(new(player), new(), unit));
            byte[] plain = Capture(new(player), new() { UnitHighlights = UnitHighlightMode.Off }, unit);
            byte[] outlined = Capture(new(player, Selected: [unit.Entity]), new(), unit);
            int changed = 0;
            for (int x = 0; x < Width; x++)
            {
                int pixel = (Height / 2 * Width + x) * 4;
                if (!plain.AsSpan(pixel, 3).SequenceEqual(outlined.AsSpan(pixel, 3))) changed++;
            }
            return changed;
        }

        void AssertColor(byte[] pixels, int red, int green, int blue)
        {
            Assert.InRange(pixels[center], red - 2, red + 2);
            Assert.InRange(pixels[center + 1], green - 2, green + 2);
            Assert.InRange(pixels[center + 2], blue - 2, blue + 2);
        }

        byte[] Capture(UnitHighlightView view, TacticalDisplaySettings settings, params RenderInstance[] instances)
        {
            var snapshots = new PresentationSnapshotBuffer();
            snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
            var world = new RenderWorld();
            world.Update(snapshots);
            renderer.ConfigureHighlights(view, settings, 1);
            return graphics.CaptureFrame(GraphicsColor.ForgeLineClear, context => renderer.Render(context, camera, world, 1));
        }
    }
}
