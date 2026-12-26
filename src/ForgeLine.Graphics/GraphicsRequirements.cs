using System.Globalization;
using Vortice.Direct3D;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

/// <summary>What a graphics card must offer. There is one way to draw the game, not a second one for older cards.</summary>
internal static class GraphicsRequirements
{
    internal const FeatureLevel MinimumFeatureLevel = FeatureLevel.Level_12_0;
    internal const ResourceBindingTier MinimumBindingTier = ResourceBindingTier.Tier2;
    internal const string ReasonCode = "graphics-hardware-unsupported";

    internal static bool Meets(FeatureLevel level, ResourceBindingTier tier) => level >= MinimumFeatureLevel && tier >= MinimumBindingTier;

    internal static GraphicsDeviceException Unsupported(string adapterName, CultureInfo culture) => new(
        culture.TwoLetterISOLanguageName == "de"
            ? $"Die Grafikkarte \"{adapterName}\" ist zu alt für FORGELINE. Nötig ist eine Karte mit DirectX 12 und Feature Level 12.0. " +
              "Falls die Karte neuer ist, hilft ein aktueller Grafiktreiber."
            : $"The graphics card \"{adapterName}\" is too old for FORGELINE. A card with DirectX 12 and feature level 12.0 is required. " +
              "If the card is newer, install the current graphics driver.",
        ReasonCode);
}
