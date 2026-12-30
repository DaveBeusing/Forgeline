using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>What was measured once for a graphics card. It is kept, so every start gives the same advice.</summary>
/// <param name="Adapter">Name of the graphics card.</param>
/// <param name="Teraflops">Speed in steps of about 40 percent. Zero if it could not be measured.</param>
public readonly record struct MachineMeasurement(string Adapter, float Teraflops, ulong VideoMemoryBytes)
{
    public static MachineMeasurement From(GraphicsDeviceInfo device, float? teraflops)
    {
        ArgumentNullException.ThrowIfNull(device);
        // Two steps for each doubling. Finer differences between two measurements mean nothing.
        float coarse = teraflops is > 0 and var value ? MathF.Pow(2, MathF.Round(MathF.Log2(value) * 2) / 2) : 0;
        return new(device.AdapterName, coarse, device.DedicatedVideoMemoryBytes);
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Adapter) || Adapter.Length > 256) throw new InvalidDataException("The measured graphics card has no name.");
        if (!float.IsFinite(Teraflops) || Teraflops < 0) throw new InvalidDataException("The measured speed is invalid.");
    }
}

/// <summary>Settings that suit a graphics card and a display.</summary>
/// <param name="ResolutionScale">Null for what the level brings with it.</param>
/// <param name="FrameLimit">One of <see cref="FramePresentationSettings.FrameLimits"/>. Zero for no limit.</param>
public readonly record struct GraphicsAdvice(RenderQuality Quality, float? ResolutionScale, int FrameLimit)
{
    private const double FullHdPixels = 1920 * 1080;
    private const ulong Gigabyte = 1UL << 30;

    /// <summary>Speed for 60 pictures per second of a large battle in 1920 × 1080, and the memory of the graphics card that a level needs.</summary>
    internal static (float Teraflops, ulong Memory) Needs(RenderQuality quality) => quality switch
    {
        RenderQuality.Ultra => (16, 7 * Gigabyte),
        RenderQuality.High => (8, 5 * Gigabyte),
        RenderQuality.Medium => (3, 3 * Gigabyte),
        _ => (0, 0)
    };

    public static GraphicsAdvice For(in MachineMeasurement machine, int width, int height, int refreshRate)
    {
        double pixels = Math.Max(1.0, (double)width * height);
        for (RenderQuality quality = RenderQuality.Ultra; quality > RenderQuality.Low; quality--)
        {
            (float teraflops, ulong memory) = Needs(quality);
            if (machine.VideoMemoryBytes < memory) continue;
            foreach (float scale in (ReadOnlySpan<float>)[1, .75f, .67f])
            {
                double drawn = pixels * scale * scale;
                // A smaller world is only good advice while it still has as many pixels as a common display.
                if (scale < 1 && drawn < FullHdPixels * .95) break;
                if (machine.Teraflops >= teraflops * Math.Max(.5, drawn / FullHdPixels)) return new(quality, scale < 1 ? scale : null, Limit(quality, refreshRate));
            }
        }
        return new(RenderQuality.Low, null, Limit(RenderQuality.Low, refreshRate));
    }

    // Vertical sync already limits a display with 60 Hz. More pictures than the slower levels are made for only cost power.
    private static int Limit(RenderQuality quality, int refreshRate)
    {
        if (refreshRate <= 75) return 0;
        int most = quality switch { RenderQuality.Low => 60, RenderQuality.Medium => 90, _ => refreshRate - 1 };
        return FramePresentationSettings.FrameLimits.Where(limit => limit <= most && limit < refreshRate).Max();
    }

    /// <summary>The settings with this advice. Exposure, color and weather stay as they are.</summary>
    public RenderQualitySettings Apply(in RenderQualitySettings settings) => new()
    {
        Quality = Quality, ResolutionScale = ResolutionScale, ColorGrade = settings.ColorGrade, Environment = settings.Environment,
        Vegetation = settings.Vegetation, TerrainResidency = settings.TerrainResidency, OverloadRelief = settings.OverloadRelief
    };
}
