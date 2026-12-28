using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class WeaponGalleryPrimingTests
{
    [Theory]
    [InlineData(VisualReferenceSceneKind.BattleOpenField, .1)]
    [InlineData(VisualReferenceSceneKind.IndustrialBase, .1)]
    [InlineData(VisualReferenceSceneKind.WeaponEffectsGalleryV1, 0)]
    public void WeaponGalleryPreservesItsShortFlashPhaseWithoutChangingCanonicalPriming(VisualReferenceSceneKind kind, double step)
    {
        Assert.Equal(step, ReferenceFixtureRecipe.ParticlePrimingStepSecondsFor(kind));
    }
}
