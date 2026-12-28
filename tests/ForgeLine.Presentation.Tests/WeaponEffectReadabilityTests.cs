using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WeaponEffectReadabilityTests
{
    [Theory]
    [InlineData("material.earth", ImpactSurface.Earth)]
    [InlineData("material.world.sand", ImpactSurface.Sand)]
    [InlineData("material.world.snow", ImpactSurface.Snow)]
    [InlineData("material.world.concrete", ImpactSurface.Concrete)]
    [InlineData("material.settlement.brick", ImpactSurface.Brick)]
    [InlineData("material.settlement.wood", ImpactSurface.Wood)]
    [InlineData("material.unit.metal", ImpactSurface.Metal)]
    [InlineData("material.world.water", ImpactSurface.Water)]
    [InlineData("material.unknown", ImpactSurface.Earth)]
    [InlineData(null, ImpactSurface.Earth)]
    public void KnownMaterialsKeepTheirSurfaceAndUnknownContentIsEarth(string? material, ImpactSurface expected) =>
        Assert.Equal(expected, ImpactSurfaces.FromMaterial(material));

    [Theory]
    [InlineData(ImpactSurface.Sand)]
    [InlineData(ImpactSurface.Snow)]
    public void BiomesCanAuthorImpactSurfacesWithoutChangingTerrainSlotIds(ImpactSurface surface)
    {
        var profile = new TerrainPresentationProfile([new TerrainMaterialDefinition(TerrainMaterialSlot.Dirt,
            "material.test.ground", Vector3.One, .9f, 0) { ImpactSurface = surface }]);
        Assert.Equal(surface, ImpactSurfaces.FromTerrain(profile, Vector3.Zero, Vector3.UnitY));
        Assert.Equal(VfxEffectKind.ImpactDirt, ImpactSurfaces.Effect((ImpactSurface)999));
        Assert.Equal(8, TerrainPresentationProfile.MaterialSlotCount);
    }

    [Theory]
    [InlineData("house_log", ImpactSurface.Wood)]
    [InlineData("house_cottage", ImpactSurface.Brick)]
    [InlineData("apartment_long", ImpactSurface.Concrete)]
    [InlineData("hall_store", ImpactSurface.Metal)]
    public void SettlementModelMetadataSelectsTheVisibleImpactMaterial(string name, ImpactSurface expected) =>
        Assert.Equal(expected, ImpactSurfaces.FromSettlementModel(Assert.Single(SettlementCatalog.Models, x => x.Name == name)));

    [Fact]
    public void UnknownSettlementModelDoesNotInventBrick() => Assert.Equal(ImpactSurface.Earth,
        ImpactSurfaces.FromSettlementModel(new("unrecognized_building", SettlementRole.Building, 1000, 1000, 1000)));

    [Theory]
    [InlineData(TargetClass.ArmoredVehicle, "material.unknown", ImpactSurface.Metal)]
    [InlineData(TargetClass.LightVehicle, "material.unknown", ImpactSurface.Metal)]
    [InlineData(TargetClass.Structure, "material.unknown", ImpactSurface.Earth)]
    [InlineData(TargetClass.Structure, null, ImpactSurface.Concrete)]
    [InlineData(TargetClass.Structure, "material.world.wood", ImpactSurface.Wood)]
    public void KnownVehicleClassTakesPriorityAndUnknownMaterialStillFallsBackToEarth(TargetClass target, string? material, ImpactSurface expected) =>
        Assert.Equal(expected, ImpactSurfaces.FromKnownTarget(target, material));

    [Fact]
    public void AllEightSurfaceEffectsAndFourMuzzleFamiliesRemainDistinctAndBounded()
    {
        Assert.Equal(8, Enum.GetValues<ImpactSurface>().Select(ImpactSurfaces.Effect).Distinct().Count());
        VfxEffectKind[] muzzles = [VfxEffectKind.MuzzleInfantry, VfxEffectKind.MuzzleMachineGun, VfxEffectKind.MuzzleTankCannon, VfxEffectKind.MuzzleArtillery];
        var shapes = muzzles.Select(x => ParticleEffectDefinitions.All[(int)x].Layers[0]).ToArray();
        Assert.Equal(4, shapes.Select(x => (x.Descriptor.Count, x.Descriptor.RadiusMeters, x.Descriptor.LifetimeSeconds, x.Tint)).Distinct().Count());
        Assert.All(muzzles, kind => Assert.Contains(ParticleEffectDefinitions.All[(int)kind].Layers, layer => layer.Descriptor.Visual == ParticleVisualKind.Smoke));
        foreach (var surface in Enum.GetValues<ImpactSurface>())
            Assert.All(ParticleEffectDefinitions.All[(int)ImpactSurfaces.Effect(surface)].Layers, layer => layer.Descriptor.Validate());
        var ricochet = ParticleEffectDefinitions.All[(int)VfxEffectKind.ArmorRicochet].Layers;
        var penetration = ParticleEffectDefinitions.All[(int)VfxEffectKind.ArmorPenetration].Layers;
        Assert.Equal(ParticleVisualKind.Spark, ricochet[0].Descriptor.Visual);
        Assert.Equal(ParticleVisualKind.Flash, penetration[0].Descriptor.Visual);
        Assert.Equal(VfxEffectKind.ArmorRicochet, VfxPresentationCatalog.ResolveArmorResult(new(ArmorZone.Front, 100, 25, 100, 25)));
        Assert.Equal(VfxEffectKind.ArmorPenetration, VfxPresentationCatalog.ResolveArmorResult(new(ArmorZone.Front, 100, 26, 100, 26)));
        Assert.False(VfxPresentationCatalog.ShouldRender(VfxEffectKind.EjectedCasing, 120));
        Assert.True(VfxPresentationCatalog.ShouldRender(VfxEffectKind.EjectedCasing, 40));
        Assert.True(ParticleEmitterDescriptor.TryResolve(VfxEffectKind.EjectedCasing, out var casing));
        Assert.Equal(ParticleVisualKind.Casing, casing.Visual);
        Assert.True(casing.InitialVelocity(0, .5f, Quaternion.Identity).X > 0);
        Assert.True(casing.Gravity < 0);
    }

    [Fact]
    public void ReservedEffectIdDoesNotShortenTheAvailabilityOrDefinitionArrays()
    {
        int size = Enum.GetValues<VfxEffectKind>().Max(x => (int)x) + 1;
        Assert.Equal(size, ParticleEffectDefinitions.All.Length);
        Assert.Equal(Enum.IsDefined((VfxEffectKind)40), VfxPresentationCatalog.TryGet((VfxEffectKind)40, out _));
        _ = new ParticleEffectSubmission(ParticleSettings.Default, Enumerable.Repeat(true, size).ToArray());
        Assert.True(ParticleEffectDefinitions.All[(int)VfxEffectKind.EjectedCasing].Supported);
    }

    [Fact]
    public void VisibleArmorResultDoesNotPublishTheHiddenShootersIdentityDirectionOrCasings()
    {
        using var reference = WorldHoverExtractionTests.CreateScenario();
        using var scenario = WorldHoverExtractionTests.CreateScenario();
        var entities = scenario.Simulation.Entities;
        var enemy = scenario.GetBase(new PlayerId(2)).CommandCore;
        var own = scenario.GetBase(new PlayerId(1)).CommandCore;
        Vector3 visible = entities.GetComponent<WorldTransform>(own).Position;
        Vector3 hidden = entities.GetComponent<WorldTransform>(enemy).Position;
        scenario.Simulation.RegisterTickObserver(new Observer(context =>
        {
            var events = Assert.IsAssignableFrom<IList<CombatEvent>>(scenario.Services.CombatRuntime.Events);
            events.Add(new(context.Tick, CombatEventType.ShotFired, enemy, own, default, DirectorateContent.WeaponIds.MainBattleCannon, visible, 1));
            events.Add(new(context.Tick, CombatEventType.Impact, enemy, own, default, DirectorateContent.WeaponIds.MainBattleCannon, visible, 0));
            events.Add(new(context.Tick, CombatEventType.DamageApplied, enemy, own, default, DirectorateContent.WeaponIds.MainBattleCannon, visible, 0)
                { ArmorResult = new(ArmorZone.Front, 100, 0, 100, 0) });
            events.Add(new(context.Tick, CombatEventType.DamageApplied, enemy, enemy, default, DirectorateContent.WeaponIds.MainBattleCannon, hidden, 100)
                { ArmorResult = new(ArmorZone.Rear, 100, 100, 10, 100) });
        }));
        var buffer = WorldHoverExtractionTests.Observe(scenario, new());
        reference.Simulation.AdvanceOneTick();
        scenario.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out var snapshot));
        var instances = snapshot.Instances.ToArray();
        var result = Assert.Single(instances, x => x.VfxFeature.Kind == VfxEffectKind.ArmorRicochet);
        Assert.Equal(visible, result.Transform.Position);
        Assert.Equal(Quaternion.Identity, result.Transform.Rotation);
        Assert.NotEqual(enemy, result.Entity);
        Assert.DoesNotContain(instances, x => x.Entity == enemy || x.VfxFeature.Kind is VfxEffectKind.MuzzleTankCannon or VfxEffectKind.EjectedCasing or VfxEffectKind.ArmorPenetration);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(reference).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(scenario).ComputeSha256());
    }

    [Fact]
    public void WeaponGalleryPreservesTheCanonicalOpenFieldAndAddsExplicitFunctionalSamples()
    {
        var terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        var original = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, terrain);
        var gallery = VisualReferenceScene.Create(VisualReferenceSceneKind.WeaponEffectsGalleryV1, terrain);
        var unchanged = VisualReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, terrain);
        Assert.Equal(original.Fingerprint, unchanged.Fingerprint);
        Assert.Equal(original.Target, gallery.Target);
        Assert.Equal(original.Snapshot.Instances.ToArray().Where(x => !x.VfxFeature.IsSpecified), gallery.Snapshot.Instances.ToArray().Where(x => !x.VfxFeature.IsSpecified));
        Assert.Equal(original.Snapshot.InstanceCount + 22, gallery.Snapshot.InstanceCount);
        Assert.NotEqual(original.Fingerprint, gallery.Fingerprint);
        Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == VfxEffectKind.ArmorRicochet);
        Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == VfxEffectKind.ArmorPenetration);
        foreach (ImpactSurface surface in Enum.GetValues<ImpactSurface>())
            Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == ImpactSurfaces.Effect(surface));
    }

    private sealed class Observer(Action<SimulationContext> action) : ISimulationTickObserver
    { public void OnTickCompleted(SimulationContext context) => action(context); }
}
