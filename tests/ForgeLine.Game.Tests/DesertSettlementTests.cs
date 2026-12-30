using System.Numerics;
using ForgeLine.Navigation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class DesertSettlementTests
{
    private const string Assets = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static TheoryData<ulong> Seeds { get; } = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];

    // Compiling runs the complete strategic audit.
    private static GeneratedMapPackage Compile(ulong seed, string profile)
    {
        var defaults = new GeneratedMapRecipe();
        return GeneratedMapCompiler.Compile(defaults with
        {
            SettlementProfileId = profile, BiomeProfileId = BiomeProfiles.Desert,
            Terrain = defaults.Terrain with { Generation = defaults.Terrain.Generation with { Seed = seed } }
        }, Assets, TestContext.Current.CancellationToken);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void EveryYardCanBeReachedThroughItsGate(ulong seed)
    {
        GeneratedMapPackage package = Compile(seed, seed % 2 == 0 ? SettlementGenerator.DesertTownProfile : SettlementGenerator.DesertProfile);
        SettlementPlan plan = package.Definition.Settlement;
        ushort gate = SettlementCatalog.IndexOf("desert_gate"), clay = SettlementCatalog.IndexOf("desert_wall_clay"), stone = SettlementCatalog.IndexOf("desert_wall_stone");
        SettlementObject[] gates = [.. plan.Objects.Where(o => o.Model == gate)];
        Assert.True(gates.Length >= 25, $"{gates.Length} yards");
        Assert.True(plan.Objects.Count(o => o.Model == clay || o.Model == stone) > gates.Length * 5);
        Assert.True(plan.Obstacles.Count < 3000, $"{plan.Obstacles.Count} obstacles");

        NavigationGrid grid = NavigationWorld.Build(package.CreateTerrain(), package.Definition.StaticNavigationObstacles, new NavigationGridSettings { CellSizeMeters = 16 }).Grid;
        Vector3 home = package.Definition.Starts[0].Position;
        foreach (NavigationMovementClass movement in Enum.GetValues<NavigationMovementClass>())
        {
            HashSet<NavigationCellCoordinate> reached = Reach(grid, new((int)home.X / 16, (int)home.Z / 16), NavigationCapabilities.For(movement));
            foreach (SettlementObject item in gates)
            {
                // The middle of the yard lies behind the gate.
                float yaw = item.YawCentidegrees * MathF.PI / 18000;
                Vector2 middle = new((item.X / 1000f) - (23.6f * MathF.Sin(yaw)), (item.Z / 1000f) - (23.6f * MathF.Cos(yaw)));
                Assert.True(reached.Contains(new((int)middle.X / 16, (int)middle.Y / 16)), $"{movement} cannot reach the yard at {middle}." + Draw(grid, reached, middle, movement));
            }
        }
    }

    [Fact]
    public void DesertSettlementsBelongToTheDesertAndUseItsHouses()
    {
        Assert.Throws<InvalidDataException>(() => new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.DesertProfile }.Validate());
        Assert.Throws<InvalidDataException>(() => new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.DesertTownProfile, BiomeProfileId = BiomeProfiles.Winter }.Validate());
        SettlementPlan plan = Compile(5, SettlementGenerator.DesertTownProfile).Definition.Settlement, again = Compile(5, SettlementGenerator.DesertTownProfile).Definition.Settlement;
        Assert.Equal(plan.Sha256, again.Sha256);
        Assert.Contains(plan.Places, place => place.Kind == SettlementKind.Town);
        Assert.Contains(plan.Places, place => place.Kind == SettlementKind.Village);
        string[] used = [.. plan.Objects.Select(item => SettlementCatalog.Models[item.Model]).Where(model => model.Role == SettlementRole.Building).Select(model => model.Name).Distinct()];
        Assert.All(used, name => Assert.StartsWith("desert_", name, StringComparison.Ordinal));
        Assert.True(used.Length >= 15, string.Join(' ', used));
        // Walls, houses and blocks stand on the navigation grid, so that no obstacle closes a lane.
        Assert.All(plan.Objects.Where(item => SettlementCatalog.Models[item.Model].Role == SettlementRole.Building), item => Assert.Equal(0, item.YawCentidegrees % 9000));
    }

    private static string Draw(NavigationGrid grid, HashSet<NavigationCellCoordinate> reached, Vector2 middle, NavigationMovementClass movement)
    {
        var text = new System.Text.StringBuilder("\n");
        for (int z = -6; z <= 6; z++, text.Append('\n'))
            for (int x = -6; x <= 6; x++)
            {
                var cell = new NavigationCellCoordinate(((int)middle.X / 16) + x, ((int)middle.Y / 16) + z);
                text.Append(!grid.Contains(cell) ? ' ' : reached.Contains(cell) ? '.' : grid.IsTraversable(cell, NavigationCapabilities.For(movement)) ? 'o' : '#');
            }
        return text.ToString();
    }

    private static HashSet<NavigationCellCoordinate> Reach(NavigationGrid grid, NavigationCellCoordinate start, NavigationCapabilities capabilities)
    {
        var reached = new HashSet<NavigationCellCoordinate> { start };
        var open = new Queue<NavigationCellCoordinate>([start]);
        while (open.TryDequeue(out var cell))
            foreach (var next in new NavigationCellCoordinate[] { new(cell.X + 1, cell.Z), new(cell.X - 1, cell.Z), new(cell.X, cell.Z + 1), new(cell.X, cell.Z - 1) })
                if (next.X >= 0 && next.Z >= 0 && next.X < grid.Width && next.Z < grid.Height && grid.IsTraversable(next, capabilities) && reached.Add(next)) open.Enqueue(next);
        return reached;
    }
}
