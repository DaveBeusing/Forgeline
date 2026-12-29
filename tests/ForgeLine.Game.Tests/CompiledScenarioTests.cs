using System.Security.Cryptography;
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
        Assert.Equal(33, MatchAuthoritativeSnapshot.CurrentSchemaVersion);
        using var independent = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, enableDebugCapture: true), TestContext.Current.CancellationToken);
        var initialState = MatchAuthoritativeSnapshot.Capture(runtime);
        string initial = initialState.ComputeSha256();
        Assert.Equal("B50C19F73922B9DA57028DF8897295EAFE2AA1A27F0DC6873125012938F448F2",
            (initialState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(initial, MatchAuthoritativeSnapshot.Capture(independent).ComputeSha256());
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        independent.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        var afterTwentyState = MatchAuthoritativeSnapshot.Capture(runtime);
        string afterTwenty = afterTwentyState.ComputeSha256();
        Assert.Equal("A232416DEFC51884514A9F346C233FFB1B56C967757D05AAA0B1F967A35CDFB9",
            (afterTwentyState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(afterTwenty, MatchAuthoritativeSnapshot.Capture(independent).ComputeSha256());
        Assert.NotEqual("E8A27383CE21EFE848672254CAA4D2E1F7ECD9912E59F174C6762E9884E0324C", initial);
        Assert.NotEqual("14D58A81A68CC2437CA714001BB323859E04A9F4D759D77BBF16F614A2606E99", afterTwenty);
        // The identity of the content is part of the state, so these four values change with every new unit or building.
        // The identity of the content is part of the state, so these four values change with every new unit or building.
        // Schema 24: independently captured by the Headless host with seed 2026, Validation, ticks 0/20 and --save-output.
        // Schema 25 only changes the rules of maps with settlements and later ones only the cover in a fight and orders to enter buildings, so everything but the number is still the same here.
        string initialBefore = (initialState with { SchemaVersion = 24 }).ComputeSha256();
        string afterTwentyBefore = (afterTwentyState with { SchemaVersion = 24 }).ComputeSha256();
        Assert.True(initialBefore == "47A316CD966E1E1F077A80C01E4D5DA21D64C65356FA376C4B7790A05817C724" &&
            afterTwentyBefore == "66B9F8651E8E932CF68529E3DA25BEA911832C6B9128F30933813AE8EF420E90",
            $"Unexpected checksums {initialBefore} and {afterTwentyBefore}.");
        var report = BattlefieldOperationalGeographyValidator.Validate(runtime.Battlefield, runtime.Terrain,
            new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = 0.5f },
            new NavigationSectorSettings { SectorSizeCells = 8 });
        Assert.Equal(71, report.ReachabilityChecks);
        Assert.Equal(2, report.AlternateNavigationChecks);
        Assert.Equal(2, report.AlternateRoadChecks);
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
