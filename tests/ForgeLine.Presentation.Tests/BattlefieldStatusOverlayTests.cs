using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class BattlefieldStatusOverlayTests
{
    [Fact]
    public void OwnedStatusCaptureLeavesCompletedAuthoritativeStateUnchanged()
    {
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, 23), TestContext.Current.CancellationToken);
        runtime.Simulation.AdvanceOneTick();
        string before = MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256();
        foreach (var entity in runtime.Simulation.Entities.Query<ControllableEntity>())
            _ = PlayerBattlefieldStatusCapture.Capture(runtime.Simulation.Entities, entity, new(1));
        Assert.Equal(before, MatchAuthoritativeSnapshot.Capture(runtime).ComputeSha256());
    }


    [Fact]
    public void OwnedGroupCaptureKeepsBattlefieldStatusAndEngagementMetadata()
    {
        using var runtime = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 23) with
        { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) }, TestContext.Current.CancellationToken);
        var entities = runtime.Simulation.Entities;
        var unit = runtime.GetBase(new(1)).StartingUnits.First(e => entities.HasComponent<WeaponState>(e));
        if (entities.HasComponent<FirePolicyState>(unit))
            entities.SetComponent(unit, new FirePolicyState(FirePolicy.ReturnFire));
        else entities.AddComponent(unit, new FirePolicyState(FirePolicy.ReturnFire));
        var suppression = new SuppressionState(1, SuppressionLevel.Pinned, default, default);
        if (entities.HasComponent<SuppressionState>(unit)) entities.SetComponent(unit, suppression);
        else entities.AddComponent(unit, suppression);
        var buffer = WorldHoverExtractionTests.Observe(runtime, new PresentationInteractionState());
        runtime.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out var snapshot));
        Assert.NotNull(snapshot.CombatGroups);
        Assert.True(snapshot.CombatGroups.TryGet(unit, out var member));
        Assert.True(member.HasFirePolicy);
        Assert.Equal(FirePolicy.ReturnFire, member.FirePolicy);
        var expected = PlayerBattlefieldStatusCapture.Capture(entities, unit, new(1));
        Assert.NotEqual(default, expected);
        Assert.Equal(expected, member.BattlefieldStatus);
    }

    [Fact]
    public void ForeignDestroyedAndRecycledEntitiesPublishNoPrivateOperationalState()
    {
        var entities = new EntityRegistry();
        var entity = entities.CreateEntity();
        entities.AddComponent(entity, new ControllableEntity(new(2), ControllableEntityCategory.Unit));
        entities.AddComponent(entity, new UnitIdentity(UnitIds.MobileArtillery, new(1)));
        entities.AddComponent(entity, new SuppressionState(1, SuppressionLevel.Pinned, default, default));
        Assert.Equal(default, PlayerBattlefieldStatusCapture.Capture(entities, entity, new(1)));
        Assert.Equal(SuppressionLevel.Pinned, PlayerBattlefieldStatusCapture.Capture(entities, entity, new(2)).Suppression);
        entities.DestroyEntity(entity);
        var recycled = entities.CreateEntity();
        Assert.NotEqual(entity, recycled);
        Assert.Equal(default, PlayerBattlefieldStatusCapture.Capture(entities, entity, new(2)));
    }

    [Theory]
    [InlineData(FireMissionStatus.NoAmmo, "INSUFFICIENT AMMO")]
    [InlineData(FireMissionStatus.WaitingReload, "RELOADING")]
    [InlineData(FireMissionStatus.Acquiring, "ACQUIRING")]
    [InlineData(FireMissionStatus.Cancelled, "CANCELLED")]
    public void ArtilleryExplainsCopiedMissionStateWithoutInventingAHiddenTarget(FireMissionStatus mission, string reason)
    {
        Assert.Contains(reason, BattlefieldStatusText.Fire(new(default, true, mission, false), true, .5));
        Assert.Empty(BattlefieldStatusText.Fire(default, true, 0));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(1000)]
    public void SelectedEmptyArtillerySurvivesDenseFormationAndToggleAndStaleDataClear(float distance)
    {
        var camera = new RtsCamera(new() { InitialTarget = Vector3.Zero, InitialDistance = distance, MaximumDistance = 1000 });
        var snapshot = Snapshot(100, enemy: false);
        var view = RtsInformationLayerView.Empty with { SelectedEntities = [new(100, 1)], OverlayMode = StrategicOverlayMode.Supply };
        var overlay = new BattlefieldStatusOverlay();
        Update(snapshot, view);
        Assert.Equal(1, overlay.Count); // Identical projected positions collapse behind the selected priority.
        Assert.Contains(HudText.Get("CANNOT FIRE / AMMO / RESUPPLY"), overlay.Markers[0].Label);
        Assert.True(overlay.Markers[0].Critical);
        Update(snapshot, view with { SelectedEntities = [], OverlayMode = StrategicOverlayMode.None });
        Assert.Equal(0, overlay.Count);
        Update(snapshot, view with { OverlayMode = StrategicOverlayMode.None });
        Assert.Equal(1, overlay.Count);
        Update(Snapshot(100, enemy: true), view);
        Assert.Equal(0, overlay.Count);
        Update(Snapshot(100, stale: true), view);
        Assert.Equal(0, overlay.Count);
        Update(Snapshot(100, wrongSession: true), view);
        Assert.Equal(0, overlay.Count);

        void Update(PresentationSnapshot source, RtsInformationLayerView layer) =>
            overlay.Update(source, camera, layer, new(0, 0, 1600, 900), 1, 1600, 900);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(4096)]
    public void WarmDenseOverlayReusesScratchWithoutAllocating(int count)
    {
        var source = Snapshot(count);
        var camera = new RtsCamera(new() { InitialTarget = Vector3.Zero });
        var view = RtsInformationLayerView.Empty with { OverlayMode = StrategicOverlayMode.Supply };
        var overlay = new BattlefieldStatusOverlay();
        for (int i = 0; i < 128; i++) Update();
        long before = GC.GetAllocatedBytesForCurrentThread();
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < 256; i++) Update();
        double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        if (Environment.GetEnvironmentVariable("FORGELINE_BATTLEFIELD_STATUS_CAPTURE") is { Length: > 0 } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, $"overlay-cpu-{count}.json"), System.Text.Json.JsonSerializer.Serialize(new
            { Instances = count, Warmup = 128, Samples = 256, TotalMilliseconds = elapsed, AllocatedBytes = allocated,
                MarkerCount = overlay.Count, Scope = "CPU projection only; observational timing on shared host" }));
        }
        Assert.InRange(overlay.Count, 1, BattlefieldStatusOverlay.MaximumMarkers);
        void Update() => overlay.Update(source, camera, view, new(0, 0, 1600, 900), 1, 1600, 900);
    }

    [Theory]
    [InlineData(800, 450, 192u, 2f, 1000f)]
    [InlineData(1600, 900, 192u, 2f, 1000f)]
    [InlineData(800, 450, 96u, 1f, 120f)]
    public void StatusFixtureUsesActualViewportClipAndUnclampedStrategicCamera(int width, int height, uint dpi, float scale, float distance)
    {
        var camera = new RtsCamera(new() { InitialTarget = Vector3.Zero, InitialDistance = distance, MaximumDistance = 1000 });
        Assert.Equal(distance, camera.Distance);
        var layout = GameplayHudLayout.Create(width, height, dpi, scale);
        var position = StatusFixturePosition(camera, layout);
        var overlay = new BattlefieldStatusOverlay();
        var clip = StatusClip(layout);
        var view = RtsInformationLayerView.Empty with { OverlayMode = StrategicOverlayMode.Supply };
        overlay.Update(Snapshot(1, position: position), camera, view, clip, layout.Scale, width, height);
        Assert.Equal(1, overlay.Count);
        Assert.True(clip.Contains(overlay.Markers[0].Position));
        Assert.True(overlay.Markers[0].Bounds.Bottom <= clip.Bottom);
        // The backing is as wide as its short text.
        Assert.InRange(overlay.Markers[0].Bounds.Width, 40 * layout.Scale, (8 + 11 * overlay.Markers[0].Label.Length) * layout.Scale);
        overlay.Update(Snapshot(1, enemy: true, position: position), camera, view, clip, layout.Scale, width, height);
        Assert.Equal(0, overlay.Count);
    }
    internal static HudRect StatusClip(GameplayHudLayout layout) => new(layout.SafeArea.X, layout.TopStatusBar.Bottom,
        layout.SafeArea.Width, MathF.Max(0, layout.Minimap.Y - layout.TopStatusBar.Bottom));
    internal static Vector3 StatusFixturePosition(RtsCamera camera, GameplayHudLayout layout)
    {
        var clip = StatusClip(layout);
        Assert.False(clip.IsEmpty);
        // Same actual marker anchor height consumed by BattlefieldStatusOverlay.
        var instance = Snapshot(1).Instances[0];
        float anchorY = PresentationBounds.ResolveLocalHalfExtents(instance).Y + 2;
        float markerRadius = (camera.Distance >= 600 ? 7 : 9) * layout.Scale;
        float labelHeight = 38 * layout.Scale;
        Assert.True(clip.Height >= labelHeight, "Actual viewport must fit the complete label, not only its anchor.");
        var center = new Vector2(clip.X + clip.Width * .5f, clip.Y + markerRadius + (clip.Height - labelHeight) * .5f);
        Assert.True(camera.TryScreenPointToWorldOnHorizontalPlane(center, anchorY, layout.ViewportWidth, layout.ViewportHeight, out var anchor));
        return anchor - Vector3.UnitY * anchorY;
    }
    internal static PresentationSnapshot Snapshot(int count, bool enemy = false, bool stale = false, bool wrongSession = false, Vector3 position = default)
    {
        var members = new CombatGroupMemberReadModel[count];
        var instances = new RenderInstance[count];
        for (int i = 0; i < count; i++)
        {
            var entity = new EntityId((uint)(i + 1), 1);
            members[i] = new(entity, ControllableEntityCategory.Unit, true, 1, true,
                BattlefieldSupplyStatus.Unsupplied, 0, 0, true, 1, 0, false, default, false, default, false, default)
                { BattlefieldStatus = new(default, true, FireMissionStatus.NoAmmo, false) };
            instances[i] = new(entity, RenderTransform.Identity with { Position = position }, default, default, RenderVisibilityMask.World,
                Selectable: new(new(enemy ? 2UL : 1UL), ControllableEntityCategory.Unit));
        }
        var experience = default(PlayerExperienceSnapshot) with { Player = new(1), Tick = new(1), MatchStatus = PlayerMatchStatus.Active };
        return new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), count, instances,
            sessionId: new(1), playerExperience: experience,
            combatGroups: new(new(stale ? 0UL : 1UL), members, new(wrongSession ? 2UL : 1UL)));
    }
}
