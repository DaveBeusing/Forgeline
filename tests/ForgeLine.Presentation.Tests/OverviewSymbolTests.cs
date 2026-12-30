using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Intelligence;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;

namespace ForgeLine.Presentation.Tests;

public sealed class OverviewSymbolTests
{
    private const int Width = 1920, Height = 1080;
    private static readonly PlayerId Local = new(1), Foreign = new(2);

    [Fact]
    public void AThousandUnitsBecomeABoundedNumberOfCompleteGroups()
    {
        var random = new Random(7);
        var instances = Enumerable.Range(1, 1000).Select(i => Unit((uint)i,
            new(random.NextSingle() * 4096, 0, random.NextSingle() * 4096), i % 2 == 0 ? Local : Foreign)).ToArray();
        var snapshot = Snapshot(instances);
        var symbols = new OverviewSymbols();
        foreach (float distance in new[] { 1000f, 1300, 2000, 4000, 8000 })
        {
            symbols.Update(snapshot, Camera(distance), Local, Width, Height, 1);
            Assert.InRange(symbols.Count, 1, OverviewSymbols.MaximumSymbols);
            Assert.Equal(1000, symbols.Symbols.ToArray().Sum(s => s.Count));
        }

        // Groups of one side never sit on top of each other in the overview.
        var units = symbols.Symbols.ToArray().Where(s => s.Kind == OverviewSymbolKind.Unit && s.Count > 1).ToArray();
        Assert.True(units.Length is > 20 and < 400);
        foreach (var a in units)
            foreach (var b in units)
                if (a != b) Assert.True(Vector2.Distance(a.Screen, b.Screen) > OverviewSymbols.SizePixels * .7f);
    }

    [Fact]
    public void ZoomingInOnlySplitsGroupsAndPanningKeepsThem()
    {
        var random = new Random(3);
        var snapshot = Snapshot([.. Enumerable.Range(1, 200).Select(i =>
            Unit((uint)i, new(1500 + random.NextSingle() * 1000, 0, 1500 + random.NextSingle() * 1000), Local))]);
        var symbols = new OverviewSymbols();
        HashSet<EntityId>[] Groups(RtsCamera camera)
        {
            symbols.Update(snapshot, camera, Local, Width, Height, 1);
            return [.. Enumerable.Range(0, symbols.Count).Select(i => Members(symbols, i).ToHashSet())];
        }

        var outer = Groups(Camera(8000));
        for (float distance = 7900; distance > 1100; distance *= .97f)
        {
            var inner = Groups(Camera(distance));
            Assert.All(inner, group => Assert.Contains(outer, parent => group.IsSubsetOf(parent)));
            outer = inner;
        }

        var camera = Camera(3000);
        var before = Groups(camera);
        camera.ApplyState(camera.CaptureState() with { Target = new(2300, 0, 1700), YawRadians = 2 });
        var after = Groups(camera);
        Assert.Equal(before.Length, after.Length);
        for (int i = 0; i < before.Length; i++) Assert.Equal(before[i], after[i]);
    }

