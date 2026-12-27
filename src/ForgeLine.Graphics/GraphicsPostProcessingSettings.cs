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
    public static GraphicsPostProcessingSettings Neutral => new();
    public bool Temporal => Antialiasing == AntialiasingMode.Temporal;
    public float EdgeBlend => Antialiasing switch { AntialiasingMode.Low => .2f, AntialiasingMode.High => .3f, _ => 0 };
    /// <summary>Only for the calm but soft picture of the temporal mode.</summary>
    public float Sharpening => Temporal ? .35f : 0;
    public void Validate()
    {
        if (!Enum.IsDefined(Antialiasing)) throw new ArgumentOutOfRangeException(nameof(Antialiasing));
        Require(WhiteBalance, -.1f, .1f, nameof(WhiteBalance));
        Require(Tint, -.1f, .1f, nameof(Tint));
        Require(Contrast, .95f, 1.08f, nameof(Contrast));
        Require(Saturation, .95f, 1.05f, nameof(Saturation));
        Look.Validate();
    }
    private static void Require(float value, float minimum, float maximum, string name)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum) throw new ArgumentOutOfRangeException(name);
    }
}

public readonly record struct GraphicsPostProcessingDiagnostics(bool Supported, AntialiasingMode Antialiasing,
    float ResolutionScale, int SceneTargets, long ScenePayloadBytes, int IntermediateTargets,
    int HistoryTargets, int MaximumSceneSamples, ulong GpuSubmissionFence, double? GpuMilliseconds);
