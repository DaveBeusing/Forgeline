using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class FieldWorkPresentationTests
{
    private static readonly PlayerId Blue = new(1), Red = new(2);

    [Fact]
    public void TrenchesJoinWhereOneOfThemEndsAndStayApartSideBySide()
    {
        // Rows of 4 m cells. A line of letters is one trench of two cells.
        Assert.Equal((TrenchPiece.End, TrenchPiece.End), Pieces(["aa"], 'a'));
        Assert.Equal((TrenchPiece.End, TrenchPiece.Straight), Pieces(["aabb"], 'a'));
        Assert.Equal((TrenchPiece.Straight, TrenchPiece.End), Pieces(["aabb"], 'b'));
        Assert.Equal((TrenchPiece.End, TrenchPiece.Corner), Pieces(["aa", ".b", ".b"], 'a'));
        Assert.Equal((TrenchPiece.Straight, TrenchPiece.Tee), Pieces(["ccaabb", "...d..", "...d.."], 'a'));
        Assert.Equal((TrenchPiece.Straight, TrenchPiece.Cross), Pieces([".....", "...e.", "...e.", "ccaabb", "...d..", "...d.."], 'a'));
        // Two lines beside each other are no single wide trench.
        Assert.Equal((TrenchPiece.End, TrenchPiece.End), Pieces(["aa", "bb"], 'a'));
        Assert.Equal((TrenchPiece.End, TrenchPiece.End), Pieces(["ab", "ab"], 'a'));
        Assert.Equal((TrenchPiece.End, TrenchPiece.End), Pieces(["aa..", "..bb"], 'a'));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryOpenEndMeetsAnOpenEndOfItsNeighbour(bool backwards)
    {
        string[] map = ["ccaabb.", "...d..g", "...d..g", ".eeff..", "...h...", "...h..."];
        var world = new TestTrenches(map, backwards);
        var open = new HashSet<(int X, int Z, int Way)>();
        (int X, int Z)[] ways = [(0, 1), (1, 0), (0, -1), (-1, 0)];
        foreach (EntityId trench in world.Entities.Values)
        {
            WorldTransform pose = world.Registry.GetComponent<WorldTransform>(trench);
            TrenchJoints joints = world.Network.Resolve(trench, pose);
            for (int half = 0; half < 2; half++)
            {
                (_, Matrix4x4 place) = joints.Half(half);
                Matrix4x4 drawn = place * Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(pose.Rotation) * Matrix4x4.CreateTranslation(pose.Position);
                Vector3 middle = Vector3.Transform(Vector3.Zero, drawn);
                (int X, int Z) cell = ((int)MathF.Floor(middle.X / 4), (int)MathF.Floor(middle.Z / 4));
                // A piece keeps its size and only turns by quarters.
                Assert.Equal(4, (Vector3.Transform(new(.5f, 0, 0), drawn) - Vector3.Transform(new(-.5f, 0, 0), drawn)).Length(), 3);
                Assert.Equal((cell.X * 4 + 2f, cell.Z * 4 + 2f), (MathF.Round(middle.X, 2), MathF.Round(middle.Z, 2)));
                for (int way = 0; way < 4; way++)
                {
                    if (!IsOpen(joints.Half(half).Piece, way)) continue;
                    Vector3 step = Vector3.Transform(new Vector3(ways[way].X, 0, ways[way].Z) * .5f, drawn) - middle;
                    open.Add((cell.X, cell.Z, Array.IndexOf(ways, ((int)MathF.Round(step.X / 2), (int)MathF.Round(step.Z / 2)))));
                }
            }
        }
        Assert.True(open.Count > 20);
        Assert.All(open, end => Assert.Contains((end.X + ways[end.Way].X, end.Z + ways[end.Way].Z, (end.Way + 2) % 4), open));

        // As they are modelled, in the order +Z, +X, -Z, -X.
        static bool IsOpen(TrenchPiece piece, int way) => piece switch
        {
            TrenchPiece.End => way == 1,
            TrenchPiece.Straight => way is 1 or 3,
            TrenchPiece.Corner => way is 0 or 1,
            TrenchPiece.Tee => way != 2,
            _ => true
        };
    }

    [Fact]
    public void ATrenchThatThePlayerDoesNotSeeChangesNothing()
    {
        var world = new TestTrenches(["aabb"], false, hidden: 'b');
        TrenchJoints joints = world.Network.Resolve(world.Entities['a'], world.Registry.GetComponent<WorldTransform>(world.Entities['a']));
        Assert.Equal((TrenchPiece.End, TrenchPiece.End), (joints.Half(0).Piece, joints.Half(1).Piece));
    }

    [Theory]
    [InlineData(true, false, true, false, false, FieldWorkKind.Build)]
    [InlineData(false, true, true, false, false, FieldWorkKind.Build)]
    [InlineData(true, true, false, true, false, FieldWorkKind.Repair)]
    [InlineData(false, true, false, true, false, null)]
    [InlineData(true, false, false, true, true, FieldWorkKind.Repair)]
    [InlineData(true, false, false, false, true, FieldWorkKind.Camouflage)]
    [InlineData(true, true, false, false, true, null)]
    public void ARightClickOnAnOwnPositionPutsBuildersToWork(bool engineer, bool squad, bool isSite, bool isDamaged, bool bare, FieldWorkKind? expected)
    {
        var camera = new RtsCamera(new RtsCameraSettings { EdgeScrollEnabled = false, InitialTarget = Vector3.Zero, InitialDistance = 120 });
        EntityId place = new(9, 1);
        var instances = new List<RenderInstance>();
        if (engineer) instances.Add(Unit(new(5, 1), UnitIds.CombatEngineer));
        if (squad) instances.Add(Unit(new(6, 1), UnitIds.RifleSquad));
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(new PresentationSnapshot(new(1), TimeSpan.FromMilliseconds(50), 1, [.. instances])
        { FieldWork = new([new(place, new(new(-4, 0, -2), new(4, .8f, 2)), isSite, isDamaged, bare)], []) });
        Assert.True(world.Update(buffer));
        var controller = new RtsSelectionController(new SelectionFilter(Blue, ControllableEntityCategory.Unit));
        foreach (RenderInstance instance in instances) controller.Selection.Add(instance.Entity);
        var input = new InputState();
        ScreenProjection spot = camera.WorldToScreen(Vector3.Zero, 1600, 900);
        int x = (int)spot.Position.X, y = (int)spot.Position.Y;
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.Equal(expected, controller.HoveredWork?.Kind);
        input.BeginFrame();
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonUp, PlatformMouseButton.Right, x, y));
        controller.Update(input, camera, world, new SameTypeSelectionTests.FlatTerrain(), 1600, 900, 1);
        Assert.True(controller.TryTakeMovementRequest(out MovementOrderRequest request));
        Assert.Equal(expected is null ? null : new MoveShape { Work = place, Camouflage = expected == FieldWorkKind.Camouflage }, request.Shape);

        static RenderInstance Unit(EntityId entity, UnitId unit) => new(entity, new RenderTransform(new(60, 0, entity.Index), Quaternion.Identity, Vector3.One), new RenderMeshHandle(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, 1, new(Blue, ControllableEntityCategory.Unit, true), UnitFeature: new(unit, UnitPresentationDamageState.Intact, 0));
    }

    [Fact]
    public void ALongLineSaysOnceThatItWaitsForABuilder()
    {
        var world = new TestTrenches(["aabbccdd"], false);
        foreach (EntityId trench in world.Entities.Values)
        {
            world.Registry.RemoveComponent<CompletedBuilding>(trench);
            world.Registry.AddComponent(trench, new ConstructionSite(BuildingIds.Trench, Blue, new InventoryId(1), new SimulationTick(1), 200, 0));
        }
        FieldWorkSnapshot waiting = FieldWorkSnapshot.Capture(world.Registry, Blue);
        Assert.Equal(4, waiting.Places.Count);
        Assert.Equal(FieldWorkStatus.NeedsBuilder, Assert.Single(waiting.Work, view => view.Position.X < 20).Status);
        Assert.Empty(FieldWorkSnapshot.Capture(world.Registry, Red).Places);

        EntityId engineer = world.Registry.CreateEntity();
        world.Registry.AddComponent(engineer, new FieldWorkOrder(world.Entities['b'], FieldWorkKind.Build, default, Blue, default, default, default, Working: true, OnItsOwn: false));
        Assert.Contains(FieldWorkSnapshot.Capture(world.Registry, Blue).Work, view => view.Status == FieldWorkStatus.Building);
    }

    [Fact]
    public void TheTextsExistInBothLanguages()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            foreach (string language in new[] { "en-US", "de-DE" })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                foreach (FieldWorkKind kind in Enum.GetValues<FieldWorkKind>()) Assert.Contains(' ', FieldWorkText.Offer(kind));
                foreach (FieldWorkStatus status in Enum.GetValues<FieldWorkStatus>()) Assert.Contains(' ', FieldWorkText.Status(new(default, status, .42f)));
            }
            Assert.Equal(("BAU 42 %", "BRAUCHT EINEN BAUTRUPP"), (FieldWorkText.Status(new(default, FieldWorkStatus.Building, .42f)), FieldWorkText.Status(new(default, FieldWorkStatus.NeedsBuilder, 0))));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static (TrenchPiece, TrenchPiece) Pieces(string[] map, char trench)
    {
        var world = new TestTrenches(map, false);
        TrenchJoints joints = world.Network.Resolve(world.Entities[trench], world.Registry.GetComponent<WorldTransform>(world.Entities[trench]));
        return (joints.Half(0).Piece, joints.Half(1).Piece);
    }

    private sealed class TestTrenches
    {
        public EntityRegistry Registry { get; } = new();
        public Dictionary<char, EntityId> Entities { get; } = [];
        internal TrenchNetwork Network { get; } = new();

        public TestTrenches(string[] map, bool backwards, char hidden = ' ')
        {
            var cells = new Dictionary<char, List<Vector2>>();
            for (int z = 0; z < map.Length; z++)
                for (int x = 0; x < map[z].Length; x++)
                    if (map[z][x] != '.') (cells.TryGetValue(map[z][x], out List<Vector2>? known) ? known : cells[map[z][x]] = []).Add(new(x * 4 + 2, z * 4 + 2));
            foreach ((char name, List<Vector2> place) in cells.OrderBy(static item => item.Key))
            {
                Assert.Equal(2, place.Count);
                Vector2 middle = (place[0] + place[1]) / 2;
                float turn = (place[0].Y == place[1].Y ? 0 : MathF.PI / 2) + (backwards ? MathF.PI : 0);
                EntityId entity = Registry.CreateEntity();
                Registry.AddComponent(entity, new WorldTransform(new(middle.X, .4f, middle.Y), Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn), new(8, .8f, 4)));
                Registry.AddComponent(entity, new Fortification(FortificationKind.Trench));
                Registry.AddComponent(entity, new CompletedBuilding(BuildingIds.Trench, Blue, default));
                Registry.AddComponent(entity, new ControllableEntity(Blue, ControllableEntityCategory.Building));
                Registry.AddComponent(entity, HealthState.Full(300));
                Registry.AddComponent(entity, new SpatialPresence(new(4, .4f, 2), new(Blue.Value, (ulong)ControllableEntityCategory.Building, SpatialMobility.Passable)));
                Entities[name] = entity;
            }
            Network.Update(Registry, entity => hidden == ' ' || entity != Entities[hidden]);
        }
    }
}
