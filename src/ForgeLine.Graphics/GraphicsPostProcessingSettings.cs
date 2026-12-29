using System.Text.Json.Serialization;

namespace ForgeLine.Graphics;

/// <summary>Low and High smooth edges within one picture. Temporal also uses the pictures before it.</summary>
public enum AntialiasingMode { Disabled, Low, High, Temporal }

public readonly record struct GraphicsPostProcessingSettings
{
    public GraphicsPostProcessingSettings() { }
    public AntialiasingMode Antialiasing { get; init; }
    public float WhiteBalance { get; init; }
    public float Tint { get; init; }
    public float Contrast { get; init; } = 1;
    public float Saturation { get; init; } = 1;
    /// <summary>Comes with the time of day, not from the player's settings, and is therefore never saved with them.</summary>
    [JsonIgnore] public GraphicsColorLook Look { get; init; } = GraphicsColorLook.Neutral;
    /// <summary>
    /// Finishes the picture in several steps: with glow, a slowly adapting exposure and finer color steps. Otherwise a single
    /// pass does everything else, which costs less.
    /// </summary>
    [JsonIgnore] public bool InSteps { get; init; }
    /// <summary>How much bright light spreads, from zero to one. Only with <see cref="InSteps"/>.</summary>
    [JsonIgnore] public float Glow { get; init; } = .5f;
    /// <summary>How crisp the picture is, from zero to one.</summary>
    [JsonIgnore] public float Sharpness { get; init; } = .5f;
    public static GraphicsPostProcessingSettings Neutral => new();
    public bool Temporal => Antialiasing == AntialiasingMode.Temporal;
    public float EdgeBlend => Antialiasing switch { AntialiasingMode.Low => .2f, AntialiasingMode.High => .3f, _ => 0 };
    /// <summary>
    /// Only for the calm but soft picture of the temporal mode. It is never zero there, because the single pass also takes
    /// from it that the picture is shifted.
    /// </summary>
    public float Sharpening => Temporal ? MathF.Max(.7f * Sharpness, .001f) : 0;
    /// <summary>The same for the finish in several steps. Without the temporal mode the picture is not soft and needs less.</summary>
    internal float DetailStrength => (Temporal ? .7f : .3f) * Sharpness;
    internal float GlowStrength => .9f * Glow;
    public void Validate()
    {
        if (!Enum.IsDefined(Antialiasing)) throw new ArgumentOutOfRangeException(nameof(Antialiasing));
        Require(WhiteBalance, -.1f, .1f, nameof(WhiteBalance));
        Require(Tint, -.1f, .1f, nameof(Tint));
        Require(Contrast, .95f, 1.08f, nameof(Contrast));
        Require(Saturation, .95f, 1.05f, nameof(Saturation));
        Require(Glow, 0, 1, nameof(Glow));
        Require(Sharpness, 0, 1, nameof(Sharpness));
        Look.Validate();
    }
    private static void Require(float value, float minimum, float maximum, string name)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name);
    }
}

public readonly record struct GraphicsPostProcessingDiagnostics(bool Supported, AntialiasingMode Antialiasing,
    float ResolutionScale, int SceneTargets, long ScenePayloadBytes, int IntermediateTargets,
    int HistoryTargets, int MaximumSceneSamples, ulong GpuSubmissionFence, double? GpuMilliseconds)
{
    /// <summary>Memory of glow, color table, colored picture and lit air. Zero while a single pass finishes the picture.</summary>
    public long FinishBytes { get; init; }
}
