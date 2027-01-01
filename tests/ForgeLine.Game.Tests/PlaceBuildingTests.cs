using System.Diagnostics;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;
using static ForgeLine.Game.DirectorateContent;

namespace ForgeLine.Game.Tests;

public sealed class PlaceBuildingTests(ITestOutputHelper output)
{
    private static readonly PlayerId Blue = new(1), Red = new(2);
    private static readonly Lazy<PlaceSource> s_source = new(static () => PlaceSource.Load(Path.Combine(PlaceInfrastructureTests.Root(), "assets/source/maps/cologne")));
    private static readonly Lazy<PlaceBuildings> s_cologne = new(static () => PlaceBuildings.Create(s_source.Value, PlaceInfrastructureTests.Cologne.Value));

    /// <summary>The houses that came with the real places.</summary>
    public static TheoryData<string> NewModels => [.. SettlementCatalog.Models.Where(static model => model.Role == SettlementRole.Building).Select(static model => model.Name).SkipWhile(static name => name != "town_narrow").Except(PlantNames)];

    /// <summary>Plants and machines. They have no rooms, and Cologne has none of them.</summary>
    public static TheoryData<string> Plants => [.. PlantNames];
    internal static readonly string[] PlantNames = ["blast_furnace", "gas_holder", "container_crane", "container_stack", "weir"];

