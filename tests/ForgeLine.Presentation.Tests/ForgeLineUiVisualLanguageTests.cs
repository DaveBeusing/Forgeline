using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ForgeLineUiVisualLanguageTests
{
    [Fact]
    public void FrontendAndHudUseOneCommandPalette()
    {
        Assert.Equal(ForgeLineUiPalette.Surface, GameplayHudVisualStyle.PanelBackground);
        Assert.Equal(ForgeLineUiPalette.SurfaceRaised, GameplayHudVisualStyle.PanelRaised);
        Assert.Equal(ForgeLineUiPalette.SurfaceActive, GameplayHudVisualStyle.PanelSelected);
        Assert.Equal(ForgeLineUiPalette.Accent, GameplayHudVisualStyle.Focus);
        Assert.Equal(ForgeLineUiPalette.TextPrimary, GameplayHudVisualStyle.TextPrimary);
        Assert.Equal(ForgeLineUiPalette.Warning, GameplayHudVisualStyle.Warning);
        Assert.Equal(ForgeLineUiPalette.Critical, GameplayHudVisualStyle.Critical);
    }

    [Fact]
    public void CommandSurfaceForegroundsRemainLegible()
    {
        Assert.True(Contrast(ForgeLineUiPalette.TextPrimary, ForgeLineUiPalette.SurfaceRaised) >= 7f);
        Assert.True(Contrast(ForgeLineUiPalette.TextSecondary, ForgeLineUiPalette.Surface) >= 4.5f);
        Assert.True(Contrast(ForgeLineUiPalette.Accent, ForgeLineUiPalette.SurfaceActive) >= 4.5f);
        Assert.True(Contrast(ForgeLineUiPalette.TextMuted, ForgeLineUiPalette.Background) >= 4.5f);
    }

    [Fact]
    public void SelectionIsNotConveyedByColorAlone()
    {
        HudStateVisual selected = GameplayHudVisualStyle.ResolveItemState(
            selected: true, hovered: false, pressed: false, enabled: true);
        HudStateVisual disabled = GameplayHudVisualStyle.ResolveItemState(
            selected: false, hovered: false, pressed: false, enabled: false);

        Assert.Equal(HudStatePattern.LeftRail, selected.Pattern);
        Assert.Equal(HudStatePattern.DoubleRail, disabled.Pattern);
        Assert.NotEqual(selected.Fill, disabled.Fill);
    }

    [Fact]
    public void PaletteMatchesTheDesignRules()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "docs/military-interface/tokens.json")));
        JsonElement colors = document.RootElement.GetProperty("colors");
        foreach (var (name, color) in new[]
        {
            ("glass", ForgeLineUiPalette.Background), ("panel", ForgeLineUiPalette.Surface), ("raised", ForgeLineUiPalette.SurfaceRaised),
            ("line", ForgeLineUiPalette.Border), ("edge", ForgeLineUiPalette.Edge), ("text", ForgeLineUiPalette.TextPrimary),
            ("text", ForgeLineUiPalette.Accent), ("textSecondary", ForgeLineUiPalette.TextSecondary), ("textBlocked", ForgeLineUiPalette.TextDisabled),
            ("own", ForgeLineUiPalette.Own), ("enemy", ForgeLineUiPalette.Enemy), ("neutral", ForgeLineUiPalette.Neutral),
            ("unknown", ForgeLineUiPalette.Unknown), ("ready", ForgeLineUiPalette.Ready), ("caution", ForgeLineUiPalette.Warning),
            ("warning", ForgeLineUiPalette.Critical)
        })
        {
            int value = int.Parse(colors.GetProperty(name).GetString()!.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.InRange(color.X * 255, (value >> 16 & 255) - 1, (value >> 16 & 255) + 1);
            Assert.InRange(color.Y * 255, (value >> 8 & 255) - 1, (value >> 8 & 255) + 1);
            Assert.InRange(color.Z * 255, (value & 255) - 1, (value & 255) + 1);
        }
        Assert.True(Contrast(ForgeLineUiPalette.TextInverse, ForgeLineUiPalette.Accent) >= 7f);
    }

    [Theory]
    [InlineData(float.NaN, 1)]
    [InlineData(.667f, 1)]
    [InlineData(1.333f, 1.333f)]
    [InlineData(2, 2)]
    [InlineData(9, 4)]
    public void FramesGrowWithTheInterfaceButKeepAFullLine(float scale, float expected) =>
        Assert.Equal(expected, GameplayHudSkin.FrameScale(scale));

    [Fact]
    public void BarScaleMarksStayBelowTheBarAndTheLimitCrossesIt()
    {
        var bar = new HudRect(100, 50, 200, 3);
        var tick = GameplayHudVisualStyle.ScaleMark(bar, .5, 1);
        var limit = GameplayHudVisualStyle.ScaleMark(bar, .25, 2);
        Assert.Equal(200, tick.X); Assert.True(tick.Y > bar.Bottom);
        Assert.Equal(150, limit.X); Assert.True(limit.Y < bar.Y && limit.Bottom > bar.Bottom);
    }

    private static string Root()
    { for (var p = new DirectoryInfo(AppContext.BaseDirectory); p is not null; p = p.Parent) if (File.Exists(Path.Combine(p.FullName, "ForgeLine.sln"))) return p.FullName; throw new DirectoryNotFoundException(); }

    private static float Contrast(Vector4 first, Vector4 second)
    {
        float firstLuminance = Luminance(first);
        float secondLuminance = Luminance(second);
        return (MathF.Max(firstLuminance, secondLuminance) + 0.05f) /
               (MathF.Min(firstLuminance, secondLuminance) + 0.05f);
    }

    private static float Luminance(Vector4 color) =>
        0.2126f * Linearize(color.X) +
        0.7152f * Linearize(color.Y) +
        0.0722f * Linearize(color.Z);

    private static float Linearize(float channel) =>
        channel <= 0.04045f
            ? channel / 12.92f
            : MathF.Pow((channel + 0.055f) / 1.055f, 2.4f);
}
