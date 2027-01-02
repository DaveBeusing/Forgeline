using System.Numerics;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class SettledBattlefieldTests
{
    public static TheoryData<string, string> Maps => new()
    {
        { SettledBattlefields.CentralDivideKey, CentralDivideScenario.CompositionKey },
        { SettledBattlefields.SplitBasinKey, SplitBasinBattlefield.CompositionKey },
        { SettledBattlefields.ComposedCentralDivideKey, CentralDivideScenario.CompositionKey },
        { SettledBattlefields.ComposedSplitBasinKey, SplitBasinBattlefield.CompositionKey }
    };

    [Theory]
    [MemberData(nameof(Maps))]
    public void TheStoredMapIsTheOldMapWithTheGeneratedPlaces(string key, string plainKey)
    {
        var stored = ScenarioRegistry.Default.Resolve(key).Battlefield;
        var plain = ScenarioRegistry.Default.Resolve(plainKey).Battlefield;
        var generated = SettledBattlefields.Create(key);
        Assert.Equal(plain.Metadata, stored.Metadata);
        Assert.Equal(plain.Starts, stored.Starts);
        Assert.Equal(plain.Resources, stored.Resources);
        Assert.Equal(plain.RoadEdges, stored.RoadEdges);
        Assert.Equal(plain.WorldObjects, stored.WorldObjects);
        Assert.Equal([.. plain.StaticNavigationObstacles, .. stored.Settlement.Obstacles], stored.StaticNavigationObstacles);
        Assert.Equal(generated.Settlement.Obstacles, stored.Settlement.Obstacles);
        Assert.Equal(generated.Settlement.Streets, stored.Settlement.Streets);
        Assert.Equal(generated.Settlement.Grounds, stored.Settlement.Grounds);
        Assert.Equal(generated.Settlement.Places, stored.Settlement.Places);
        Assert.Equal(generated.TacticalAreas.Areas, stored.TacticalAreas.Areas);
        // The terrain differs by fractions of a millimeter between platforms, so a rounded height can as well.
        Assert.Equal(generated.Settlement.Objects.Select(o => o with { Y = 0 }), stored.Settlement.Objects.Select(o => o with { Y = 0 }));
        Assert.All(generated.Settlement.Objects.Zip(stored.Settlement.Objects), pair => Assert.InRange(pair.First.Y - pair.Second.Y, -2, 2));
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void BuildingsKeepTheMapAsFairAsBefore(string key, string plainKey)
    {
        var settled = Audit(key);
        Assert.Equal(0, settled.ErrorCount);
        Assert.Empty(settled.Diagnostics.Select(d => d.Id).Except(Audit(plainKey).Diagnostics.Select(d => d.Id)));

        static StrategicMapAuditReport Audit(string scenario)
        {
            var composition = ScenarioRegistry.Default.Resolve(scenario);
            return StrategicMapAudit.Analyze(composition.Battlefield, composition.CreateTerrain(composition.Battlefield),
                cancellationToken: TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [MemberData(nameof(Maps))]
    public void BuildingsLeaveTheAuthoredPlacesFree(string key, string plainKey)
    {
        var map = ScenarioRegistry.Default.Resolve(key).Battlefield;
        var free = map.Starts.Select(s => s.BuildArea).Concat(map.Sites.Select(s => s.BuildArea))
            .Concat(map.Crossings.Select(c => c.PassageBounds))
            .Concat(ScenarioRegistry.Default.Resolve(plainKey).Battlefield.StaticNavigationObstacles)
            .Concat(map.Resources.Select(r => new AxisAlignedBounds(r.Center - new Vector3(60), r.Center + new Vector3(60)))).ToArray();
        Assert.DoesNotContain(map.Settlement.Obstacles, wall => free.Any(area =>
            wall.Minimum.X < area.Maximum.X && wall.Maximum.X > area.Minimum.X && wall.Minimum.Z < area.Maximum.Z && wall.Maximum.Z > area.Minimum.Z));
    }

    [Fact]
    public void DamagedSettlementDataIsRejected()
    {
        var map = ScenarioRegistry.Default.Resolve(SettledBattlefields.SplitBasinKey).Battlefield;
        var artifact = BattlefieldMapArtifact.Capture(map, SplitBasinBattlefield.CreateTerrainRecipe());
        var settlement = artifact.Settlement!;
        artifact.Validate();
        foreach (var broken in new[]
        {
            settlement with { ObstacleCount = map.StaticNavigationObstacles.Count + 1 },
            settlement with { Objects = ["no base64"] },
            settlement with { Objects = [Convert.ToBase64String(new byte[20])] },
            settlement with { Objects = [Convert.ToBase64String(Enumerable.Repeat((byte)255, 19).ToArray())] },
            settlement with { Streets = [new(0, 0, 0, 0, 9000)] },
            settlement with { Places = null! }
        })
            Assert.Throws<InvalidOperationException>((artifact with { Settlement = broken }).Validate);
    }

    [Theory]
    [InlineData(SettledBattlefields.SplitBasinKey)]
    [InlineData(SettledBattlefields.ComposedSplitBasinKey)]
    [InlineData(SettledBattlefields.FieldsSplitBasinKey)]
    public void AMatchCanBeSavedAndReplayed(string key)
    {
        using var source = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 2026,
            enableDebugCapture: true, composition: ScenarioRegistry.Default.Resolve(key)), TestContext.Current.CancellationToken);
        source.Simulation.RunTicks(20, TestContext.Current.CancellationToken);
        var save = MatchPersistenceSerializer.DeserializeSave(MatchPersistenceSerializer.SerializeSave(MatchPersistenceService.CaptureSave(source)));
        var replay = MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(MatchPersistenceService.CaptureReplay(source)));
        using var restored = MatchPersistenceService.Restore(save);
        using var playback = MatchPersistenceService.PlayReplay(replay);
        Assert.Equal(source.Battlefield.StaticNavigationObstacles, restored.Battlefield.StaticNavigationObstacles);
        Assert.Equal(source.Simulation.CurrentTick, restored.Simulation.CurrentTick);
        Assert.Equal(source.Simulation.CurrentTick, playback.Simulation.CurrentTick);
    }

    [Theory]
    [InlineData(SettledBattlefields.CentralDivideKey, "cargo")]
    [InlineData(SettledBattlefields.CentralDivideKey, "supply")]
    [InlineData(SettledBattlefields.CentralDivideKey, "tank")]
    [InlineData(SettledBattlefields.ComposedCentralDivideKey, "cargo")]
    [InlineData(SettledBattlefields.ComposedCentralDivideKey, "supply")]
    [InlineData(SettledBattlefields.ComposedCentralDivideKey, "tank")]
    [InlineData(SettledBattlefields.FieldsCentralDivideKey, "cargo")]
    [InlineData(SettledBattlefields.FieldsCentralDivideKey, "supply")]
    [InlineData(SettledBattlefields.FieldsCentralDivideKey, "tank")]
    public void VehiclesDriveThroughTheTowns(string key, string vehicle) =>
        TownDriveTests.Drive(ScenarioRegistry.Default.Resolve(key), vehicle);
}
