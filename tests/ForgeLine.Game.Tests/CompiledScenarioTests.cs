using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class CompiledScenarioTests
{
    [Fact]
    public void ProductiveCompiledStartHasCurrentCheckpointsAndUnchangedGeography()
    {
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, enableDebugCapture: true), TestContext.Current.CancellationToken);
        Assert.Equal(ScenarioRegistry.CentralDivideDescriptor.Identity, runtime.RuntimeSettings.Composition.Identity);
        BattlefieldMapArtifact.Capture(CentralDivideBattlefield.Create()).ValidateMatches(runtime.Battlefield);
        Assert.Equal(41, MatchAuthoritativeSnapshot.CurrentSchemaVersion);
        using var independent = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, enableDebugCapture: true), TestContext.Current.CancellationToken);
        var captured = MatchAuthoritativeSnapshot.Capture(runtime);
        var initialState = WithoutLastPush(captured);
        string initial = initialState.ComputeSha256();
        Assert.Equal("6277825C2DBC20BD75863E966B7C5E16252759C21F1AD41BBAAC718218E7CEBF",
            (initialState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("8E8409B83CC0FEC10B8740E099BC3BA9E27680D51E3C6F45AB8CCD4013F88C9C",
            (initialState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(captured.ComputeSha256(), MatchAuthoritativeSnapshot.Capture(independent).ComputeSha256());
        Assert.NotEqual(captured.ComputeSha256(), initial);
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        independent.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        var afterTwentyState = WithoutLastPush(MatchAuthoritativeSnapshot.Capture(runtime));
        string afterTwenty = afterTwentyState.ComputeSha256();
        Assert.Equal("39D69150386B8AD945AE783170C28F43685828019506AFD7FEAF197A07EFDF03",
            (afterTwentyState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("4FBC4B965F32B133B346339DAEDE15D9F86C75496F933B330D4097F3BD07F7FC",
            (afterTwentyState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(afterTwenty, WithoutLastPush(MatchAuthoritativeSnapshot.Capture(independent)).ComputeSha256());
        Assert.NotEqual("E8A27383CE21EFE848672254CAA4D2E1F7ECD9912E59F174C6762E9884E0324C", initial);
        Assert.NotEqual("14D58A81A68CC2437CA714001BB323859E04A9F4D759D77BBF16F614A2606E99", afterTwenty);
        // The identity of the content is part of the state, so these four values change with every new unit or building.
        // Schema 24: independently captured by the Headless host with seed 2026, Validation, ticks 0/20 and --save-output.
        // Schema 26 only changes the rules of maps with settlements and later ones only the cover in a fight and orders to enter buildings, so everything but the number is still the same here.
        string initialBefore = (initialState with { SchemaVersion = 25 }).ComputeSha256();
        string afterTwentyBefore = (afterTwentyState with { SchemaVersion = 25 }).ComputeSha256();
        Assert.True(initialBefore == "329D33460C8ADC8162227D16F359EDB23F271F1664146EABED70E97E6E2B476E" &&
            afterTwentyBefore == "18C37B127C0CC546913825B10F3573166C60B8662A3827D2AA350970E29D0159",
            $"Unexpected checksums {initialBefore} and {afterTwentyBefore}.");
        var report = BattlefieldOperationalGeographyValidator.Validate(runtime.Battlefield, runtime.Terrain,
            new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = 0.5f },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        Assert.Equal(71, report.ReachabilityChecks);
        Assert.Equal(2, report.AlternateNavigationChecks);
        Assert.Equal(2, report.AlternateRoadChecks);
    }

    // The checksums above were recorded before the opponent got its last push. Its two values are left out here,
    // which also proves that nothing else in a new match has changed.
    private static MatchAuthoritativeSnapshot WithoutLastPush(MatchAuthoritativeSnapshot state)
    {
        int left = 0;
        var stores = state.Entities.ComponentStores.Select(store => store with
        {
            Components = store.Components.Select(component => component with
            {
                Json = Regex.Replace(component.Json, ""","(?:LastOffensiveTick|LastPush)":(?:\{[^{}]*\}|[^,{}]+)""", _ => { left++; return ""; })
            }).ToArray()
        }).ToArray();
        // Both opponents of the validation match.
        Assert.Equal(4, left);
        return state with { Entities = state.Entities with { ComponentStores = stores } };
    }

    [Fact]
    public void RegisteredArtifactValueChangesActualResourceState()
    {
        string root = Path.Combine(Path.GetTempPath(), "forgeline-scenario-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var artifact = BattlefieldMapArtifact.Deserialize(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "maps", ScenarioRegistry.CentralDivideMapPath)));
            artifact.Resources[0] = artifact.Resources[0] with { TotalQuantity = 12345 };
            artifact = artifact with { MapRevision = 2 };
            byte[] bytes = artifact.Serialize();
            string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var descriptor = ScenarioRegistry.CentralDivideDescriptor with
            {
                Key = "test.compiled-resource.v1",
                Identity = ScenarioRegistry.CentralDivideDescriptor.Identity with { MapSha256 = digest, MapRevision = 2 }
            };
            string path = Path.Combine(root, descriptor.MapPath);
            File.WriteAllBytes(path, bytes);
            File.WriteAllText(path + ".sha256", digest);
            var registry = new ScenarioRegistry(root, [descriptor]);
            var composition = registry.Resolve(descriptor.Key);
            using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation) with { Composition = composition }, TestContext.Current.CancellationToken);
            Assert.Equal(12345, runtime.Simulation.Entities.GetComponent<ResourceDeposit>(runtime.BattlefieldRuntime.ResourceEntities[0]).RemainingQuantity);
            Assert.Equal(descriptor.Identity, runtime.RuntimeSettings.Composition.Identity);
            File.AppendAllText(path, " ");
            Assert.Throws<InvalidOperationException>(() => registry.Resolve(descriptor.Key));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void MissingTamperedUnknownAndEscapingMapsFailExplicitly()
    {
        string root = Path.Combine(Path.GetTempPath(), "forgeline-scenario-" + Guid.NewGuid().ToString("N"));
        var registry = new ScenarioRegistry(root, [ScenarioRegistry.CentralDivideDescriptor]);
        Assert.Throws<DirectoryNotFoundException>(() => registry.Resolve(CentralDivideScenario.CompositionKey));
        Assert.False(Assert.Single(registry.Inspect()).Available);
        Assert.Throws<InvalidOperationException>(() => registry.Resolve("unknown"));
        Assert.Throws<ArgumentException>(() => new ScenarioRegistry(root, [ScenarioRegistry.CentralDivideDescriptor with { MapPath = "../escape.json" }]));
        Assert.Throws<ArgumentException>(() => new ScenarioRegistry(root, [ScenarioRegistry.CentralDivideDescriptor with { MapPath = Path.GetFullPath("escape.json") }]));
        Assert.Throws<ArgumentException>(() => new ScenarioRegistry(root, [ScenarioRegistry.CentralDivideDescriptor, ScenarioRegistry.CentralDivideDescriptor]));
    }
}
