using System.Globalization;
using Vortice.Direct3D;
using Vortice.Direct3D12;
using Xunit;

namespace ForgeLine.Graphics.Tests;

public sealed class GraphicsRequirementsTests
{
    [Theory]
    [InlineData(FeatureLevel.Level_11_0, ResourceBindingTier.Tier1, false)]
    [InlineData(FeatureLevel.Level_11_1, ResourceBindingTier.Tier3, false)]
    [InlineData(FeatureLevel.Level_12_0, ResourceBindingTier.Tier1, false)]
    [InlineData(FeatureLevel.Level_12_0, ResourceBindingTier.Tier2, true)]
    [InlineData(FeatureLevel.Level_12_2, ResourceBindingTier.Tier3, true)]
    public void OldCardsAreRejected(FeatureLevel level, ResourceBindingTier tier, bool accepted) =>
        Assert.Equal(accepted, GraphicsRequirements.Meets(level, tier));

    [Theory]
    [InlineData("de-DE", "ist zu alt für FORGELINE")]
    [InlineData("en-US", "is too old for FORGELINE")]
    [InlineData("fr-FR", "is too old for FORGELINE")]
    public void TheMessageNamesTheCardAndWhatIsRequired(string culture, string expected)
    {
        GraphicsDeviceException error = GraphicsRequirements.Unsupported("Old Card 9", CultureInfo.GetCultureInfo(culture));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Contains("\"Old Card 9\"", error.Message, StringComparison.Ordinal);
        Assert.Contains("12.0", error.Message, StringComparison.Ordinal);
        Assert.Equal("graphics-hardware-unsupported", error.ReasonCode);
    }
}
