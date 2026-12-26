using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitContrastReferenceSceneTests
{
    [Fact]
    public void BothSidesStandOnEveryGround()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.UnitContrast, terrain);
        TerrainPresentationProfile profile = scene.ResolveTerrainProfile(TerrainPresentationProfile.CreateCentralDivide());
        var shown = new HashSet<(TerrainMaterialSlot Ground, bool Own, UnitId Unit)>();
        var weights = new float[TerrainPresentationProfile.MaterialSlotCount];
        foreach (RenderInstance instance in scene.Snapshot.Instances)
        {
            if (!instance.UnitFeature.IsSpecified) continue;
            var position = instance.Transform.Position;
            Assert.True(terrain.TrySampleNormal(position.X, position.Z, out var normal));
            profile.CalculateMaterialWeights(position, normal, weights);
            int slot = Array.FindIndex(weights, weight => weight > .9f);
            if (slot >= 0) shown.Add(((TerrainMaterialSlot)slot, instance.Selectable.Owner == new PlayerId(1), instance.UnitFeature.Unit));
        }
        foreach (TerrainMaterialSlot ground in UnitContrastReferenceScene.Grounds)
        foreach (UnitId unit in UnitContrastReferenceScene.Units)
        {
            Assert.Contains((ground, true, unit), shown);
            Assert.Contains((ground, false, unit), shown);
        }
        Assert.True(scene.Overlay!.Draw.Lines.IsEmpty);
    }
}
