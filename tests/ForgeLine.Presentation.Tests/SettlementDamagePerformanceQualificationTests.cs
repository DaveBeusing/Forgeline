using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform.Windows;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Opt-in real command/clock workload. This does not replace reference-machine or large-section qualification.</summary>
[Collection("Native scene output")]
public sealed class SettlementDamagePerformanceQualificationTests
{
    private const int Seed = 2026, Targets = 10, GunsPerTarget = 2, Rounds = 1, Warmups = 64, SteadyFrames = 128;
    private const string FixtureVersion = "settlement-real-ten-small-wood-collapses.v2";
    private static readonly PlayerId Player = new(1);
    private static readonly FactionId Faction = new(1);
    private static readonly string[] RequiredPhases = ["intact", "active-collapse", "final-frozen-building-state"];
    private static readonly RenderQuality[] AllQualities = [RenderQuality.Low, RenderQuality.Medium], FirstQuality = [RenderQuality.Medium];
    private static readonly float[] AllDistances = [120, 420], FirstDistance = [120];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };
    private static bool OutputRequested => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_TRANSITION_QUALIFICATION_OUTPUT"));
    private static bool FirstRequested => Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_TRANSITION_FIRST_ONLY") == "1";
    public static bool Enabled => OutputRequested && !FirstRequested;
    public static bool FirstEnabled => OutputRequested && FirstRequested;

    [Fact(Skip = "Set FORGELINE_SETTLEMENT_TRANSITION_QUALIFICATION_OUTPUT for an isolated native command/clock qualification slot.", SkipUnless = nameof(Enabled))]
    public void MeasureThreeRealTenCollapseEpisodesPerQualityAndDistanceWithoutRestartingAges() => Measure(firstOnly: false);

    [Fact(Skip = "Set the qualification output and FORGELINE_SETTLEMENT_TRANSITION_FIRST_ONLY=1 for one Medium120m command workload validation.", SkipUnless = nameof(FirstEnabled))]
    public void ValidateFirstRealTenCollapseCommandEpisodeWithoutRestartingAges() => Measure(firstOnly: true);

    private static void Measure(bool firstOnly)
    {
        string root = Root();
        string output = Path.GetFullPath(Environment.GetEnvironmentVariable("FORGELINE_SETTLEMENT_TRANSITION_QUALIFICATION_OUTPUT")!, root);
        Assert.False(Directory.Exists(output), "Use a fresh qualification directory.");
        Directory.CreateDirectory(output);
        string head = Git(root, "rev-parse", "HEAD");
        Assert.Empty(Git(root, "status", "--porcelain=v1"));
        string version = typeof(SimpleInstanceRenderer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Contains(head, version, StringComparison.OrdinalIgnoreCase);
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(Path.Combine(root, "assets/runtime"));
        var records = new List<object>();
        string? commandControl = null;
        try
        {
            foreach (RenderQuality quality in firstOnly ? FirstQuality : AllQualities)
                foreach (float distance in firstOnly ? FirstDistance : AllDistances)
                    for (int episode = 0; episode < (firstOnly ? 1 : 3); episode++)
                    {
                        EpisodeResult result = RunEpisode(catalog, quality, distance, episode);
                        records.Add(result.Report);
                        commandControl ??= result.CommandControl;
                        Assert.Equal(commandControl, result.CommandControl);
                        Save();
                        Assert.True(result.CompletedTargets == Targets, "All ten actual command targets must reach rubble; report retained.");
                        Assert.True(result.WitnessedTargets == Targets, "Every actual transition must be witnessed at its unchanged authoritative tick.");
                        Assert.True(result.AcceptedCommandObjects == Targets, "All ten regular fire-mission command objects must be accepted.");
                        Assert.True(result.AcceptedArtilleryUnits == Targets * GunsPerTarget,
                            "Each of the twenty distinct regular artillery units must accept its one-round mission.");
                        Assert.True(result.CompleteTimingEvidence, "Every submitted measured frame must have its unique timing fence and all three comparison phases need GPU samples.");
                        Assert.True(result.TickWindow <= 20, "The actual ten-collapse cohort did not fit one simulation second.");
                        Assert.True(result.WallWindow <= 1, "The actual ten-collapse cohort did not fit one wallclock second.");
                        Assert.True(result.MaximumSchedulerLag <= .1,
                            "The host did not sustain this 20 Hz real-time workload within two ticks; this is a failed workload qualification, not a portable GPU budget.");
                    }
        }
        finally { Save(); }
        Assert.Equal(firstOnly ? 1 : 12, records.Count);

        void Save() => File.WriteAllText(Path.Combine(output, "qualification.json"), JsonSerializer.Serialize(new
        {
            sourceCommit = head, sourceCleanAtStart = true, version,
            qualificationScope = firstOnly ? "One Medium120m real command workload validation; the full twelve-episode matrix is not run." :
                "Full three-episode requested Low/Medium by120/420m matrix.",
            requestedEpisodes = firstOnly ? 1 : 12,
            presentationAssemblySha256 = HashFile(typeof(SimpleInstanceRenderer).Assembly.Location),
            gameAssemblySha256 = HashFile(typeof(MatchRuntime).Assembly.Location), catalogSignature = catalog.Manifest.ContentSignature,
            method = "Fresh deterministic real-command episodes in the explicitly recorded scope; native1920x1080 requested. 64 intact render warmups with simulation frozen before commands. Actual20Hz wallclock accumulator; no ApplyDamage, injected Impact, rewritten WitnessedAt or active-age reset. GPU times join the exact submitted fence to its original tick/phase. No per-frame idle/readback or timed JSON/hash work.",
            limitations = "Version2 uses two regular guns per small wood house, one round per gun and one falling part per house. Its twenty-gun roster and deterministic controls differ from the failed version1 ten-gun/two-round fixture. This is not canonical BattleStress, a40-section workload, complete client UI/water or reference583 acceptance. Intact/final are frozen-tick renderer controls; the live approach/active phases also include simulation and synchronous extraction, separately timed. Low/Medium effective features are recorded. No portable frame/memory threshold is asserted. Final building geometry may coexist with remaining production artillery smoke, which is recorded rather than erased.",
            records
        }, Json));
    }

    private static EpisodeResult RunEpisode(RuntimeAssetCatalog catalog, RenderQuality requested, float distance, int episode)
    {
        Fixture fixture = CreateFixture();
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Validation, Seed,
            composition: fixture.Composition) with { Participants = CentralDivideScenario.CreateDefaultParticipants(false, false) },
            TestContext.Current.CancellationToken);
        var snapshots = new PresentationSnapshotBuffer();
        var clock = new Stopwatch();
        var audit = new Audit(match, clock);
        var gateway = new PlayerCommandGateway(match.Simulation, match.Services.BuildingCommands, match.BattlefieldRuntime.MatchStateEntity);
        var decorations = new ChunkDecorationProvider(AuthoredGroundDetail.Create(match.Battlefield, match.Terrain));
        match.Simulation.RegisterTickObserver(new PresentationExtractor(snapshots,
            new PresentationExtractionContext(match, Player, new PresentationInteractionState(), gateway), catalog, decorations));
        match.Simulation.RegisterTickObserver(audit);
        match.Simulation.RunTicks(3, TestContext.Current.CancellationToken);
        Assert.Equal(TimeSpan.FromMilliseconds(50), match.Simulation.Clock.TickDuration);
        Assert.Equal(Targets * GunsPerTarget, fixture.Guns.Count);
        Assert.Equal(Targets * GunsPerTarget, fixture.Guns.Distinct().Count());
        Assert.All(match.Services.SettlementBuildings.Buildings, building => Assert.Equal(SettlementBuildingStage.Intact,
            match.Services.SettlementBuildings.GetCondition(building.ObjectIndex).Stage));
        var world = new RenderWorld(); Assert.True(world.Update(snapshots));
        ulong intactTick = match.Simulation.CurrentTick.Value;
        string initialState = MatchAuthoritativeSnapshot.Capture(match).ComputeSha256();
        string commandControl = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            fixture = FixtureVersion, Seed, model = "house_cottage", GunsPerTarget, Rounds, executeTick = intactTick + 1,
            missions = Enumerable.Range(0, Targets).Select(index => new
            {
                targetIndex = index, target = fixture.Targets[index],
                guns = fixture.Guns.GetRange(index * GunsPerTarget, GunsPerTarget).ToArray()
            }).ToArray()
        })));
        using var platform = new WindowsPlatform();
        using var window = platform.CreateWindow(new("FORGELINE real settlement transition qualification", 1920, 1080));
        using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
        {
            AllowSoftwareAdapterFallback = false, EnableVSync = false, EnableDebugLayer = false, EnableMemoryDiagnostics = true
        });
        Assert.False(graphics.Diagnostics.Device.IsSoftwareAdapter, "WARP can prove functionality but cannot qualify this native workload.");
        var observation = Assert.IsAssignableFrom<IGraphicsFrameObservation>(graphics);
        int width = graphics.Diagnostics.Surface.Width, height = graphics.Diagnostics.Surface.Height;
        Assert.Equal(1920, width); Assert.Equal(1080, height);
        RenderQualityProfile profile = new RenderQualitySettings { Quality = requested }.Resolve(graphics.SupportsPostProcessing,
            graphics.Diagnostics.Device.IsSoftwareAdapter, width, height, graphics.Diagnostics.Surface.BufferCount,
            particlesSupported: graphics.SupportsParticleRendering, shadowsSupported: graphics.SupportsDirectionalShadows,
            atmosphereSupported: graphics.SupportsAtmosphere, occlusionSupported: graphics.SupportsAmbientOcclusion);
        // Low draws the world smaller and enlarges it. Everything is chosen for the size in which it is drawn, as in a match.
        int worldWidth = Math.Max(1, (int)Math.Ceiling(width * (double)profile.ResolutionScale));
        int worldHeight = Math.Max(1, (int)Math.Ceiling(height * (double)profile.ResolutionScale));
        SceneLightingSettings lighting = SceneLightingSettings.Default;
        graphics.ConfigureSceneOutput(new(profile.LinearScene, lighting.Exposure, true, profile.ResolutionScale));
        graphics.ConfigureDirectionalShadows(profile.Shadows);
        graphics.ConfigureAtmosphere(GraphicsAtmosphereSettings.Default with { Quality = profile.Atmosphere });
        graphics.ConfigureAmbientOcclusion(profile.AmbientOcclusion);
        graphics.ConfigurePostProcessing(profile.PostProcessing);
        graphics.ConfigureParticleDepth(profile.Particles.Capacity > 0);
        graphics.ConfigureLocalLights(profile.LocalLights);
        using var terrain = new TerrainRenderer(graphics, match.Terrain, runtimeAssets: catalog, lighting: lighting,
            surfaceDetail: profile.TerrainDetail, textureDetail: profile.Textures, residency: profile.TerrainResidency, environment: profile.Environment)
            { DebugChunksEnabled = false };
        using var meshes = new SimpleInstanceRenderer(graphics, catalog, lighting, profile.LodDiameterScale, profile.Textures,
            profile.VegetationMotion, profile.Environment, profile.Vegetation)
        {
            AnimateCollapses = new UiFeedbackSettings().Animate(profile.Active),
            DecorationSettings = new() { MaximumResidentChunks = 256, MaximumAdmissionsPerPrepare = 256, GroundCover = profile.GroundCover }
        };
        using var particles = new ParticleVfxRenderer(graphics, catalog, profile.Particles, lighting, match.Terrain, terrain.PresentationProfile, profile.Textures);
        using var cover = new GroundCoverRenderer(graphics, match.Terrain, terrain.PresentationProfile, lighting,
            profile.GroundCover, profile.Environment, profile.VegetationMotion) { Complete = true };
        var lights = new LocalLightRenderer(graphics, lighting);
        Vector3 target = fixture.Targets.Aggregate(Vector3.Zero, (sum, point) => sum + point) / Targets;
        var camera = new RtsCamera(new() { InitialTarget = target + Vector3.UnitY * 4, InitialDistance = distance, MaximumDistance = 2000 });
        var samples = new List<FrameSample>(4096);
        var pending = new Dictionary<ulong, FrameSample>();
        var submitted = new HashSet<ulong>();
        var ticks = new List<TickSample>(512);
        double previousParticleSeconds = 0;
        for (int warmup = 0; warmup < Warmups; warmup++) Draw("warmup", false, 0, 0, 0);
        Assert.Equal(intactTick, match.Simulation.CurrentTick.Value);
        Assert.Empty(audit.Collapses);
        for (int frame = 0; frame < SteadyFrames; frame++) Draw("intact", true, 0, 0, 0);
        Drain();

        var commands = new List<PlayerTacticalActionCommand>(Targets);
        for (int index = 0; index < Targets; index++)
        {
            var command = PlayerTacticalActionCommand.FireMissionCoordinate(Player,
                fixture.Guns.GetRange(index * GunsPerTarget, GunsPerTarget).ToArray(), fixture.Targets[index],
                Rounds, match.Simulation.CurrentTick, match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons);
            match.Simulation.SubmitCommand(command, match.Simulation.CurrentTick.Next()); commands.Add(command);
        }
        double maximumLag = 0, nextTick = .05;
        ulong firstCommandTick = intactTick + 1;
        clock.Start();
        while (match.Simulation.CurrentTick.Value < firstCommandTick + 400)
        {
            long cycleStarted = Stopwatch.GetTimestamp();
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            double simulationCpu = 0, publicationCpu = 0;
            int advanced = 0;
            while (clock.Elapsed.TotalSeconds >= nextTick)
            {
                double due = nextTick, before = clock.Elapsed.TotalSeconds;
                maximumLag = Math.Max(maximumLag, before - due);
                long started = Stopwatch.GetTimestamp(); match.Simulation.AdvanceOneTick();
                double tickCpu = Stopwatch.GetElapsedTime(started).TotalMilliseconds; simulationCpu += tickCpu;
                started = Stopwatch.GetTimestamp(); Assert.True(world.Update(snapshots));
                double updateCpu = Stopwatch.GetElapsedTime(started).TotalMilliseconds; publicationCpu += updateCpu;
                ticks.Add(new(match.Simulation.CurrentTick.Value, due, before, clock.Elapsed.TotalSeconds, tickCpu, updateCpu));
                nextTick += .05; advanced++;
                if (advanced == 32) break; // Bound catch-up work, while retaining the actual lag as a failed-workload fact.
            }
            ulong currentTick = match.Simulation.CurrentTick.Value;
            bool activeCollapse = world.CurrentSnapshot!.SettlementDamage!.Buildings.Any(building =>
                building.Stage == SettlementBuildingStage.Rubble && building.WitnessedAtTick is { } witnessed &&
                witnessed > intactTick && currentTick >= witnessed && currentTick - witnessed < 64);
            bool activeFire = world.CurrentSnapshot!.SettlementDamage!.Buildings.Any(building =>
                building.Stage == SettlementBuildingStage.Ruined && building.WitnessedAtTick is { } witnessed &&
                witnessed > intactTick && currentTick >= witnessed && currentTick - witnessed < 360);
            string phase = activeCollapse ? "active-collapse" : activeFire ? "active-ruined-fire" :
                audit.Collapses.Count == 0 ? "command-to-first-collapse" : "post-collapse-live-combat-drain";
            Draw(phase, true, simulationCpu, publicationCpu, advanced);
            samples[^1].CycleCpuMilliseconds = Stopwatch.GetElapsedTime(cycleStarted).TotalMilliseconds;
            if (audit.Collapses.Count == Targets && match.Simulation.CurrentTick.Value >= firstCommandTick + 180 &&
                match.Simulation.CurrentTick.Value >= Math.Max(audit.Collapses.Max(value => value.Tick), audit.LastImpactTick) + 64) break;
        }
        clock.Stop();
        Drain();
        for (int frame = 0; frame < SteadyFrames; frame++) Draw("final-frozen-building-state", true, 0, 0, 0);
        Drain(); graphics.WaitForIdle();
        Assert.Equal(0, graphics.Diagnostics.Resources.TextureBindingFailureCount);
        Assert.Equal(0, graphics.Diagnostics.Health.SubmissionFaultCount);
        int completed = audit.Collapses.Count, witnessed = audit.Collapses.Count(value => value.WitnessedAtTick == value.Tick);
        ulong tickWindow = completed == Targets ? audit.Collapses.Max(value => value.Tick) - audit.Collapses.Min(value => value.Tick) : ulong.MaxValue;
        double wallWindow = completed == Targets ? audit.Collapses.Max(value => value.WallSeconds) - audit.Collapses.Min(value => value.WallSeconds) : double.PositiveInfinity;
        bool completeTimingEvidence = pending.Count == 0 && samples.All(sample => sample.Gpu is not null) &&
            RequiredPhases.All(phase => samples.Any(sample => sample.Phase == phase && sample.Gpu is not null));
        string finalState = MatchAuthoritativeSnapshot.Capture(match).ComputeSha256();
        var replay = MatchPersistenceService.CaptureReplay(match);
        Fixture replayFixture = CreateFixture();
        using MatchRuntime playback = MatchPersistenceService.PlayReplay(replay, _ => replayFixture.Composition);
        Assert.Equal(match.Simulation.CurrentTick, playback.Simulation.CurrentTick);
        string observerFreeReplayState = MatchAuthoritativeSnapshot.Capture(playback).ComputeSha256();
        Assert.Equal(finalState, observerFreeReplayState);
        object report = new
        {
            requested, effective = profile.Active, profile, distance, episode, width, height, camera = camera.CaptureState(),
            graphics.Diagnostics.Device, graphics.Diagnostics.Surface, initialState, finalState, observerFreeReplayState,
            actualEndTick = match.Simulation.CurrentTick.Value, observerFreeReplayComparedAtActualEndTick = true,
            commandControl, fixture = FixtureVersion, seed = Seed,
            targets = fixture.Targets, guns = fixture.Guns.ToArray(), requestedRoundsPerGun = Rounds,
            gunCount = fixture.Guns.Count, commandObjectCount = commands.Count,
            missions = commands.Select((command, index) => new
            {
                targetIndex = index, target = fixture.Targets[index],
                guns = fixture.Guns.GetRange(index * GunsPerTarget, GunsPerTarget).ToArray(),
                acceptedArtilleryUnits = command.AcceptedTargetCount, rejectedArtilleryUnits = command.RejectedTargetCount
            }).ToArray(),
            acceptedCommandObjects = commands.Count(command => command.AcceptedTargetCount == GunsPerTarget && command.RejectedTargetCount == 0),
            acceptedArtilleryUnits = commands.Sum(command => command.AcceptedTargetCount),
            rejectedArtilleryUnits = commands.Sum(command => command.RejectedTargetCount), completed, witnessed, tickWindow,
            wallWindowSeconds = double.IsFinite(wallWindow) ? (double?)wallWindow : null, completeTimingEvidence,
            maximumSchedulerLagSeconds = maximumLag, realTimelineSeconds = clock.Elapsed.TotalSeconds,
            intactWarmupFrames = Warmups, intactWarmupTick = intactTick, ticks, impacts = audit.Impacts, collapses = audit.Collapses,
            applied = new { terrain = true, terrainShadows = profile.Shadows.Enabled, meshes = true, particles = profile.Particles,
                groundCover = cover.Settings, localLights = graphics.LocalLights, graphics.Atmosphere, graphics.AmbientOcclusion,
                graphics.PostProcessing, resolutionScale = profile.ResolutionScale, textures = profile.Textures,
                meshes.AnimateCollapses, keptShadows = false, water = false, ui = false },
            samples, pendingFenceSamples = pending.Keys.ToArray(),
            summaries = samples.GroupBy(sample => sample.Phase).Select(group => new
            {
                phase = group.Key, frames = group.Count(), distinctGpuSamples = group.Count(sample => sample.Gpu is not null),
                prepareCpu = Summarize(group.Select(sample => sample.PrepareCpuMilliseconds)),
                renderFrameCpuIncludingPresent = Summarize(group.Select(sample => sample.RenderCpuMilliseconds)),
                wholeCycleCpuIncludingAuditAndBookkeeping = Summarize(group.Select(sample => sample.CycleCpuMilliseconds)),
                gpuTotal = Summarize(group.Where(sample => sample.Gpu is not null).Select(sample => sample.Gpu!.TotalMilliseconds))
            }).ToArray(),
            particles.Diagnostics, decoration = meshes.DecorationDiagnostics, cover = cover.Diagnostics,
            resources = graphics.Diagnostics.Resources, allocator = graphics.Diagnostics.MemoryUse,
            caveat = "Unpaced VSync-off renderer. Simulation advances only with20Hz wallclock deadlines; frozen controls do not advance simulation or particle clocks. Each GPU fence belongs to its original phase; drain-only frames are excluded. Frame CPU excludes audit/bookkeeping and JSON/hash output. Full snapshot extraction occurs inside separately timed AdvanceOneTick. No image readbacks or per-measured-frame WaitForIdle. Ten one-part wood collapses do not prove40-section load. No reference583 or complete-memory acceptance."
        };
        return new(report, commandControl, completed, witnessed,
            commands.Count(command => command.AcceptedTargetCount == GunsPerTarget && command.RejectedTargetCount == 0),
            commands.Sum(command => command.AcceptedTargetCount), tickWindow, wallWindow, maximumLag, completeTimingEvidence);

        void Draw(string phase, bool measured, double simulationCpu, double publicationCpu, int advanced)
        {
            long cycleStarted = Stopwatch.GetTimestamp();
            FrameSample? measuredSample = null;
            double visualSeconds = world.CurrentSnapshot!.Tick.Value * .05;
            bool frozen = !clock.IsRunning;
            double elapsed = clock.Elapsed.TotalSeconds;
            double delta = frozen ? 0 : Math.Max(0, elapsed - previousParticleSeconds); previousParticleSeconds = elapsed;
            long started = Stopwatch.GetTimestamp();
            GraphicsShadowCascades shadows = DirectionalShadowProjection.Create(camera.CaptureState(), lighting, profile.Shadows);
            terrain.Prepare(camera, worldWidth, worldHeight);
            particles.Prepare(world, camera, worldWidth, worldHeight, delta, paused: frozen);
            meshes.Prepare(camera, world, new(worldWidth, worldHeight, 1, shadows, profile.Shadows.MaximumCasters, visualSeconds), particles);
            double prepareCpu = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            started = Stopwatch.GetTimestamp();
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                context.BeginPass(GraphicsFramePass.World);
                var matrices = camera.GetMatrices(context.Width, context.Height);
                if (graphics.TemporalAntialiasing)
                    context.SetTemporalView(new(matrices.ViewProjection, new(-matrices.Projection.M33, matrices.Projection.M43), camera.Position, camera.Distance, 1));
                if (graphics.Atmosphere.Enabled) context.SetAtmosphereView(SceneAtmosphereSettings.CreateView(camera, context.Width, context.Height));
                context.BeginDirectionalShadowPass(shadows);
                for (int view = 0; view < shadows.Count; view++)
                {
                    if (view > 0) context.SelectShadowCascade(view);
                    context.MarkTiming(GraphicsTimingPass.TerrainShadows);
                    int terrainDraws = terrain.RenderShadow(context, shadows[view], profile.Shadows.MaximumDraws);
                    context.MarkTiming(GraphicsTimingPass.ObjectShadows);
                    meshes.RenderShadow(context, camera, world, 1, shadows[view], Math.Max(0, profile.Shadows.MaximumCasters - terrainDraws),
                        Math.Max(0, profile.Shadows.MaximumDraws - terrainDraws), visualSeconds);
                }
                context.EndDirectionalShadowPass();
                if (graphics.AmbientOcclusion.Enabled)
                    context.SetAmbientOcclusionView(GraphicsAmbientOcclusionView.From(matrices.Projection, camera.Distance));
                lights.Render(context, world, camera, 1, visualSeconds);
                context.MarkTiming(GraphicsTimingPass.Terrain); terrain.Render(context, camera);
                context.MarkTiming(GraphicsTimingPass.Objects); meshes.Render(context, camera, world, 1, visualSeconds, particles);
                cover.Render(context, camera, world, visualSeconds);
                GraphicsMotionCamera? motion = context.BeginMotionPass();
                if (motion is { } motionCamera) { meshes.RenderMotion(context, motionCamera); context.EndMotionPass(); }
                else meshes.SkipMotion();
                particles.Render(context, camera);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            meshes.Submit(); meshes.Retire();
            double renderCpu = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            ulong fence = observation.LastSubmittedFence;
            if (measured)
            {
                Assert.True(fence != 0 && submitted.Add(fence), "Measured frame must have a unique successful submission fence.");
                Assert.True(samples.Count < 100_000, "Bound the opt-in evidence before exhausting host memory.");
                ulong tick = world.CurrentSnapshot.Tick.Value;
                KnownSettlementBuilding[] active = world.CurrentSnapshot.SettlementDamage!.Buildings.Where(building =>
                    building.WitnessedAtTick is { } witnessed && witnessed > intactTick && tick >= witnessed &&
                    (building.Stage == SettlementBuildingStage.Rubble && tick - witnessed < 64 ||
                     building.Stage == SettlementBuildingStage.Ruined && tick - witnessed < 360)).ToArray();
                double? youngest = active.Length == 0 ? null : active.Min(building => (tick - building.WitnessedAtTick!.Value) * .05);
                double? oldest = active.Length == 0 ? null : active.Max(building => (tick - building.WitnessedAtTick!.Value) * .05);
                var sample = new FrameSample(fence, phase, world.CurrentSnapshot.Tick.Value, elapsed, simulationCpu, publicationCpu,
                    advanced, prepareCpu, renderCpu, audit.Collapses.Count,
                    active.Count(building => building.Stage == SettlementBuildingStage.Rubble),
                    active.Count(building => building.Stage == SettlementBuildingStage.Ruined), youngest, oldest,
                    particles.Diagnostics, meshes.DecorationDiagnostics.SettlementInstances);
                samples.Add(sample); pending.Add(fence, sample);
                measuredSample = sample;
            }
            Poll();
            if (measuredSample is not null) measuredSample.CycleCpuMilliseconds = Stopwatch.GetElapsedTime(cycleStarted).TotalMilliseconds;
        }

        void Poll()
        {
            foreach (var pair in pending.ToArray())
                if (observation.TryGetPassTimings(pair.Key, out GraphicsPassTimings timing))
                {
                    pair.Value.Gpu = new(timing.TotalMilliseconds, timing[GraphicsTimingPass.Objects], timing[GraphicsTimingPass.Vegetation],
                        timing.Shadows, timing[GraphicsTimingPass.Particles], timing[GraphicsTimingPass.Composition]);
                    pending.Remove(pair.Key);
                }
        }

        void Drain()
        {
            // Timestamp publication occurs when frame slots are reused; idle alone is not a timing readback API.
            graphics.WaitForIdle();
            for (int frame = 0; frame <= graphics.Diagnostics.Surface.BufferCount; frame++) Draw("drain-only", false, 0, 0, 0);
            graphics.WaitForIdle(); Poll();
        }
    }

    private static Fixture CreateFixture()
    {
        MatchComposition original = ScenarioRegistry.Default.Resolve(CentralDivideScenario.CompositionKey);
        TerrainWorld terrain = original.CreateTerrain(original.Battlefield);
        ushort modelIndex = SettlementCatalog.IndexOf("house_cottage");
        SettlementModel model = SettlementCatalog.Models[modelIndex];
        var targets = new Vector3[Targets]; var objects = new SettlementObject[Targets]; var obstacles = new AxisAlignedBounds[Targets];
        for (int index = 0; index < Targets; index++)
        {
            float x = 1100 + index % 5 * 22, z = 1100 + index / 5 * 22;
            Assert.True(terrain.TrySampleHeight(x, z, out float y));
            targets[index] = new(x, y, z);
            objects[index] = new(modelIndex, (int)MathF.Round(x * 1000), (int)MathF.Round(y * 1000), (int)MathF.Round(z * 1000), 0, 1000, 255);
            Vector3 half = new(model.Width / 2000f, model.Height / 2000f, model.Depth / 2000f);
            obstacles[index] = new(new(x - half.X, y - 1, z - half.Z), new(x + half.X, y + half.Y * 2, z + half.Z));
        }
        var plan = new SettlementPlan(objects, [], [], [], obstacles, null);
        BattlefieldDefinition old = original.Battlefield;
        var map = new BattlefieldDefinition(old.Metadata, old.Starts.ToArray(), old.Resources.ToArray(), old.WorldObjects.ToArray(),
            old.Sites.ToArray(), old.RoadNodes.ToArray(), old.RoadEdges.ToArray(), old.Crossings.ToArray(), old.Objectives.ToArray(),
            [.. old.StaticNavigationObstacles, .. obstacles], old.TerrainVisual) { Settlement = plan };
        var guns = new List<EntityId>(Targets * GunsPerTarget);
        MatchComposition composition = original with
        {
            Key = "test." + FixtureVersion, Battlefield = map, Identity = null,
            CreateStartingBase = (entities, inventories, factory, ground, start, content, stock) =>
            {
                var result = original.CreateStartingBase(entities, inventories, factory, ground, start, content, stock);
                if (start.Player != Player) return result;
                var added = new List<EntityId>(Targets * (GunsPerTarget + 1));
                foreach (Vector3 point in targets)
                {
                    for (int gunIndex = 0; gunIndex < GunsPerTarget; gunIndex++)
                    {
                        EntityId gun = factory.Create(content.Units[UnitIds.MobileArtillery], point + new Vector3(135 + gunIndex * 10, 0, 0), start.Player);
                        AssertSafeSetup(entities.GetComponent<WorldTransform>(gun).Position);
                        guns.Add(gun); added.Add(gun);
                    }
                    EntityId scout = factory.Create(content.Units[UnitIds.ScoutVehicle], point + new Vector3(0, 0, 100), start.Player);
                    AssertSafeSetup(entities.GetComponent<WorldTransform>(scout).Position);
                    added.Add(scout);
                }
                return result with { StartingUnits = [.. result.StartingUnits, .. added] };

                void AssertSafeSetup(Vector3 position)
                {
                    foreach (AxisAlignedBounds bounds in obstacles)
                        Assert.False(position.X >= bounds.Minimum.X && position.X <= bounds.Maximum.X &&
                            position.Z >= bounds.Minimum.Z && position.Z <= bounds.Maximum.Z,
                            "A fixture gun/scout must start outside every original civil footprint.");
                    foreach (Vector3 aim in targets)
                        Assert.True(Vector2.Distance(new(position.X, position.Z), new(aim.X, aim.Z)) > 36,
                            "A fixture gun/scout must start outside all28m blast fields plus8m authored dispersion.");
                }
            }
        };
        return new(composition, targets, guns);
    }

    private sealed class Audit(MatchRuntime match, Stopwatch clock) : ISimulationTickObserver
    {
        internal List<CombatEvent> Impacts { get; } = new(64);
        internal List<Collapse> Collapses { get; } = new(Targets);
        private readonly bool[] _seen = new bool[Targets];
        internal ulong LastImpactTick { get; private set; }
        public void OnTickCompleted(SimulationContext context)
        {
            foreach (CombatEvent item in match.Services.CombatRuntime.Events)
                if (item.Tick == context.Tick && item.Type == CombatEventType.Impact && item.Weapon == DirectorateContent.WeaponIds.MobileArtillery)
                { Impacts.Add(item); LastImpactTick = context.Tick.Value; }
            for (int index = 0; index < Targets; index++)
                if (!_seen[index] && match.Services.SettlementBuildings.GetCondition(index).Stage == SettlementBuildingStage.Rubble)
                {
                    KnownSettlementBuilding known = match.Services.SettlementKnowledge.Capture(Faction).Get(index);
                    Collapses.Add(new(index, context.Tick.Value, clock.Elapsed.TotalSeconds, known.ObservedAtTick, known.WitnessedAtTick));
                    _seen[index] = true;
                }
        }
    }

    private sealed record Fixture(MatchComposition Composition, Vector3[] Targets, List<EntityId> Guns);
    private sealed record Collapse(int ObjectIndex, ulong Tick, double WallSeconds, ulong ObservedAtTick, ulong? WitnessedAtTick);
    private sealed record TickSample(ulong Tick, double DueWallSeconds, double StartedWallSeconds, double CompletedWallSeconds,
        double SimulationIncludingExtractionCpuMilliseconds, double WorldUpdateCpuMilliseconds);
    private sealed record GpuSample(double TotalMilliseconds, double ObjectsMilliseconds, double VegetationMilliseconds,
        double ShadowMilliseconds, double ParticleMilliseconds, double CompositionMilliseconds);
    private sealed record FrameSample(ulong Fence, string Phase, ulong Tick, double WallSeconds, double SimulationCpuMilliseconds,
        double WorldUpdateCpuMilliseconds, int AdvancedTicks, double PrepareCpuMilliseconds, double RenderCpuMilliseconds,
        int CompletedCollapses, int ActualActiveCollapseClocks, int ActualActiveFireClocks, double? YoungestAgeSeconds, double? OldestAgeSeconds,
        ParticleVfxDiagnostics Particles, int SettlementInstances)
    {
        public GpuSample? Gpu { get; set; }
        public double CycleCpuMilliseconds { get; set; }
    }
    private sealed record EpisodeResult(object Report, string CommandControl, int CompletedTargets, int WitnessedTargets,
        int AcceptedCommandObjects, int AcceptedArtilleryUnits, ulong TickWindow, double WallWindow, double MaximumSchedulerLag, bool CompleteTimingEvidence);
    private static object Summarize(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return new { count = sorted.Length, median = sorted.Length == 0 ? (double?)null : sorted[sorted.Length / 2],
            p95 = sorted.Length == 0 ? (double?)null : sorted[(int)Math.Ceiling(sorted.Length * .95) - 1],
            p99 = sorted.Length == 0 ? (double?)null : sorted[(int)Math.Ceiling(sorted.Length * .99) - 1],
            maximum = sorted.Length == 0 ? (double?)null : sorted[^1] };
    }
    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "ForgeLine.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException();
    }
    private static string Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd(), error = process.StandardError.ReadToEnd(); process.WaitForExit();
        Assert.True(process.ExitCode == 0, error); return text.Trim();
    }
}