    [Fact]
    public void MostOfTheRealOutlinesStandBelowModels()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        PlaceBuildings city = s_cologne.Value;
        output.WriteLine($"{city.Objects.Length} buildings, {city.Obstacles.Length} boxes, {city.CoveredShare:P1} of {city.OutlineSquareMeters:0} m²");
        output.WriteLine(string.Join(", ", city.Classes.CountBy(static item => item)));
        output.WriteLine(string.Join(", ", city.Objects.CountBy(static item => SettlementCatalog.Models[item.Model].Name).OrderByDescending(static item => item.Value)));
        Assert.InRange(city.CoveredShare, .85, 1);
        Assert.InRange(city.OutlineSquareMeters, 3_500_000, 4_500_000);
        Assert.InRange(city.Objects.Length + place.Tracks.Length, 1, SettlementPlan.MaximumObjects);
        // The whole new kit is in use, and no class is empty.
        Assert.Empty(NewModels.Select(static row => row.Data).Except(city.Objects.Select(static item => SettlementCatalog.Models[item.Model].Name)));
        Assert.Empty(Enum.GetValues<PlaceBuildingClass>().Except(city.Classes));
        Assert.All(city.Objects, static item => Assert.InRange(item.ScalePermille, 680, 1250));
    }

    [Fact]
    public void EveryStreetStaysOpenForEveryUnit()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        NavigationGrid grid = PlaceInfrastructureTests.Grid(place, s_cologne.Value.Obstacles, PlaceBuildings.NavigationCellMeters);
        Vector2[] roads = [.. PlaceInfrastructureTests.Roads(place)];
        foreach (NavigationMovementClass movement in (NavigationMovementClass[])[NavigationMovementClass.Infantry, .. PlaceInfrastructureTests.s_vehicles])
        {
            HashSet<NavigationCellCoordinate> reached = PlaceInfrastructureTests.Reach(place, grid, movement);
            // Houses that reach into a road push the way aside, but never by more than three cells.
            int moved = roads.Count(point => !Near(reached, point, 2));
            Vector2[] lost = [.. roads.Where(point => !Near(reached, point, 3))];
            output.WriteLine($"{movement}: {reached.Count} of {grid.CellCount} cells, {moved} of {roads.Length} road points moved, {lost.Length} lost: {string.Join(' ', lost.Take(12))}");
            Assert.InRange(moved, 0, roads.Length / 50);
            Assert.Empty(lost);
        }
    }

    private static bool Near(HashSet<NavigationCellCoordinate> reached, Vector2 point, int cells)
    {
        int column = (int)point.X / PlaceBuildings.NavigationCellMeters, row = (int)point.Y / PlaceBuildings.NavigationCellMeters;
        for (int z = row - cells; z <= row + cells; z++) for (int x = column - cells; x <= column + cells; x++) if (reached.Contains(new(x, z))) return true;
        return false;
    }

    [Fact]
    public void NoBuildingStandsInWaterOnARoadOrInAnother()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        PlaceBuildings city = s_cologne.Value;
        const int bucket = 64;
        var near = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < city.Objects.Length; i++)
        {
            SettlementObject house = city.Objects[i];
            var (x, z) = (house.X / 1000 / bucket, house.Z / 1000 / bucket);
            if (!near.TryGetValue((x, z), out List<int>? list)) near.Add((x, z), list = []);
            list.Add(i);
            for (float across = -1; across <= 1; across += .25f)
                for (float ahead = -1; ahead <= 1; ahead += .25f)
                {
                    Vector2 point = At(house, across, ahead, 0);
                    Assert.Equal(0, place.Ground.WaterDepth(point.X, point.Y));
                    // The foundation reaches 1.5 m below the floor.
                    // The cathedral has a wall of stone below its floor instead.
                    Assert.InRange(house.Y / 1000f - place.Ground.Height(point.X, point.Y), SettlementCatalog.Models[house.Model].Name == "cathedral" ? -5 : -4, 1.5f);
                }
        }
        IEnumerable<int> Around(Vector2 point)
        {
            for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++) if (near.TryGetValue(((int)point.X / bucket + x, (int)point.Y / bucket + z), out List<int>? list)) foreach (int i in list) yield return i;
        }
        for (int i = 0; i < city.Objects.Length; i++)
            for (float across = -1; across <= 1; across += .5f)
                for (float ahead = -1; ahead <= 1; ahead += .5f)
                {
                    Vector2 point = At(city.Objects[i], across, ahead, .3f);
                    foreach (int other in Around(point)) Assert.False(other != i && Covers(city.Objects[other], point, .3f), $"{city.Objects[i]} stands in {city.Objects[other]}");
                }
        // The narrowest street is 4 m wide.
        foreach (Vector2 point in PlaceInfrastructureTests.Roads(place)) Assert.DoesNotContain(Around(point), i => Covers(city.Objects[i], point, -1.9f));
    }

    [Fact]
    public void TheClassesFollowTheRealBuildings()
    {
        PlaceBuildings city = s_cologne.Value;
        // The cathedral, the tower at the Mediapark and the works in Deutz.
        Assert.Contains(Near("cathedral", 40), static item => item.Class == PlaceBuildingClass.Church);
        HashSet<string> landmarks = [.. s_source.Value.Landmarks.Select(static landmark => landmark.Model)];
        Assert.All(city.Objects.Where(house => !landmarks.Contains(SettlementCatalog.Models[house.Model].Name)), static house => Assert.InRange((long)SettlementCatalog.Models[house.Model].Height * house.ScalePermille / 1_000_000f, 1, AirMovement.MinimumClearanceMeters - 1));
        int apart = 0, tall = 0;
        foreach (PlaceBuilding real in s_source.Value.Buildings.Where(static item => item.Floors >= 12))
        {
            (double x, double z) = (Middle(real.Outline, 0), Middle(real.Outline, 1));
            if (x is < 60 or > 4036 || z is < 60 or > 4036) continue;
            tall++;
            if (!city.Objects.Any(item => Math.Abs(item.X / 1000d - x) < 45 && Math.Abs(item.Z / 1000d - z) < 45 && SettlementCatalog.Models[item.Model].Name is "office_tall" or "apartment_tower")) { apart++; output.WriteLine($"{x:0} {z:0} {real.Use} {real.Floors} {real.HeightDecimeters}: " + string.Join(' ', city.Objects.Where(item => Math.Abs(item.X / 1000d - x) < 45 && Math.Abs(item.Z / 1000d - z) < 45).Select(item => SettlementCatalog.Models[item.Model].Name))); }
        }
        output.WriteLine($"{tall} real towers, {apart} without one in the game");
        Assert.InRange(tall, 20, 500);
        Assert.InRange(apart, 0, tall / 4);

        (SettlementObject House, PlaceBuildingClass Class)[] Near(string use, double reach)
        {
            PlaceBuilding real = s_source.Value.Buildings.First(item => item.Use == use);
            (double x, double z) = (Middle(real.Outline, 0), Middle(real.Outline, 1));
            return [.. city.Objects.Zip(city.Classes).Where(pair => Math.Abs(pair.First.X / 1000d - x) < reach && Math.Abs(pair.First.Z / 1000d - z) < reach)];
        }

        static double Middle(int[] outline, int axis) => outline.Where((_, i) => i % 2 == axis).Average() / 10;
    }

    [Fact]
    public void FamousBuildingsStandWhereTheAuthorPutThem()
    {
        PlaceBuildings city = s_cologne.Value;
        Assert.Equal(["cathedral", "station_hall", "romanesque_church", "fair_tower"], s_source.Value.Landmarks.Select(static landmark => landmark.Model));
        foreach (PlaceLandmark landmark in s_source.Value.Landmarks)
        {
            SettlementObject building = Assert.Single(city.Objects, item => SettlementCatalog.Models[item.Model].Name == landmark.Model);
            (Vector2 middle, Vector2 across, _) = Frame(building, 0);
            Assert.Equal((1000, new Vector2((float)landmark.Middle.X, (float)landmark.Middle.Z)), (building.ScalePermille, middle));
            (double sine, double cosine) = Math.SinCos(landmark.Degrees * Math.PI / 180);
            Assert.InRange(Vector2.Distance(across, new((float)cosine, (float)sine)), 0, .001f);
        }
        // Tracks end in front of the hall, because it has platforms of its own.
        SettlementObject hall = city.Objects.Single(static item => SettlementCatalog.Models[item.Model].Name == "station_hall");
        Assert.DoesNotContain(PlaceInfrastructureTests.Cologne.Value.Tracks, track => Covers(hall, new(track.X / 1000f, track.Z / 1000f), 0));
    }

    [Fact]
    public void ALineEndsAtTheWallsOfALandmark()
    {
        SettlementFootprint[] walls = [new(new(SettlementCatalog.IndexOf("cathedral"), 0, 0, 0, 0, 1000, 255)), new(new(SettlementCatalog.IndexOf("fair_tower"), 200_000, 0, 0, 0, 1000, 255))];
        Assert.Equal([(new(-100, 0), new(-75.05, 0)), (new(75.05, 0), new(192.4, 0)), (new(207.6, 0), new(300, 0))], PlaceLandmarks.Outside(walls, new(-100, 0), new(300, 0)).Select(Rounded));
        Assert.Equal([(new(-100, 50), new(300, 50))], PlaceLandmarks.Outside(walls, new(-100, 50), new(300, 50)));
        Assert.Empty(PlaceLandmarks.Outside(walls, new(-10, 0), new(10, 5)));

        static (PlacePoint, PlacePoint) Rounded((PlacePoint A, PlacePoint B) piece) => (Round(piece.A), Round(piece.B));
        static PlacePoint Round(PlacePoint point) => new(Math.Round(point.X, 6), Math.Round(point.Z, 6));
    }

    [Fact]
    public void TheMapKnowsTheWallsOfEveryHouse()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        PlaceBuildings city = s_cologne.Value;
        var state = new SettlementBuildingState(place.CreateMap(new("test", "Test", 4096, 4096, 2), [], [], [], city));
        Assert.Equal(city.Objects.Length, state.Buildings.Count);
        Assert.All(state.Buildings, building =>
        {
            SettlementObject house = city.Objects[building.ObjectIndex - place.Tracks.Length];
            Vector2 middle = new(house.X / 1000f, house.Z / 1000f), box = new(building.Bounds.Center.X, building.Bounds.Center.Z);
            Assert.InRange(Vector2.Distance(middle, box), 0, .1f);
        });
    }

    [Fact]
    public void TheSameSourceGivesTheSameHouses()
    {
        PlaceInfrastructure place = PlaceInfrastructureTests.Cologne.Value;
        var clock = Stopwatch.StartNew();
        PlaceBuildings second = PlaceBuildings.Create(s_source.Value, place);
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(s_cologne.Value.Objects, second.Objects);
        Assert.Equal(s_cologne.Value.Obstacles, second.Obstacles);
    }

    [Theory, MemberData(nameof(Plants))]
    public void NoSquadFitsIntoAPlant(string model) =>
        Assert.Equal(0, GarrisonRules.CapacityOf(SettlementCatalog.Models[SettlementCatalog.IndexOf(model)], 1000, out _));

    [Theory, MemberData(nameof(NewModels))]
    public void SquadsEnterDefendAndLoseEveryNewHouse(string model)
    {
        int reach = Math.Max(SettlementCatalog.Models[SettlementCatalog.IndexOf(model)].Width, SettlementCatalog.Models[SettlementCatalog.IndexOf(model)].Depth) / 2000 + 1;
        using var town = new SolidObstacleTests.Town(model, 0, reach: reach);
        int front = SettlementCatalog.Models[SettlementCatalog.IndexOf(model)].Depth / 2000 + 1;
        EntityId squad = town.Unit(UnitIds.RifleSquad, Blue, new(0, 0, front + 14));
        town.Match.Simulation.SubmitCommand(new MoveEntitiesCommand(Blue, [squad], town.Ground(default), town.Match.Simulation.CurrentTick,
            shape: new MoveShape { Enter = GarrisonPlace.OfHouse(0) }), town.Match.Simulation.CurrentTick.Next());
        town.Run(600);
        Assert.True(town.Entities.HasComponent<Garrison>(squad), "The squad did not enter.");
        // A tank attacks the house, and the squad holds out behind the walls.
        SettlementBuildingState houses = town.Match.Services.SettlementBuildings;
        town.Unit(UnitIds.MainBattleTank, Red, new(5, 0, front + 60));
        for (int second = 0; second < 40 && houses.GetCondition(0).Health == houses.GetCondition(0).MaximumHealth; second++) town.Run(10);
        Assert.InRange(town.Health(squad), 1, town.FullHealth(squad));
        Assert.InRange(houses.GetCondition(0).Health, 1, houses.GetCondition(0).MaximumHealth - 1);
        Vector3 middle = houses.Buildings[0].Bounds.Center;
        houses.ApplyDamage(0, int.MaxValue);
        houses.FlushGeometry();
        town.Run(3);
        Assert.Equal(SettlementBuildingStage.Rubble, houses.GetCondition(0).Stage);
        Assert.False(town.Entities.HasComponent<Garrison>(squad));
        Assert.InRange(houses.MaximumSpeedScale(middle, NavigationMovementClass.Tracked), .1f, .9f);
        Assert.True(town.Match.Services.Navigation.World.Grid.IsOpenGround(town.Position(squad), NavigationCapabilities.For(NavigationMovementClass.Infantry)));
    }

    private static (Vector2 Middle, Vector2 Across, Vector2 Half) Frame(in SettlementObject house, float inset)
    {
        SettlementModel model = SettlementCatalog.Models[house.Model];
        (float sin, float cos) = MathF.SinCos(house.YawCentidegrees * MathF.PI / 18000);
        return (new(house.X / 1000f, house.Z / 1000f), new(cos, -sin), new Vector2(model.Width, model.Depth) * house.ScalePermille / 2_000_000f - new Vector2(inset));
    }

    private static Vector2 At(in SettlementObject house, float across, float ahead, float inset)
    {
        (Vector2 middle, Vector2 along, Vector2 half) = Frame(house, inset);
        return middle + along * across * half.X + new Vector2(-along.Y, along.X) * ahead * half.Y;
    }

    private static bool Covers(in SettlementObject house, Vector2 point, float inset)
    {
        (Vector2 middle, Vector2 along, Vector2 half) = Frame(house, inset);
        Vector2 way = point - middle;
        return MathF.Abs(Vector2.Dot(way, along)) < half.X && MathF.Abs(Vector2.Dot(way, new(-along.Y, along.X))) < half.Y;
    }
}
