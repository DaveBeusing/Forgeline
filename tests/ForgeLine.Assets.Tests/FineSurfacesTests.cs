using Xunit;

namespace ForgeLine.Assets.Tests;

public sealed class FineSurfacesTests
{
    [Fact]
    public void EveryLetterNamesOneSurfaceAndEverySurfaceHasATexture()
    {
        Assert.Equal([FineSurface.None, FineSurface.Paint, FineSurface.Metal, FineSurface.Concrete,
            FineSurface.Brick, FineSurface.Wood, FineSurface.Fabric, FineSurface.Rubber,
            .. new FineSurface[8]], FineSurfaces.Parse(["-pmc", "bwfr", "----", "----"]));
        Assert.Equal(7, FineSurfaces.Textures.Count);
        Assert.Equal("texture.world.surface.brick", FineSurfaces.TextureOf(FineSurface.Brick).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => FineSurfaces.TextureOf(FineSurface.None));
    }

    [Theory]
    [InlineData("pp", "p")]
    [InlineData("ppp", "ppp", "ppp")]
    [InlineData("px", "pp")]
    [InlineData]
    public void AnUnevenOrUnknownPlanFailsClearly(params string[] rows) => Assert.Throws<InvalidDataException>(() => FineSurfaces.Parse(rows));

    [Fact]
    public void PaintNeedsTheMetalBelowItAndAnEmptyPlanNeedsNothing()
    {
        Assert.Equal([FineSurfaces.TextureOf(FineSurface.Paint), FineSurfaces.TextureOf(FineSurface.Metal)], FineSurfaces.TexturesOf(FineSurfaces.Parse(["p"])));
        Assert.Empty(FineSurfaces.TexturesOf(FineSurfaces.Parse(["--", "--"])));
        Assert.Empty(FineSurfaces.TexturesOf([]));
    }

    [Fact]
    public void AMaterialReadsItsPlan()
    {
        Assert.Empty(RuntimeMaterialData.FromPayload("{}"u8).Surfaces);
        Assert.Equal([FineSurface.Concrete, FineSurface.None, FineSurface.Wood, FineSurface.Wood],
            RuntimeMaterialData.FromPayload("""{ "fineSurfaces": ["c-", "ww"] }"""u8).Surfaces);
        Assert.Throws<InvalidDataException>(() => RuntimeMaterialData.FromPayload("""{ "fineSurfaces": "p" }"""u8));
        Assert.Throws<InvalidDataException>(() => RuntimeMaterialData.FromPayload("""{ "fineSurfaces": [1] }"""u8));
    }
}
