using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitContrastMeasurementTests
{
    private const int Width = 200, Height = 100;
    // The unit fills a tenth of the picture's width in its middle.
    private static readonly AxisAlignedBounds Unit = new(new(-.1f, -.2f, 0), new(.1f, .2f, .5f));

    [Fact]
    public void DarkerUnitsHaveNegativeLightnessAndEqualColorsHaveNoContrast()
    {
        UnitContrast same = Measure(static _ => 120), dark = Measure(static _ => 60), bright = Measure(static _ => 200);
        Assert.Equal(1, same.Units);
        Assert.InRange(MathF.Abs(same.Lightness) + same.Color, 0, .01f);
        Assert.InRange(dark.Lightness, -30, -20);
        Assert.InRange(bright.Lightness, 25, 35);
        Assert.Equal(-dark.Lightness, dark.Color, .5f);
        Assert.Equal(dark.Color, dark.WeakestColor);
    }

    [Fact]
    public void ABrightRimOnADarkHullCounts()
    {
        UnitContrast mixed = Measure(static x => x % 2 == 0 ? 60 : 180);
        Assert.InRange(MathF.Abs(mixed.Lightness), 0, 8);
        Assert.InRange(mixed.Color, 20, 30);
    }

    [Fact]
    public void CoveredAndCutOffUnitsAreLeftOut()
    {
        byte[] picture = Picture(static _ => 60);
        Assert.Empty(UnitContrastMeasurement.Measure(picture, Width, Height, Matrix4x4.Identity, [("Grass", Unit)], [(90, 40, 100, 50)]));
        Assert.Empty(UnitContrastMeasurement.Measure(picture, Width, Height, Matrix4x4.CreateTranslation(.95f, 0, 0), [("Grass", Unit)], []));
        Assert.Throws<ArgumentException>(() => UnitContrastMeasurement.Measure(picture, Width, Height + 1, Matrix4x4.Identity, [], []));
    }

    [Fact]
    public void LabMatchesKnownColors()
    {
        Assert.InRange(Vector3.Distance(UnitContrastMeasurement.ToLab(Vector3.One), new(100, 0, 0)), 0, .1f);
        Assert.InRange(Vector3.Distance(UnitContrastMeasurement.ToLab(Vector3.UnitX), new(53.2f, 80.1f, 67.2f)), 0, .3f);
    }

    private static UnitContrast Measure(Func<int, int> unit) =>
        Assert.Single(UnitContrastMeasurement.Measure(Picture(unit), Width, Height, Matrix4x4.Identity, [("Grass", Unit)], []));

    private static byte[] Picture(Func<int, int> unit)
    {
        byte[] rgba = new byte[Width * Height * 4];
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++)
        {
            byte value = (byte)(x is >= 90 and < 110 && y is >= 40 and < 60 ? unit(x) : 120);
            rgba.AsSpan((y * Width + x) * 4, 4).Fill(value);
        }
        return rgba;
    }
}
