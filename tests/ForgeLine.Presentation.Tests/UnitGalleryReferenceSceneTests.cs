using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class UnitGalleryReferenceSceneTests
{
    [Fact]
    public void EveryUnitStandsNextToItsWreck()
    {
        TerrainWorld terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        VisualReferenceScene scene = VisualReferenceScene.Create(VisualReferenceSceneKind.UnitGallery, terrain);
        RenderInstance[] near = [.. scene.Snapshot.Instances.ToArray().Where(instance =>
            instance.UnitFeature.IsSpecified && Vector3.Distance(instance.Transform.Position, scene.Target) < 100)];
        foreach (UnitDefinition unit in CentralDivideScenario.CreateContent().Units.Definitions)
        {
            Assert.Contains(near, instance => instance.UnitFeature.Unit == unit.Id && !Wreck(instance));
            Assert.Contains(near, instance => instance.UnitFeature.Unit == unit.Id && Wreck(instance));
        }

        static bool Wreck(RenderInstance instance) => instance.UnitFeature.DamageState == UnitPresentationDamageState.Wreck;
    }
}