    [Fact]
    public void SymbolsShowRoleCountAndTheWorstState()
    {
        Vector3 at = new(2000, 0, 2000);
        var snapshot = Snapshot([
            Unit(1, at, Local, UnitIds.MainBattleTank), Unit(2, at + Vector3.UnitX, Local, UnitIds.MainBattleTank),
            Unit(3, at + Vector3.UnitZ, Local, UnitIds.RifleSquad), Unit(4, at, Local, UnitIds.CargoTruck),
            Building(5, at, BuildingIds.StorageDepot), Building(6, at, BuildingIds.StorageDepot), Building(7, at, BuildingIds.CommandCore),
            Unit(8, at, Local, UnitIds.MainBattleTank, UnitPresentationDamageState.Wreck)],
            members: [Member(1, .8, BattlefieldSupplyStatus.Supplied), Member(2, .3, BattlefieldSupplyStatus.LowSupply), Member(3, 1, BattlefieldSupplyStatus.Critical)]);
        var symbols = new OverviewSymbols();
        symbols.Update(snapshot, Camera(4000), Local, Width, Height, 1);
        Assert.Equal(3, symbols.Count);
        var units = symbols.Symbols.ToArray().Single(s => s.Kind == OverviewSymbolKind.Unit);
        Assert.Equal((RtsUiIcon.SymbolArmor, 3, .3f, BattlefieldSupplyStatus.Critical), (units.Icon, units.Count, units.Health, units.Supply));
        Assert.Equal(RtsUiIcon.SymbolCargo, symbols.Symbols.ToArray().Single(s => s.Kind == OverviewSymbolKind.Convoy).Icon);
        var buildings = symbols.Symbols.ToArray().Single(s => s.Kind == OverviewSymbolKind.Building);
        Assert.Equal((RtsUiIcon.SymbolCommand, 3), (buildings.Icon, buildings.Count));

        // Symbols of one place never cover each other, wherever the objects stand in it.
        foreach (Vector3 place in new[] { at, new Vector3(2048, 0, 2048) })
        {
            symbols.Update(Snapshot([Unit(1, place + new Vector3(-40, 0, 30), Local), Unit(4, place + new Vector3(30, 0, -40), Local, UnitIds.CargoTruck),
                Building(5, place, BuildingIds.StorageDepot)]), Camera(4000), Local, Width, Height, 1);
            Assert.Equal(3, symbols.Count);
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < i; j++)
                {
                    Vector2 gap = Vector2.Abs(symbols.Symbols[i].Screen - symbols.Symbols[j].Screen);
                    Assert.True(MathF.Max(gap.X, gap.Y) >= OverviewSymbols.SizePixels);
                }
        }
    }

    [Fact]
    public void HiddenEnemiesNeverAppearAndContactsStayAnonymous()
    {
        var hidden = Unit(1, new(1000, 0, 1000), Foreign) with { Visibility = RenderVisibilityMask.None };
        var identified = Unit(2, new(2000, 0, 2000), Foreign);
        var store = new FactionIntelligenceStore();
        void Observe(EntityId entity, Vector3 position, IntelligenceState state) =>
            store.Observe(new(1), entity, new(new(2), 700), position, state, store.CurrentTick);
        store.BeginTick(new(1));
        Observe(new(4, 1), new(3000, 0, 3000), IntelligenceState.Identified);
        store.BeginTick(new(2));
        Observe(identified.Entity, identified.Transform.Position, IntelligenceState.Identified);
        Observe(new(3, 1), new(2500, 0, 2500), IntelligenceState.Detected);
        var intelligence = store.Capture(new(1), new Flat().WorldBounds);
        Assert.Equal(3, intelligence.Contacts.Count);
        var symbols = new OverviewSymbols();
        symbols.Update(Snapshot([hidden, identified], intelligence), Camera(8000), Local, Width, Height, 1);
        var all = symbols.Symbols.ToArray();
        Assert.Equal(3, all.Length);
        var enemy = Assert.Single(all, s => s.Kind == OverviewSymbolKind.EnemyUnit);
        Assert.Equal(identified.Entity, enemy.Representative);
        Assert.Equal(OverviewSymbol.Unknown, enemy.Health);
        var contacts = all.Where(s => s.Kind == OverviewSymbolKind.Contact).OrderBy(s => s.World.X).ToArray();
        // A detected contact only has the coarse position that intelligence passes on.
        Assert.Equal([new Vector3(2496, 0, 2496), new Vector3(3000, 0, 3000)], contacts.Select(c => c.World));
        Assert.Equal([true, false], contacts.Select(c => c.Current));
        Assert.All(contacts, contact =>
        {
            Assert.Equal(EntityId.Invalid, contact.Representative);
            Assert.Equal((RtsUiIcon.SymbolUnidentified, MapSide.Unknown), (contact.Icon, contact.Side));
        });
        var members = new List<EntityId>();
        for (int i = 0; i < symbols.Count; i++) symbols.AddMembers(i, Filter, members);
        Assert.Empty(members);
    }

    [Fact]
    public void ClickingASymbolSelectsExactlyItsLivingOwnedMembers()
    {
        Vector3 at = new(2010, 0, 2010);
        var world = World(Snapshot([
            Unit(1, at, Local), Unit(2, at + Vector3.UnitX * 5, Local), Unit(3, at, Foreign),
            Unit(4, at, Local, damage: UnitPresentationDamageState.Wreck), Unit(5, at + Vector3.UnitX * 900, Local)]));
        var camera = Camera(4000);
        var controller = new RtsSelectionController(Filter);
        var symbols = new OverviewSymbols();
        symbols.Update(world.CurrentSnapshot!, camera, Local, Width, Height, 1);
        Vector2 Point(uint entity) => symbols.Symbols.ToArray().Single(s => s.Representative == new EntityId(entity, 1)).Screen;

        // Own and enemy units share the place, so only the enemy group's own point is ambiguous.
        Click(controller, camera, world, Point(5));
        Assert.Equal([new EntityId(5, 1)], controller.Selection.ToArray());
        Click(controller, camera, world, Point(1) + new Vector2(1, 0));
        Assert.Equal([new EntityId(1, 1), new EntityId(2, 1)], controller.Selection.ToArray());
        Click(controller, camera, world, Point(5), shift: true);
        Assert.Equal(3, controller.Selection.Count);
        Click(controller, camera, world, Point(5), shift: true);
        Assert.Equal(2, controller.Selection.Count);
        Click(controller, camera, world, new(200, 300));
        Assert.Equal(0, controller.Selection.Count);

        // A box takes whole groups, although the units themselves lie beside it.
        Vector2 center = Point(1);
        var input = new InputState();
        input.Apply(Mouse(PlatformInputEventKind.MouseButtonDown, center - new Vector2(8)));
        controller.Update(input, camera, world, new Flat(), Width, Height, 1);
        input.BeginFrame();
        input.Apply(Mouse(PlatformInputEventKind.MouseButtonUp, center + new Vector2(8)));
        controller.Update(input, camera, world, new Flat(), Width, Height, 1);
        Assert.Equal([new EntityId(1, 1), new EntityId(2, 1)], controller.Selection.ToArray());
    }

    [Fact]
    public void AttackOrdersOnAnEnemySymbolHitASuitableMember()
    {
        Vector3 at = new(2060, 0, 2060);
        PlayerTacticalTargetReadModel Target(uint id, Vector3 position, int compatible) =>
            new(new(id, 1), IntelligenceContactKey.FromEntity(new(id, 1)), position, IntelligenceState.Identified, new(1), compatible);
        var tactical = new PlayerTacticalActionReadModel([new(1, 1)], 1, 1, 0, 0, 0, false, false, default, default,
            [Target(2, at, 0), Target(3, at + Vector3.UnitX * 60, 1)], []);
        var snapshot = Snapshot([Unit(1, at + Vector3.UnitZ * 900, Local), Unit(2, at, Foreign), Unit(3, at + Vector3.UnitX * 60, Foreign)], tactical: tactical);
        var camera = Camera(6000);
        var symbols = new OverviewSymbols();
        symbols.Update(snapshot, camera, Local, Width, Height, 1);
        Vector2 point = symbols.Symbols.ToArray().Single(s => s.Kind == OverviewSymbolKind.EnemyUnit).Screen;

        var controller = new RtsTacticalTargetingController();
        foreach (var (pointer, expected) in new[] { (new Vector2(200, 300), false), (point, true) })
        {
            controller.Begin(PlayerActionRequest.BeginAttackTargeting([new(1, 1)]), new(1));
            var input = new InputState();
            input.Apply(Mouse(PlatformInputEventKind.MouseButtonDown, pointer));
            controller.Update(input, camera, new Flat(), snapshot, Width, Height, FormationTemplate.Compact);
            Assert.Equal(expected, controller.TryTakeRequest(out var request));
            if (expected) Assert.Equal(new EntityId(3, 1), request.TacticalTarget);
        }
    }

    [Fact]
    public void TacticalViewsAndReferenceCamerasHaveNoSymbols()
    {
        var reference = new RtsCamera(RtsVisualReference.CreateCameraSettings(default) with { MaximumDistance = 9000 });
        reference.ApplyState(reference.CaptureState() with { Distance = 8000 });
        foreach (var camera in new[] { Camera(1000), reference })
        {
            Assert.Equal(0, RtsOverviewDetail.SymbolStrength(camera));
            Assert.Equal(1, RtsOverviewDetail.UnitShare(camera));
        }

        Assert.Equal(1, RtsOverviewDetail.SymbolStrength(Camera(1300)));
        Assert.Equal(1, RtsOverviewDetail.UnitShare(Camera(1300)));
        Assert.Equal(0, RtsOverviewDetail.UnitShare(Camera(1800)));
    }

    [Fact]
    public void TheOverlayDrawsSymbolsOnlyInTheOverview()
    {
        using var device = new FakeGraphicsDevice();
        using var renderer = new RtsInformationOverlayRenderer(device);
        Vector3 center = new(2048, 0, 2048);
        var snapshot = Snapshot([Unit(1, center, Local), Unit(2, center + Vector3.UnitX * 900, Foreign), Building(3, center - Vector3.UnitX * 900, BuildingIds.StorageDepot)]);
        foreach (var (distance, expected) in new[] { (1000f, 0), (5000f, 3) })
        {
            renderer.Render(new FakeGraphicsCommandContext(), Camera(distance), snapshot,
                new Flat().WorldBounds, RtsInformationLayerView.Empty, CombatGroupOverviewView.Empty, 96);
            Assert.Equal(expected, renderer.LastOverviewSymbols);
        }
    }

    [Fact]
    public void GroupingAllocatesNothingAfterWarmUp()
    {
        var random = new Random(5);
        var snapshots = Enumerable.Range(0, 2).Select(_ => Snapshot([.. Enumerable.Range(1, 1000).Select(i =>
            Unit((uint)i, new(random.NextSingle() * 4096, 0, random.NextSingle() * 4096), i % 3 == 0 ? Foreign : Local))])).ToArray();
        var cameras = new[] { Camera(1200), Camera(8000) };
        var symbols = new OverviewSymbols();
        for (int i = 0; i < 8; i++) symbols.Update(snapshots[i % 2], cameras[i / 2 % 2], Local, Width, Height, 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
        {
            symbols.Update(snapshots[i % 2], cameras[i / 2 % 2], Local, Width, Height, 1);
            symbols.Pick(new(900, 500));
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static readonly SelectionFilter Filter = new(Local, ControllableEntityCategory.Unit | ControllableEntityCategory.Building);

    private static List<EntityId> Members(OverviewSymbols symbols, int index)
    {
        var members = new List<EntityId>();
        symbols.AddMembers(index, Filter, members);
        return members;
    }

    private static void Click(RtsSelectionController controller, RtsCamera camera, RenderWorld world, Vector2 point, bool shift = false)
    {
        var input = new InputState();
        if (shift) input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftShift));
        input.Apply(Mouse(PlatformInputEventKind.MouseButtonDown, point));
        input.Apply(Mouse(PlatformInputEventKind.MouseButtonUp, point));
        controller.Update(input, camera, world, new Flat(), Width, Height, 1);
    }

    private static PlatformInputEvent Mouse(PlatformInputEventKind kind, Vector2 point) =>
        PlatformInputEvent.MouseButtonChanged(kind, PlatformMouseButton.Left, (int)MathF.Round(point.X), (int)MathF.Round(point.Y));

    internal static RtsCamera Camera(float distance)
    {
        var camera = new RtsCamera(RtsVisualReference.CreateCameraSettings(new(2048, 0, 2048))
            .WithOverviewOf(new(Vector3.Zero, new(4096, 40, 4096))));
        camera.ApplyState(camera.CaptureState() with { Distance = distance, PitchRadians = -75 * MathF.PI / 180 });
        return camera;
    }

    internal static RenderInstance Unit(uint id, Vector3 position, PlayerId owner, UnitId? unit = null,
        UnitPresentationDamageState damage = default) =>
        new(new(id, 1), RenderTransform.Identity with { Position = position }, new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, Selectable: new(owner, ControllableEntityCategory.Unit),
            UnitFeature: new(unit ?? UnitIds.MainBattleTank, damage));

    internal static RenderInstance Building(uint id, Vector3 position, BuildingId building) =>
        new(new(id, 1), RenderTransform.Identity with { Position = position }, new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, Selectable: new(Local, ControllableEntityCategory.Building),
            BuildingFeature: new(building, BuildingPresentationState.Operational));

    private static CombatGroupMemberReadModel Member(uint id, double health, BattlefieldSupplyStatus supply) =>
        new(new(id, 1), ControllableEntityCategory.Unit, true, health, true, supply, 1, 1, false, 0, 0, false, default, false, default, false, default);

    internal static PresentationSnapshot Snapshot(RenderInstance[] instances, FactionIntelligenceSnapshot? intelligence = null,
        CombatGroupMemberReadModel[]? members = null, PlayerTacticalActionReadModel? tactical = null) =>
        new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: new(1), intelligence: intelligence,
            playerExperience: default(PlayerExperienceSnapshot) with { Player = Local, Tick = new(1), MatchStatus = PlayerMatchStatus.Active },
            combatGroups: new(new(1), members ?? [], new(1)),
            playerActions: tactical is null ? null : new(new(1), new(1), [], 0, null, null, tactical: tactical));

    private static RenderWorld World(PresentationSnapshot snapshot)
    {
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(snapshot);
        var world = new RenderWorld();
        world.Update(buffer);
        return world;
    }

    private sealed class Flat : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(Vector3.Zero, new(4096, 40, 4096));
        public bool TrySampleHeight(float worldX, float worldZ, out float height) { height = 0; return true; }
        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal) { normal = Vector3.UnitY; return true; }
    }
}
