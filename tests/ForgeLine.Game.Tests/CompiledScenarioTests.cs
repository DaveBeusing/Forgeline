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
        Assert.Equal(37, MatchAuthoritativeSnapshot.CurrentSchemaVersion);
        using var independent = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026, enableDebugCapture: true), TestContext.Current.CancellationToken);
        var captured = MatchAuthoritativeSnapshot.Capture(runtime);
        var initialState = WithoutLastPush(captured);
        string initial = initialState.ComputeSha256();
        Assert.Equal("A57D14278CB26529CA5A0ECAA2FD6119DABE28215EC0CC13B9777B29636671D3",
            (initialState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("636D2F1DDBA55A003FAE52EE0D9E551D19CC42CF834F35E73EF827374E868EE9",
            (initialState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(captured.ComputeSha256(), MatchAuthoritativeSnapshot.Capture(independent).ComputeSha256());
        Assert.NotEqual(captured.ComputeSha256(), initial);
        runtime.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        independent.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        var afterTwentyState = WithoutLastPush(MatchAuthoritativeSnapshot.Capture(runtime));
        string afterTwenty = afterTwentyState.ComputeSha256();
        Assert.Equal("DEC2D0E3DCCA14A6E8F4CFC402EFB82C7B94581A2F969660F632E1536E4405D8",
            (afterTwentyState with { SchemaVersion = 24 }).ComputeSha256());
        Assert.Equal("44688A03A32645D8DE87B6E95C6F8B09BA98CF546308F13F94DB9F72C75FACB0",
            (afterTwentyState with { SchemaVersion = 23 }).ComputeSha256());
        Assert.Equal(afterTwenty, WithoutLastPush(MatchAuthoritativeSnapshot.Capture(independent)).ComputeSha256());
        Assert.NotEqual("E8A27383CE21EFE848672254CAA4D2E1F7ECD9912E59F174C6762E9884E0324C", initial);
        Assert.NotEqual("14D58A81A68CC2437CA714001BB323859E04A9F4D759D77BBF16F614A2606E99", afterTwenty);
        // The identity of the content is part of the state, so these four values change with every new unit or building.
        // Schema 24: independently captured by the Headless host with seed 2026, Validation, ticks 0/20 and --save-output.
        // Schema 26 only changes the rules of maps with settlements and later ones only the cover in a fight and orders to enter buildings, so everything but the number is still the same here.
        string initialBefore = (initialState with { SchemaVersion = 25 }).ComputeSha256();
        string afterTwentyBefore = (afterTwentyState with { SchemaVersion = 25 }).ComputeSha256();
        Assert.True(initialBefore == "71AC0F811F83961A76A00A4046C170F90584F5C0E27DBDB441AED0035428CA5E" &&
            afterTwentyBefore == "A0EC5F0772C86A982BD3130BEC9A5A5DF8AE76ABA44F739DD5E105375A2E680A",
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
