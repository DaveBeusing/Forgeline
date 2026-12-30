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
        Assert.Equal(39, MatchAuthoritativeSnapshot.CurrentSchemaVersion);
        using var independent = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, enableDebugCapture: true), TestContext.Current.CancellationToken);
        var captured = MatchAuthoritativeSnapshot.Capture(runtime);
        var initialState = WithoutLastPush(captured);
        string initial = initialState.ComputeSha256();
        Assert.Equal("A0CDDEFA3D26043702CE045F1381D6FC06ADE9D0C2BC98D18A84FDD612EAC588",
            (initialState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("F6940616881C867186ED7471B947A3255DE9FAB57B7F07304E85621D0608AD33",
            (initialState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(captured.ComputeSha256(), MatchAuthoritativeSnapshot.Capture(independent).ComputeSha256());
        Assert.NotEqual(captured.ComputeSha256(), initial);
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        independent.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        var afterTwentyState = WithoutLastPush(MatchAuthoritativeSnapshot.Capture(runtime));
        string afterTwenty = afterTwentyState.ComputeSha256();
        Assert.Equal("B708CE28600479A963C02C3A713FD431DA35AEF230730F1C211E2F8EF6E3DEC2",
            (afterTwentyState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("60932544E2B91BDCFC76580215B72611BF81926989C33F706F51A78A4E8A113E",
            (afterTwentyState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(afterTwenty, WithoutLastPush(MatchAuthoritativeSnapshot.Capture(independent)).ComputeSha256());
        Assert.NotEqual("E8A27383CE21EFE848672254CAA4D2E1F7ECD9912E59F174C6762E9884E0324C", initial);
        Assert.NotEqual("14D58A81A68CC2437CA714001BB323859E04A9F4D759D77BBF16F614A2606E99", afterTwenty);
        // The identity of the content is part of the state, so these four values change with every new unit or building.
        // Schema 24: independently captured by the Headless host with seed 2026, Validation, ticks 0/20 and --save-output.
        // Schema 26 only changes the rules of maps with settlements and later ones only the cover in a fight and orders to enter buildings, so everything but the number is still the same here.
        string initialBefore = (initialState with { SchemaVersion = 25 }).ComputeSha256();
        string afterTwentyBefore = (afterTwentyState with { SchemaVersion = 25 }).ComputeSha256();
        Assert.True(initialBefore == "C480C7818410DA4BDDFCA4A6C520673AAF1E92B17C33C2CAF77221008D42917D" &&
            afterTwentyBefore == "FC3B0C42F60B919ED1D854D933E63DCDE71E86B0CA6478DA823D9AAA6ABA3362",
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
