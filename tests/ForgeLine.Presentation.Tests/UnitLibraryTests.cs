using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Game;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitLibraryTests
{
    private static readonly UnitDefinition[] Units = [.. DirectorateContent.CreateUnitCatalog().Definitions];

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryUnitIsDescribedWithoutAnEntryOfItsOwn(string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            foreach (UnitDefinition unit in Units)
            {
                FrontendPanelView panel = UnitLibraryText.Panel(unit);
                Assert.Equal(UnitLibraryText.Name(unit), panel.Title);
                Assert.All(panel.Lines, static line => Assert.False(string.IsNullOrWhiteSpace(line.Value)));
                // Somebody has to bring or build it, and research that is needed has a name.
                Assert.True(UnitLibraryText.Factory(unit) is not null || UnitLibraryText.Carrier(unit) is not null, unit.Key);
                Assert.Equal(unit.RequiredTechnologyCapability.IsSpecified, UnitLibraryText.Research(unit) is not null);
                // The words of a line over the whole panel, which has room for 600 points at this size.
                Assert.All(panel.Lines.Where(static line => line.Label.Length == 0), static line => Assert.True(UiFontMetrics.Default.Wrap(line.Value, 400, 16).Length <= 3, line.Value));
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void AirDefenceIsGoodAgainstAircraftAndEverythingThatFliesFearsIt()
    {
        var names = Units.ToDictionary(static unit => unit.DisplayName);
        foreach (UnitDefinition unit in Units)
        {
            UnitFacts facts = UnitFacts.Of(unit);
            if (UnitGroups.Of(unit) is UnitGroup.Drone or UnitGroup.Helicopter or UnitGroup.Aircraft)
                Assert.All(facts.WeakAgainst, name => Assert.True(names[name].Roles.Has(UnitRole.AirDefence)));
            if (!unit.Roles.Has(UnitRole.AirDefence)) continue;
            Assert.NotEmpty(facts.GoodAgainst);
            Assert.All(facts.GoodAgainst, name => Assert.NotNull(names[name].Flight));
        }
    }

    [Fact]
    public void AModelStaysInItsPlaceWhileItTurnsAndOnlyItsNearSidesAreDrawn()
    {
        // A block of 2 x 1 x 4 meters with its faces turned outward.
        Vector3[] block = [.. from axis in Enumerable.Range(0, 3) from side in new[] { -1, 1 } from corner in Face(axis, side) select corner * new Vector3(1, .5f, 2)];
        var model = new UnitModelPicture.Model(block, MathF.Sqrt(5), .5f);
        var place = new FrontendRegion(100, 50, 300, 200);
        for (float yaw = .1f; yaw < MathF.Tau; yaw += .7f)
        {
            var triangles = UnitModelPicture.Triangles(model, yaw, place, 800, 400);
            // From above, a block shows its top and two of its sides.
            Assert.Equal(3 * 2 * 3, triangles.Length);
            Assert.All(triangles, corner =>
            {
                Assert.InRange((corner.Position.X + 1) * 400, place.X, place.Right);
                Assert.InRange((1 - corner.Position.Y) * 200, place.Y, place.Bottom);
            });
        }

        static Vector3[] Face(int axis, int side)
        {
            Vector3 Corner(float u, float v) => axis switch { 0 => new(side, u, v), 1 => new(v, side, u), _ => new(u, v, side) };
            Vector3 a = Corner(-1, -1), b = Corner(1, -1), c = Corner(1, 1), d = Corner(-1, 1);
            return side > 0 ? [a, b, c, a, c, d] : [a, c, b, a, d, c];
        }
    }
}
