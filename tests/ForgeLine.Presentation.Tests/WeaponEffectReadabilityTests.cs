using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.EffectSubmission;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WeaponEffectReadabilityTests
{
    private static readonly JsonSerializerOptions FixtureOptions = new() { IncludeFields = true };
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
        // Resource fields are separately owned immutable objects. Compare their complete serialized input, not object references.
        byte[] before = JsonSerializer.SerializeToUtf8Bytes(original.Snapshot.Instances.ToArray().Where(x => !x.VfxFeature.IsSpecified).ToArray(), FixtureOptions);
        byte[] after = JsonSerializer.SerializeToUtf8Bytes(gallery.Snapshot.Instances.ToArray().Where(x => !x.VfxFeature.IsSpecified).ToArray(), FixtureOptions);
        Assert.Equal(SHA256.HashData(before), SHA256.HashData(after));
        Assert.Equal(original.Snapshot.InstanceCount + 22, gallery.Snapshot.InstanceCount);
        Assert.NotEqual(original.Fingerprint, gallery.Fingerprint);
        Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == VfxEffectKind.ArmorRicochet);
        Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == VfxEffectKind.ArmorPenetration);
        foreach (ImpactSurface surface in Enum.GetValues<ImpactSurface>())
            Assert.Contains(gallery.Snapshot.Instances.ToArray(), x => x.VfxFeature.Kind == ImpactSurfaces.Effect(surface));
    }

    [Theory]
    [InlineData(ParticleQuality.Low, 14)]
    [InlineData(ParticleQuality.Medium, 28)]
    public void WeaponGalleryPublishesAllFourMuzzleFamiliesAtTheActual120MeterCamera(ParticleQuality quality, int flashes)
    {
        var terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        var gallery = VisualReferenceScene.Create(VisualReferenceSceneKind.WeaponEffectsGalleryV1, terrain);
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(gallery.Snapshot);
        var world = new RenderWorld();
        Assert.True(world.Update(buffer));
        var camera = new RtsCamera(RtsVisualReference.CreatePictureCameraSettings(gallery.Target, RtsReferenceZoom.CloseTactical, 120));
        bool[] available = Enumerable.Repeat(true, Enum.GetValues<VfxEffectKind>().Max(x => (int)x) + 1).ToArray();
        var particles = new ParticleEffectSubmission(new(quality), available);
        // Native/owner recipes preserve the authored one-tick phase instead of advancing the flashes by .2 seconds.
        for (int repeat = 0; repeat < 3; repeat++) particles.Prepare(world, camera, 1920, 1080, 0, true);
        int admittedFlashes = 0;
        foreach (var kind in new[] { VfxEffectKind.MuzzleInfantry, VfxEffectKind.MuzzleMachineGun, VfxEffectKind.MuzzleTankCannon, VfxEffectKind.MuzzleArtillery })
        {
            var layer = ParticleEffectDefinitions.All[(int)kind].Layers[0];
            Vector3 position = gallery.Snapshot.Instances.ToArray().Single(x => x.Entity.Index >= 0xE547_0000 && x.VfxFeature.Kind == kind).Transform.Position;
            int expected = quality == ParticleQuality.Low ? layer.Descriptor.Count / 2 : layer.Descriptor.Count;
            int actual = particles.Particles.ToArray().Count(x => x.Shape.Z == (float)ParticleVisualKind.Muzzle && x.Color == layer.Tint &&
                new Vector3(x.OriginAge.X, x.OriginAge.Y, x.OriginAge.Z) == position);
            Assert.Equal(expected, actual);
            admittedFlashes += actual;
        }
        Assert.Equal(flashes, admittedFlashes);
    }

    [Fact]
    public void PreparedSettlementMaterialQueriesMatchAuthoredBoundsWithoutWarmAllocations()
    {
        SettlementPlan plan = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey).Battlefield.Settlement;
        var index = new SettlementImpactIndex(plan);
        var objects = plan.Objects.Where(x => SettlementCatalog.Models[x.Model].Role == SettlementRole.Building).Take(12).ToArray();
        Assert.NotEmpty(objects);
        foreach (var item in objects)
        {
            var model = SettlementCatalog.Models[item.Model];
            Vector3 position = new Vector3(item.X, item.Y, item.Z) * .001f + Vector3.UnitY * model.Height * .0005f * item.ScalePermille * .001f;
            Assert.Equal(ImpactSurfaces.FromSettlement(plan, position), index.At(position));
        }
        Vector3 query = new Vector3(objects[0].X, objects[0].Y, objects[0].Z) * .001f + Vector3.UnitY;
        for (int i = 0; i < 128; i++) _ = index.At(query);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int found = 0;
        for (int i = 0; i < 1024; i++) if (index.At(query).HasValue) found++;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1024, found);
        Assert.Equal(0, allocated);
        Assert.Null(index.At(new(float.NaN, 0, 0)));
        Assert.Null(index.At(new(-100000, 0, -100000)));
    }

    private sealed class Observer(Action<SimulationContext> action) : ISimulationTickObserver
    { public void OnTickCompleted(SimulationContext context) => action(context); }
}
