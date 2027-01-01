using System.Diagnostics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

/// <summary>The places that ship with the game, as New Game and a save use them.</summary>
public sealed class RealPlaceTests(ITestOutputHelper output)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public static TheoryData<string> Places => [.. RealPlaces.All.Select(static place => place.Id)];
    public static TheoryData<string, int> Versions => [.. RealPlaces.Older.Concat(RealPlaces.All).Select(static place => (place.Id, place.Version))];

    [Theory]
    [MemberData(nameof(Versions))]
    public void TheShippedPlaceIsTheOneFromTheSource(string id, int version)
    {
        RealPlace place = RealPlaces.Older.Concat(RealPlaces.All).Single(place => place.Id == id && place.Version == version);
        PlacePackage shipped = PlacePackage.FromFile(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "maps", place.FileName)), place.Sha256);
        PlacePackage made = PlacePackage.Compile(PlaceSource.Load(Path.Combine(Root(), "assets", "source", "maps", id)), version, Token);
        output.WriteLine($"shipped {shipped.Sha256}, made {made.Sha256}");

        Assert.Equal(place.Name, shipped.Map.Metadata.DisplayName);
        Assert.Equal(made.Map.Metadata, shipped.Map.Metadata);
        Assert.Equal(made.Ground.Diagnostics.TerrainSha256, shipped.Ground.Diagnostics.TerrainSha256);
        Assert.Equal(made.Map.Starts, shipped.Map.Starts);
        Assert.Equal(made.Map.Resources, shipped.Map.Resources);
        Assert.Equal(made.Map.Sites, shipped.Map.Sites);
        Assert.Equal(made.Map.RoadEdges, shipped.Map.RoadEdges);
        Assert.Equal(made.Map.Crossings, shipped.Map.Crossings);
        Assert.Equal(made.Map.Waters.Count, shipped.Map.Waters.Count);
        Assert.Equal(made.Map.StaticNavigationObstacles.Count, shipped.Map.StaticNavigationObstacles.Count);
        Assert.Equal(made.Map.TacticalAreas.Woods!.Sha256, shipped.Map.TacticalAreas.Woods!.Sha256);
        Assert.Equal(made.Map.Settlement.Streets, shipped.Map.Settlement.Streets);
        // Turned positions can differ by a millimeter between platforms. The shipped place stays the reviewed one.
        Assert.Equal(made.Map.Settlement.Objects.Count, shipped.Map.Settlement.Objects.Count);
        Assert.All(made.Map.Settlement.Objects.Zip(shipped.Map.Settlement.Objects), static pair =>
            Assert.True(pair.First.Model == pair.Second.Model && Math.Abs(pair.First.X - pair.Second.X) <= 1 && Math.Abs(pair.First.Y - pair.Second.Y) <= 1 && Math.Abs(pair.First.Z - pair.Second.Z) <= 1));
    }

    [Fact]
    public void EveryPlantStandsOnAPlace()
    {
        IEnumerable<string> models = RealPlaces.All.SelectMany(static place => ScenarioRegistry.Default.Resolve(place.KeyFor(place.Climates[0])).Battlefield.Settlement.Objects)
            .Select(static item => SettlementCatalog.Models[item.Model].Name);
        Assert.Empty(PlaceBuildingTests.PlantNames.Except(models));
    }

    /// <summary>In Ruhrort the roads lie lower than the bases, behind steep banks. Trucks gave up there and stood still with their load.</summary>
    [Fact]
    public void BothSidesSupplyThemselvesBehindTheBanksOfRuhrort()
    {
        RealPlace place = Find("ruhrort");
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 100,
            composition: ScenarioRegistry.Default.Resolve(place.KeyFor(place.Climates[0]))), Token);
        EntityRegistry entities = match.Simulation.Entities;
        var loads = new Dictionary<EntityId, (PlayerId Owner, double Quantity)>();
        var unloaded = new Dictionary<PlayerId, double>();
        for (int step = 0; step < 300; step++)
        {
            match.Simulation.RunTicks(20, Token);
            foreach (EntityId truck in entities.Query<CargoTransport>())
            {
                CargoTransport transport = entities.GetComponent<CargoTransport>(truck);
                double now = match.Inventories.GetTotalQuantity(transport.CargoInventory);
                if (loads.TryGetValue(truck, out var before) && now < before.Quantity)
                    unloaded[transport.Owner] = unloaded.GetValueOrDefault(transport.Owner) + before.Quantity - now;
                loads[truck] = (transport.Owner, now);
            }
        }
        output.WriteLine(string.Join(", ", unloaded.Select(static side => $"player {side.Key.Value}: {side.Value:0}")));
        // Before, each side brought 240 in five times as long.
        foreach (BattlefieldStartPosition start in match.Battlefield.Starts) Assert.True(unloaded.GetValueOrDefault(start.Player) >= 360);
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void EveryMatchTypeOfAPlaceIsTheSameInASaveAndAReplay(string id)
    {
        RealPlace place = Find(id);
        var clock = Stopwatch.StartNew();
        MatchComposition composition = ScenarioRegistry.Default.Resolve(place.KeyFor(place.Climates[0]));
        output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s to load {place.Name}");
        foreach (SkirmishMatchType type in new[] { SkirmishMatchType.Annihilation, SkirmishMatchType.FrontLine, SkirmishMatchType.HoldTheLine })
        {
            MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 2026, composition: composition);
            Assert.Equal(PlaceBuildings.NavigationCellMeters, settings.Scenario.NavigationCellSizeMeters);
            settings = settings with
            {
                Participants = CentralDivideScenario.CreateDefaultParticipants(false, true),
                Scenario = settings.Scenario with { MatchType = type, PointGoal = type == SkirmishMatchType.FrontLine ? FrontLineRules.PointGoals[0] : 0, HoldTheLineDifficulty = type == SkirmishMatchType.HoldTheLine ? HoldTheLineRules.Difficulties[0] : (OpponentDifficultyId?)null }
            };
            clock.Restart();
            using MatchRuntime match = MatchRuntime.Create(settings, Token);
            output.WriteLine($"{type}: {clock.Elapsed.TotalSeconds:0.0} s to create the match");
            match.Simulation.RunTicks(200, Token);
            MatchSaveData save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(match)));
            Assert.Equal(place.Sha256, save.Configuration.Identity!.MapSha256);
            using MatchRuntime restored = MatchPersistenceService.Restore(save, _ => composition);
            match.Simulation.RunTicks(60, Token);
            restored.Simulation.RunTicks(60, Token);
            Assert.Equal(MatchAuthoritativeSnapshot.Capture(match).ComputeSha256(), MatchAuthoritativeSnapshot.Capture(restored).ComputeSha256());
            MatchReplayData replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(match)));
            using MatchRuntime played = MatchPersistenceService.PlayReplay(replay, _ => composition);
            Assert.Equal(match.Simulation.CurrentTick, played.Simulation.CurrentTick);
        }
    }

    [Fact]
    public void EveryClimateIsAMatchOfItsOwnOnTheSameGround()
    {
        foreach (RealPlace place in RealPlaces.All)
        {
            Assert.Equal(BiomeProfiles.Temperate, place.Climates[0]);
            Assert.Equal(place.Climates.Count, place.Climates.Select(place.KeyFor).Distinct().Count());
        }
        RealPlace cologne = Find("cologne");
        MatchComposition winter = ScenarioRegistry.Default.Resolve(cologne.KeyFor(BiomeProfiles.Winter));
        Assert.Equal(BiomeProfiles.Winter, winter.Battlefield.TerrainVisual.BiomeProfileId);
        Assert.Equal(cologne.Sha256, winter.Identity!.MapSha256);
        Assert.NotNull(winter.Place);
        Assert.All(ScenarioRegistry.Default.Inspect(), static entry => Assert.True(entry.Available, entry.Error));
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void EveryPlaceHasFairFields(string id)
    {
        MatchComposition place = ScenarioRegistry.Default.Resolve(Find(id).KeyFor(BiomeProfiles.Temperate));
        ResourceFieldTests.AssertFields(place.Battlefield, place.CreateTerrain(place.Battlefield), level: false);
        StrategicMapAuditReport audit = StrategicMapAudit.Analyze(place.Battlefield, place.CreateTerrain(place.Battlefield), PlaceLayoutFinder.Rules, cancellationToken: Token);
        Assert.Null(ProceduralStrategicLayoutGenerator.FindFieldFault(place.Battlefield, audit));
        foreach (var ways in audit.Routes.Where(static route => route.State == "Baseline" && route.Movement == "Wheeled").GroupBy(static route => route.Target))
            output.WriteLine($"{ways.Key}: {string.Join(" / ", ways.OrderBy(static way => way.Player).Select(static way => $"{way.AccessibleDistanceMeters:0}"))} m");
        // The places from before the fields stay for saves and replays.
        Assert.Contains(ScenarioRegistry.Default.Descriptors, descriptor => descriptor.Key == $"place.{id}.v1");
    }

    [Fact]
    public void ADamagedPlaceIsRefused()
    {
        RealPlace place = Find("cologne");
        byte[] file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "maps", place.FileName));
        Assert.Throws<InvalidDataException>(() => PlacePackage.FromFile(file, new string('0', 64)));
        Assert.Throws<InvalidDataException>(() => PlacePackage.FromFile(file.AsSpan(1), place.Sha256));
        file[file.Length / 2] ^= 64;
        Assert.ThrowsAny<Exception>(() => PlacePackage.Verify(file, place.Sha256));
    }

    private static RealPlace Find(string id) => RealPlaces.All.Single(place => place.Id == id);

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("The repository was not found.");
    }
}
