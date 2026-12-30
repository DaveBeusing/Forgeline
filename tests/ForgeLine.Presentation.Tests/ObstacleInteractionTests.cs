using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Platform;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ObstacleInteractionTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MinesThatNobodyHasFoundAppearNowhere(bool completed)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        // In sight, but too far away to notice mines.
        Vector3 first = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position;
        Vector3[] units = [.. match.GetBase(Blue).StartingUnits.Select(unit => entities.GetComponent<WorldTransform>(unit).Position)];
        Vector3 place = Enumerable.Range(0, 400).Select(i => first + new Vector3(MathF.Sin(i * .4f), 0, MathF.Cos(i * .4f)) * (50 + i * .1f))
            .First(at => units.All(unit => Vector2.Distance(new(unit.X, unit.Z), new(at.X, at.Z)) > 50));
        Assert.True(match.Terrain.TrySampleHeight(place.X, place.Z, out place.Y));
        EntityId mines = Segment(FortificationKind.Minefield, BuildingIds.Minefield, place), wire = Segment(FortificationKind.Wire, BuildingIds.BarbedWire, place + new Vector3(0, 0, 8));
        entities.AddComponent(mines, new Minefield(Minefield.MinesPerSegment, default, 0));
        var interaction = new PresentationInteractionState();
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        interaction.SetHover(mines, match.Simulation.SessionId);

        for (int tick = 0; tick < 12; tick++)
        {
            PresentationSnapshot unknown = Next();
            Assert.DoesNotContain(unknown.Instances.ToArray(), instance => instance.Entity == mines);
            Assert.DoesNotContain(unknown.Obstacles.Obstacles, item => item.Entity == mines);
            Assert.Null(unknown.Hover);
            Assert.DoesNotContain(unknown.Intelligence!.Contacts, contact => contact.ContactKey == IntelligenceContactKey.FromEntity(mines));
        }
        // The wire beside them is seen by everybody.
        Assert.Contains(Next().Instances.ToArray(), instance => instance.Entity == wire);
        Assert.Equal(completed, Next().Obstacles.Obstacles.Any(item => item.Entity == wire && !item.IsOwn));

        entities.SetComponent(mines, entities.GetComponent<Minefield>(mines).FoundBy(Blue) with { Remaining = 3 });
        for (int tick = 0; tick < 12; tick++) Next();
        PresentationSnapshot known = Next();
        Assert.Contains(known.Instances.ToArray(), instance => instance.Entity == mines);
        if (!completed) return;
        ObstacleView view = Assert.Single(known.Obstacles.Obstacles, item => item.Entity == mines);
        Assert.Equal((false, true, 3), (view.IsOwn, view.IsMinefield, view.Mines));
        Assert.Equal(mines, known.Obstacles.Pick(place)?.Entity);

        EntityId Segment(FortificationKind kind, BuildingId building, Vector3 at)
        {
            BuildingDefinition definition = match.Services.BuildingDefinitions[building];
            EntityId entity = entities.CreateEntity();
            Vector3 size = new(definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth);
            entities.AddComponent(entity, new WorldTransform(at + Vector3.UnitY * (size.Y / 2), Quaternion.Identity, size));
            entities.AddComponent(entity, new VisualIdentity(definition.VisualId));
            entities.AddComponent(entity, new SpatialPresence(size / 2, new(Red.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Passable)));
            entities.AddComponent(entity, new ControllableEntity(Red, ControllableEntityCategory.Building));
            entities.AddComponent(entity, new Fortification(kind));
            entities.AddComponent(entity, HealthState.Full(40));
            if (!completed) return entity;
            entities.AddComponent(entity, new CompletedBuilding(building, Red, default));
            entities.AddComponent(entity, new IntelligenceSignature(new FactionId((uint)Red.Value), BuildingConstructionSystem.IdentityKeyOf(building)));
            return entity;
        }

        PresentationSnapshot Next()
        {
            match.Simulation.AdvanceOneTick();
            Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
            return snapshot;
        }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void ARightClickOnForeignMinesLetsEngineersClearThem(bool engineer, bool own, bool clears)
    {
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 120 });
        EntityId unit = new(5, 1), mines = new(6, 1);
        var instance = new RenderInstance(unit, new RenderTransform(new(60, 0, 0), Quaternion.Identity, Vector3.One), new RenderMeshHandle(1), RenderMaterialHandle.Default, RenderVisibilityMask.World, 1,
            new(Blue, ControllableEntityCategory.Unit, true), UnitFeature: new(engineer ? UnitIds.CombatEngineer : UnitIds.RifleSquad, UnitPresentationDamageState.Intact, 0));
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [instance])
        { Obstacles = new([new(mines, new(new(-7, 0, -2), new(7, .3f, 2)), own, true, 4)], []) });
        Assert.True(world.Update(buffer));
        var controller = new RtsSelectionController(new SelectionFilter(Blue, ControllableEntityCategory.Unit));
        controller.Selection.Add(unit);
        var input = new InputState();
        ScreenProjection spot = camera.WorldToScreen(Vector3.Zero, 1600, 900);
        int x = (int)spot.Position.X, y = (int)spot.Position.Y;
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.Equal(clears, controller.HoveredObstacle.HasValue);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out MovementOrderRequest request));
        Assert.Equal(clears ? new MoveShape { Clear = mines } : null, request.Shape);
    }

    [Theory]
    [InlineData(24u, false, true)]
    [InlineData(24u, true, false)]
    [InlineData(2u, false, false)]
    [InlineData(1u, false, false)]
    public void OnlySquadsWithChargesAreOfferedAForeignWall(uint unitId, bool own, bool offered)
    {
        Assert.Equal((new UnitId(24), new UnitId(2), new UnitId(1)), (UnitIds.AssaultSquad, UnitIds.CombatEngineer, UnitIds.RifleSquad));
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        Vector3 place = entities.GetComponent<WorldTransform>(match.GetBase(Blue).StartingUnits[0]).Position + new Vector3(20, 0, 0);
        BuildingDefinition definition = match.Services.BuildingDefinitions[BuildingIds.BarrierWall];
        EntityId wall = entities.CreateEntity();
        Vector3 size = new(definition.Footprint.Width, definition.Footprint.Height, definition.Footprint.Depth);
        PlayerId owner = own ? Blue : Red;
        entities.AddComponent(wall, new WorldTransform(place + Vector3.UnitY * (size.Y / 2), Quaternion.Identity, size));
        entities.AddComponent(wall, new SpatialPresence(size / 2, new(owner.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Passable)));
        entities.AddComponent(wall, new ControllableEntity(owner, ControllableEntityCategory.Building));
        entities.AddComponent(wall, new Fortification(FortificationKind.Wall));
        entities.AddComponent(wall, new CompletedBuilding(BuildingIds.BarrierWall, owner, default));

        ObstacleSnapshot seen = ObstacleSnapshot.Capture(entities, Blue, 0, _ => true);
        Assert.Equal(offered, seen.Pick(place, UnitRoles.HasCharges(new(unitId))) is { IsSolid: true });
        Assert.Empty(ObstacleSnapshot.Capture(entities, Blue, 0, entity => entity != wall).Obstacles);
    }

    [Fact]
    public void AThrownGrenadeIsQuietAndBurstsLikeAShell()
    {
        WeaponId grenade = DirectorateContent.WeaponIds.HandGrenade;
        Assert.True(VfxPresentationCatalog.IsThrown(grenade));
        Assert.Equal((VfxEffectKind.ImpactExplosive, VfxEffectKind.ExplosionSmall), (VfxPresentationCatalog.ResolveImpact(grenade, null), VfxPresentationCatalog.ResolveImpactExplosion(grenade)));
        Assert.Equal(VfxEffectKind.MuzzleInfantry, VfxPresentationCatalog.ResolveMuzzle(DirectorateContent.WeaponIds.SubmachineGun));
    }

    [Fact]
    public void TheTextsExistInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            var mines = new ObstacleView(default, default, false, true, 3);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(("CLEAR MINES", "CLEARING 50 %", "CUT WIRE"), (ObstacleText.Offer(mines), ObstacleText.Work(new(default, default, 1, .5f)), ObstacleText.Offer(mines with { IsMinefield = false })));
            var wall = new ObstacleView(default, default, false, false, 0, true);
            Assert.Equal(("SET CHARGE", "SET CHARGE", "SETTING CHARGE 50 %"), (ObstacleText.Offer(wall), ObstacleText.Offer(mines, true), ObstacleText.Work(new(default, default, 1, .5f, true))));
            Assert.StartsWith("ONLY A CHARGE", ObstacleText.Remaining(wall), StringComparison.Ordinal);
            Assert.StartsWith("MINES 3/4", ObstacleText.Remaining(mines), StringComparison.Ordinal);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(("SPRENGLADUNG LEGEN", "GEHT MIT DER LADUNG VOR"), (ObstacleText.Offer(wall), ObstacleText.Work(new(default, default, 1, -1, true))));
            Assert.Equal(("MINEN RAEUMEN", "GEHT ZUM RAEUMEN", "DRAHT SCHNEIDEN"), (ObstacleText.Offer(mines), ObstacleText.Work(new(default, default, 1, -1)), ObstacleText.Offer(mines with { IsMinefield = false })));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
