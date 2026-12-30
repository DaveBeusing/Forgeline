namespace ForgeLine.Graphics;

/// <summary>Output for displays that show more brightness than ordinary white.</summary>
/// <param name="Enabled">Use the wide range as soon as the display and Windows offer it.</param>
/// <param name="PeakNits">Brightest light of the picture, or zero for what the display reports.</param>
/// <param name="InterfaceNits">Brightness of white in the interface.</param>
public readonly record struct GraphicsHdrSettings(bool Enabled, float PeakNits = 0, float InterfaceNits = GraphicsHdrSettings.PaperWhite)
{
    /// <summary>White of the ordinary picture on a display with a wide range, as recommended for broadcasting.</summary>
    public const float PaperWhite = 203;
    public const float LowestPeak = 300, HighestPeak = 10_000;

    public void Validate()
    {
        if (!float.IsFinite(PeakNits) || PeakNits != 0 && PeakNits is < LowestPeak or > HighestPeak) throw new ArgumentOutOfRangeException(nameof(PeakNits));
        if (!Enabled && InterfaceNits == 0) return;
        if (!float.IsFinite(InterfaceNits) || InterfaceNits is < 80 or > 500) throw new ArgumentOutOfRangeException(nameof(InterfaceNits));
    }
}

public enum GraphicsHdrState : byte
{
    /// <summary>Not asked yet.</summary>
    Unknown,
    /// <summary>The display has the wide range switched on in Windows.</summary>
    Available,
    /// <summary>The display shows the ordinary range, or its wide range is off in Windows.</summary>
    OffInWindows,
    /// <summary>The driver does not accept such pictures.</summary>
    NotSupported
}

/// <summary>What the display with the window can show.</summary>
/// <param name="Active">The pictures on the display use the wide range now.</param>
/// <param name="PeakNits">Brightest small area that the display reports, or zero.</param>
public readonly record struct GraphicsDisplay(GraphicsHdrState Hdr, bool Active, float PeakNits, float LowestNits)
{
    /// <summary>Displays may report nothing or nonsense. Then a common value has to do.</summary>
    internal float UsablePeak => PeakNits is >= GraphicsHdrSettings.LowestPeak and <= GraphicsHdrSettings.HighestPeak ? PeakNits : 1000;
}

/// <summary>Part of the window with the picture that helps to set the brightest light, in pixels.</summary>
public readonly record struct GraphicsHdrCalibration(int X, int Y, int Width, int Height);
