using System.Numerics;
using System.Text;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class WorldPresentationTests
{
    [Fact]
    public void StaticDressingPublishesRootedNonInteractiveInstancesWithoutChangingReplayState()
    {
        using var reference = CentralDivideScenario.Create(seed: 831);
        using var scenario = CentralDivideScenario.Create(seed: 831);
        var buffer = new PresentationSnapshotBuffer();
        var gateway = new PlayerCommandGateway(scenario.Simulation, scenario.Services.BuildingCommands,
            scenario.BattlefieldRuntime.MatchStateEntity);
        scenario.Simulation.RegisterTickObserver(new PresentationExtractor(buffer,
            new PresentationExtractionContext(scenario, new(1), new PresentationInteractionState(), gateway)));
        reference.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        scenario.Simulation.RunTicks(4, TestContext.Current.CancellationToken);
        Assert.Equal(MatchAuthoritativeSnapshot.Capture(reference).ComputeSha256(),
            MatchAuthoritativeSnapshot.Capture(scenario).ComputeSha256());
        string hash = MatchAuthoritativeSnapshot.Capture(scenario).ComputeSha256();
        const string historicalSchemaOne = "848FABF78754FA4136EB56D03B5059B5FAA2EC91F2C145CA2FFA022C7251549B";
        const string historicalSchemaTwo = "424C217FBDEB400FFAB3FC5A303C67467C9E3C7F68332AAA69110DF7DADC9729";
        Assert.Equal(39, MatchAuthoritativeSnapshot.CurrentSchemaVersion);
        Assert.NotEqual(historicalSchemaOne, hash);
        Assert.NotEqual(historicalSchemaTwo, hash);
        // Independently captured from the authoritative seed-831 match at tick 4 without an observer.
        Assert.NotEqual("C215439B40D364B018404DAEFDABD65039595E4AF88F087AB67F41878B31A407", hash);
        Assert.NotEqual("26F32C324EAEF026D560BD7354789A53524D9ECE454AC368109111CAEC33EF15", hash);
        Assert.NotEqual("D5454ED28E1912748AC25D19085FC5FC80DAE092CC0AA341C54A916B44548257", hash);
        Assert.NotEqual("233C04BDCCB997546FEAD940CE4542A0FB2A2CA43936AEDA59A19CF9B32B2E6A", hash);
        // Independently captured without a presentation observer, seed 831 at tick 4.
        // The schema-23 projection preserves the historical pre-impact simulation state.
        Assert.Equal("22F74168C0693613314C76F92770E582736E0870B72552778E8244257F7D80FC",
            (MatchAuthoritativeSnapshot.Capture(reference) with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal("D0A33129F3A402B1C2268C66339969394C471599B789D7EEC3DBFD4BC60364E8",
            (MatchAuthoritativeSnapshot.Capture(reference) with { SchemaVersion = 24 }).ComputeSha256());
        // Schema 26 only changes the rules of maps with settlements and later ones only the cover in a fight and orders to enter buildings, so everything but the number is the same here.
        Assert.Equal("F06E216473A7EADEC43AF6DF3863AD0F83B420FE67912A7260EA90D4D689E452",
            (MatchAuthoritativeSnapshot.Capture(scenario) with { SchemaVersion = 25 }).ComputeSha256());
        Assert.True(buffer.TryReadLatest(out var snapshot));
        var dressing = snapshot.Instances.ToArray().Where(x => x.Entity.Index >= 0xE000_0000U && x.Entity.Index < 0xF000_0000U).ToArray();
        int authoredDressing=scenario.Battlefield.WorldObjects.Count(x=>x.PresentationOnly);
        Assert.Equal(authoredDressing,dressing.Count(x=>!x.InfrastructureFeature.IsSpecified));
        // Crossing approaches, and roads in pieces that follow the ground instead of one slab per edge.
        int roads=CrossingVisualLayout.Create(scenario.Battlefield,scenario.Terrain).Roads.Count;
        Assert.Equal(234+roads,dressing.Count(x=>x.InfrastructureFeature.IsSpecified));
        Assert.Equal(authoredDressing+234+roads,dressing.Length);
        Assert.Equal(roads,snapshot.Instances.ToArray().Count(x=>x.InfrastructureFeature.Kind is
            InfrastructurePresentationKind.RoadSegment or InfrastructurePresentationKind.RoadShoulder)-234);
        Assert.All(dressing, item =>
        {
            Assert.False(scenario.Simulation.Entities.IsAlive(item.Entity));
            Assert.False(item.WorldFeature.Inspectable);
            Assert.Equal(SelectablePresentationMetadata.None, item.Selectable);
        });
        foreach (var item in snapshot.Instances.ToArray().Where(x => x.WorldFeature.Kind == WorldPresentationKind.Vegetation))
        {
            Assert.True(scenario.Terrain.TrySampleHeight(item.Transform.Position.X, item.Transform.Position.Z, out float ground));
            Assert.Equal(ground, item.Transform.Position.Y, 5);
        }
    }

    [Fact]
    public void CentralDivideTerrainProfileDefinesAllInitialMaterialSlots()
    {
        TerrainPresentationProfile profile =
            TerrainPresentationProfile.CreateCentralDivide();

        foreach (TerrainMaterialSlot slot in
                 Enum.GetValues<TerrainMaterialSlot>())
        {
            TerrainMaterialDefinition material =
                profile.GetMaterial(slot);

            Assert.False(
                string.IsNullOrWhiteSpace(
                    material.AssetId));
        }

        Vector4 field =
            profile.SampleBaseColor(
                new Vector3(300.0f, 6.0f, 300.0f),
                Vector3.UnitY);
        Vector4 road =
            profile.SampleBaseColor(
                new Vector3(800.0f, 6.0f, 1_536.0f),
                Vector3.UnitY);

        Assert.NotEqual(field, road);
    }

    [Fact]
    public void MissingTerrainSlotUsesDeterministicFallback()
    {
        var profile =
            new TerrainPresentationProfile(
                [
                    new TerrainMaterialDefinition(
                        TerrainMaterialSlot.GrassGround,
                        "material.world.terrain.grass_ground",
                        new Vector3(0.2f, 0.3f, 0.15f),
                        0.9f,
                        0.0f)
                ]);

        TerrainMaterialDefinition fallback =
            profile.GetMaterial(
                TerrainMaterialSlot.Concrete);

        Assert.Equal(
            "material.world.terrain.dirt",
            fallback.AssetId);
    }

    [Fact]
    public void RuntimeTerrainMaterialOverridesFallbackWhenAvailable()
    {
        string runtimeRoot =
            Path.Combine(
                Path.GetTempPath(),
                "forgeline-terrain-runtime-" +
                Guid.NewGuid().ToString("N"));
        string runtimePath =
            "materials/world/terrain/grass_ground.flasset";

        try
        {
            byte[] payload =
                Encoding.UTF8.GetBytes(
                    """
                    {
                      "baseColorFactor": [0.61, 0.27, 0.13, 1.0],
                      "metallicFactor": 0.25,
                      "roughnessFactor": 0.55
                    }
                    """);

            RuntimeAssetFile.Write(
                Path.Combine(
                    runtimeRoot,
                    runtimePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar)),
                RuntimeAssetType.Material,
                ReadOnlySpan<byte>.Empty,
                payload);

            var manifest =
                new RuntimeAssetManifest
                {
                    CompilerVersion = "test",
                    Assets =
                    [
                        new RuntimeAssetRecord
                        {
                            Id = "material.world.terrain.grass_ground",
                            Type = RuntimeAssetType.Material,
                            SourcePath = "world/materials/terrain/grass_ground.material.json",
                            RuntimePath = runtimePath,
                            SourceHash = "source",
                            BuildHash = "build",
                            RuntimeVersion = 1,
                            CompilerVersion = "test"
                        }
                    ]
                };

            Directory.CreateDirectory(
                runtimeRoot);
            File.WriteAllText(
                Path.Combine(
                    runtimeRoot,
                    RuntimeAssetCatalog.ManifestFileName),
                JsonSerializer.Serialize(
                    manifest,
                    RuntimeAssetCatalog.CreateJsonOptions()));

            RuntimeAssetCatalog catalog =
                RuntimeAssetCatalog.Load(
                    runtimeRoot);
            TerrainPresentationProfile profile =
                TerrainPresentationProfile.CreateCentralDivide(
                    catalog);

            TerrainMaterialDefinition grass =
                profile.GetMaterial(
                    TerrainMaterialSlot.GrassGround);
            Assert.Equal(
                new Vector3(
                    0.61f,
                    0.27f,
                    0.13f),
                grass.BaseColor);
            Assert.Equal(
                0.55f,
                grass.Roughness);
            Assert.Equal(
                0.25f,
                grass.Metallic);

            TerrainMaterialDefinition dirt =
                profile.GetMaterial(
                    TerrainMaterialSlot.Dirt);
            Assert.Equal(
                new Vector3(
                    0.42f,
                    0.32f,
                    0.21f),
                dirt.BaseColor);
        }
        finally
        {
            if (Directory.Exists(
                    runtimeRoot))
            {
                Directory.Delete(
                    runtimeRoot,
                    recursive: true);
            }
        }
    }

    [Fact]
    public void WorldCatalogProvidesLodsAndStrategicDepositSymbols()
    {
        WorldFeaturePresentationMetadata feature =
            new(
                WorldVisualId.ResourceRareElements,
                WorldPresentationKind.ResourceDeposit,
                ResourceDepositPresentationState.Untouched,
                Inspectable: true);

        WorldPresentationDefinition definition =
            WorldPresentationCatalog.Get(
                feature.Visual);

        Assert.Equal(
            "material.world.symbol.resource.rare_elements",
            definition.StrategicSymbolAssetId);
        Assert.Equal(
            WorldAssetLod.High,
            WorldPresentationCatalog.SelectLod(
                feature,
                definition.ReducedLodDistance - 1.0f));
        Assert.Equal(
            WorldAssetLod.Reduced,
            WorldPresentationCatalog.SelectLod(
                feature,
                definition.ReducedLodDistance));
    }

    [Fact]
    public void ExtractorPublishesUntouchedActiveAndDepletedDepositStates()
    {
        var simulation =
            new SimulationCoordinator();
        var buffer =
            new PresentationSnapshotBuffer();
        simulation.RegisterTickObserver(
            new PresentationExtractor(
                buffer));

        EntityId untouched =
            AddDeposit(
                simulation,
                ResourceDeposit.Restore(
                    ResourceIds.FerrousOre,
                    BoundsAt(0.0f),
                    1_000.0,
                    1_000.0,
                    10.0));

        EntityId active =
            AddDeposit(
                simulation,
                ResourceDeposit.Restore(
                    ResourceIds.Silicates,
                    BoundsAt(20.0f),
                    1_000.0,
                    650.0,
                    10.0));

        EntityId depleted =
            AddDeposit(
                simulation,
                ResourceDeposit.Restore(
                    ResourceIds.RareElements,
                    BoundsAt(40.0f),
                    1_000.0,
                    0.0,
                    10.0));

        simulation.AdvanceOneTick();

        Assert.True(
            buffer.TryReadLatest(
                out PresentationSnapshot snapshot));

        Assert.Equal(
            ResourceDepositPresentationState.Untouched,
            StateFor(snapshot, untouched));
        Assert.Equal(
            ResourceDepositPresentationState.Active,
            StateFor(snapshot, active));
        Assert.Equal(
            ResourceDepositPresentationState.Depleted,
            StateFor(snapshot, depleted));
    }

    private static EntityId AddDeposit(
        SimulationCoordinator simulation,
        ResourceDeposit deposit)
    {
        EntityId entity =
            simulation.Entities.CreateEntity();

        simulation.Entities.AddComponent(
            entity,
            deposit);
        simulation.Entities.AddComponent(
            entity,
            new WorldTransform(
                deposit.Bounds.Center,
                Quaternion.Identity,
                new Vector3(12.0f, 4.0f, 12.0f)));
        WorldPresentationIdentity world =
            WorldPresentationIdentity.ForResource(
                deposit.ResourceId);
        simulation.Entities.AddComponent(
            entity,
            new VisualIdentity(
                checked(4_000u + (uint)world.Visual)));
        simulation.Entities.AddComponent(
            entity,
            world);

        return entity;
    }

    private static ResourceDepositPresentationState StateFor(
        PresentationSnapshot snapshot,
        EntityId entity) =>
        snapshot.Instances
            .ToArray()
            .Single(
                instance =>
                    instance.Entity == entity)
            .WorldFeature
            .ResourceState;

    private static AxisAlignedBounds BoundsAt(
        float x) =>
        new(
            new Vector3(
                x - 5.0f,
                0.0f,
                -5.0f),
            new Vector3(
                x + 5.0f,
                5.0f,
                5.0f));
}
