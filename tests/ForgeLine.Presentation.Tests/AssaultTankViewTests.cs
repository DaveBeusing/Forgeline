using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class AssaultTankViewTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void ItsShellBurstsLikeArtilleryAndTheSecondGunLooksLikeAMachineGun()
    {
        WeaponId heavy = DirectorateContent.WeaponIds.HeavyCannon, battle = DirectorateContent.WeaponIds.MainBattleCannon, second = DirectorateContent.WeaponIds.TurretMachineGun;
        Assert.Equal(VfxPresentationCatalog.ResolveMuzzle(battle), VfxPresentationCatalog.ResolveMuzzle(heavy));
        Assert.Equal(VfxPresentationCatalog.ResolveProjectile(battle), VfxPresentationCatalog.ResolveProjectile(heavy));
        Assert.Equal(VfxEffectKind.ExplosionMedium, VfxPresentationCatalog.ResolveImpactExplosion(heavy));
        Assert.Equal(VfxEffectKind.MuzzleMachineGun, VfxPresentationCatalog.ResolveMuzzle(second));
        Assert.Null(VfxPresentationCatalog.ResolveImpactExplosion(second));
        // Every weapon that hits at once draws a tracer and no shell.
        foreach (WeaponId weapon in (WeaponId[])[second, DirectorateContent.WeaponIds.HeavyMachineGun])
            Assert.Equal(VfxEffectKind.ProjectileMachineGunTracer, VfxPresentationCatalog.ResolveProjectile(weapon));
    }

    [Fact]
    public void TheSecondGunFlashesOnTheTurretWhileTheMainGunIsQuiet()
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        EntityId tank = Unit(UnitIds.AssaultTank, Blue, new(0, 0, 30)), squad = Unit(UnitIds.RifleSquad, Red, new(10, 0, 90));
        entities.SetComponent(squad, new HealthState(1e6, 1e6));
        entities.SetComponent(squad, new FirePolicyState(FirePolicy.HoldFire));
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, new PresentationInteractionState());
        RenderInstance? flash = null;
        for (int tick = 0; tick < 300 && flash is null; tick++)
        {
            match.Simulation.AdvanceOneTick();
            if (!entities.GetComponent<SecondGun>(tank).Target.IsValid) continue;
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            foreach (RenderInstance effect in snapshot.Instances.ToArray())
                if (effect.VfxFeature.Kind == VfxEffectKind.MuzzleMachineGun && Vector3.Distance(effect.Transform.Position, entities.GetComponent<WorldTransform>(tank).Position) < 6) flash = effect;
        }
        Assert.NotNull(flash);
        Vector3 place = flash.Value.Transform.Position - entities.GetComponent<WorldTransform>(tank).Position;
        Assert.InRange(place.Y, 1.4f, 2.2f);
        Assert.False(entities.GetComponent<WeaponState>(tank).Target.IsValid);

        EntityId Unit(UnitId kind, PlayerId owner, Vector3 offset)
        {
            Vector3 at = home + offset;
            Assert.True(match.Terrain.TrySampleHeight(at.X, at.Z, out at.Y));
            return match.UnitFactory.Create(match.Services.UnitDefinitions[kind], at, owner);
        }
    }
}
