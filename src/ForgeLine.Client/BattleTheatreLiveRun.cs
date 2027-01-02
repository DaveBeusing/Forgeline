using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

internal sealed record BattleTheatreLiveRequest
{
    public required string OutputPath { get; init; }
    public required string Commit { get; init; }
    public required string RuntimeRoot { get; init; }
    public bool Software { get; init; }
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public RenderQuality Quality { get; init; } = RenderQuality.Medium;
    /// <summary>Length of the measured battle in match time.</summary>
    public double Seconds { get; init; } = BattleTheatreTour.Seconds;

    /// <summary>Side of the map in steps of 4,096 m. Two is the largest map.</summary>
    public int MapScale { get; init; } = 1;

    /// <summary>Size of each army, or null for the full strength of the large battle. The largest map always has 500 or fewer.</summary>
    public int? UnitsPerSide { get; init; }

    /// <summary>Aircraft, helicopters and drones of each side. Zero leaves the sky empty.</summary>
    public int AirUnitsPerSide { get; init; }

    /// <summary>Share of the picture size in which the world is drawn, or null for that of the quality.</summary>
    public float? ResolutionScale { get; init; }

    /// <summary>Lets the debug layer of Direct3D check every call. An error fails the run. The times are then of no use.</summary>
    public bool DebugLayer { get; init; }

    /// <summary>Battles in a row in one window, each with its own map and renderers. The report shows the memory after each.</summary>
    public int Battles { get; init; } = 1;

    /// <summary>The fronts fight in turns and the fallen are replaced after each turn, so a long battle keeps its strength to the end.</summary>
    public bool FrontsInTurns { get; init; }

    /// <summary>Threads that help the render thread, or null for the number that a match uses.</summary>
    public int? FrameHelpers { get; init; }
    /// <summary>Another level of the shadows alone. A software adapter always gets the lowest quality.</summary>
    public DirectionalShadowQuality? Shadows { get; init; }
    /// <summary>False draws all shadows in every frame, for comparison.</summary>
    public bool KeepsShadows { get; init; } = true;
    /// <summary>Memory for textures and meshes. Null takes that of the quality, and zero loads everything in full.</summary>
    public int? AssetMegabytes { get; init; }
    /// <summary>
    /// Runs every tick while its pictures are drawn, as in a match. This shows what the pictures cost the ticks.
    /// </summary>
    public bool TicksBesidePictures { get; init; }

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(OutputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(RuntimeRoot);
        if (Commit is not { Length: 40 }) throw new ArgumentException("The live battle requires a complete source commit.");
        if (Width is < 320 or > 7680 || Height is < 240 or > 4320 || !Enum.IsDefined(Quality) || Shadows is { } shadows && !Enum.IsDefined(shadows)) throw new ArgumentException("Unsupported picture size or quality.");
        if (AssetMegabytes is < 0 or > 0 and < 16 or > 65536) throw new ArgumentException("The live battle needs 16 MB or more for textures and meshes, or zero for all of them.");
        if (FrameHelpers is < 0 or > 63) throw new ArgumentException("The live battle uses 0 to 63 helpers.");
        if (!double.IsFinite(Seconds) || Seconds is < 1 or > 1800) throw new ArgumentException("The live battle lasts 1 to 1,800 seconds.");
        if (UnitsPerSide is < 50 or > 500) throw new ArgumentException("Each army of the live battle has 50 to 500 units.");
        if (AirUnitsPerSide is < 0 or > 100) throw new ArgumentException("Each side of the live battle has 0 to 100 units in the air.");
        if (MapScale is not (1 or 2)) throw new ArgumentException("The map of the live battle has a side of 4,096 or 8,192 m.");
        if (ResolutionScale is { } scale && (!float.IsFinite(scale) || scale is < .5f or > 1)) throw new ArgumentException("The live battle draws the world in half to full size.");
        if (Battles is < 1 or > 20) throw new ArgumentException("The live run has 1 to 20 battles in a row.");
    }
}

/// <summary>
/// The large battle in motion: both armies attack while the camera takes its tour. Every tick is followed by three
/// pictures, as in a match with 60 pictures per second. Ticks and pictures run one after the other, so neither
/// disturbs the timing of the other, unless the request puts them side by side. The snapshot of a tick is prepared beside them, as in a match.
/// </summary>
internal static class BattleTheatreLiveRun
{
    private const int FramesPerTick = 3, WarmupFrames = 32, TurnSeconds = 60, SettlingSeconds = 10;

    internal static int Run(string requestPath)
    {
        try
        {
            BattleTheatreLiveRequest request = JsonSerializer.Deserialize<BattleTheatreLiveRequest>(File.ReadAllText(requestPath), VisualReferenceCapture.JsonOptions)
                ?? throw new ArgumentException("Empty live battle request.");
            request.Validate();
            if (!ClientBuildIdentity.SourceRevision.Equals(request.Commit, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Requested commit does not match the built client. Rebuild this revision.");
            if (File.Exists(request.OutputPath)) throw new IOException("An existing measurement is never overwritten.");
            string report = Measure(request).ToJsonString(VisualReferenceCapture.JsonOptions);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.OutputPath))!);
            File.WriteAllText(request.OutputPath, report);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[battle-theatre:failure] {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }

    private static JsonNode Measure(BattleTheatreLiveRequest request)
    {
        RuntimeAssetCatalog catalog = RuntimeAssetCatalog.Load(request.RuntimeRoot);
        using var platform = new WindowsPlatform();
        using IWindow window = platform.CreateWindow(new("FORGELINE Battle Theatre", request.Width, request.Height));
        using IGraphicsDevice graphics = GraphicsDeviceFactory.CreateForWindow(window, new()
        { EnableVSync = false, EnableMemoryDiagnostics = true, ForceSoftwareAdapter = request.Software, AllowSoftwareAdapterFallback = request.Software,
          EnableDebugLayer = request.DebugLayer || GraphicsConfiguration.Default.EnableDebugLayer });
        graphics.Resize(request.Width, request.Height);
        graphics.RenderFrame(GraphicsColor.ForgeLineClear);
        if (request.DebugLayer && !graphics.Diagnostics.Debug.Enabled) throw new InvalidOperationException("The debug layer is not installed. Windows offers it as the optional feature 'Graphics Tools'.");
        var afterBattles = new List<MemoryAfterBattle>(request.Battles);
        JsonNode report;
        do
        {
            report = JsonSerializer.SerializeToNode(Fight(request, catalog, platform, graphics), VisualReferenceCapture.JsonOptions)!;
            // Released resources stay until the graphics card has finished the frames that used them.
            graphics.WaitForIdle();
            for (int i = 0; i < FramesPerTick; i++) graphics.RenderFrame(GraphicsColor.ForgeLineClear);
            graphics.WaitForIdle();
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var memory = ((IGraphicsFrameObservation)graphics).SampleMemoryBudget();
            using var process = Process.GetCurrentProcess();
            afterBattles.Add(new(memory.LocalUsageBytes, graphics.Diagnostics.Health.LiveResourceCount, GC.GetTotalMemory(false), process.PrivateMemorySize64));
        } while (afterBattles.Count < request.Battles);
        report["memoryAfterBattles"] = JsonSerializer.SerializeToNode(afterBattles, VisualReferenceCapture.JsonOptions);
        return report;
    }

    private static object Fight(BattleTheatreLiveRequest request, RuntimeAssetCatalog catalog, WindowsPlatform platform, IGraphicsDevice graphics)
    {
        var composition = ClientRenderConfiguration.Resolve(graphics, new RenderQualitySettings { Quality = request.Quality, ResolutionScale = request.ResolutionScale }, request.Width, request.Height,
            SceneLightingSettings.Default, GraphicsAtmosphereSettings.Default);
        composition.Apply(graphics);
        var profile = composition.Profile;
        if (request.Shadows is { } shadowQuality)
        {
            profile = profile with { Shadows = new(shadowQuality) };
            graphics.ConfigureDirectionalShadows(profile.Shadows);
        }
        var lighting = composition.Lighting;

        using BattleTheatre theatre = BattleTheatreMap.Create(catalog, request.MapScale, background: true, unitsPerSide: request.UnitsPerSide ?? (request.MapScale == 1 ? null : 500), airUnitsPerSide: request.AirUnitsPerSide);
        theatre.Advance();
        theatre.Background!.WaitUntilPublished();
        var terrain = theatre.Map.Terrain;
        AssetStreamingSettings.Configure(graphics, request.AssetMegabytes switch
        {
            null => AssetStreamingSettings.For(profile.Active, graphics.AvailableMemoryBudgetBytes),
            0 => null,
            { } megabytes => new(megabytes * 1024L * 1024)
        });
        using var ground = new TerrainRenderer(graphics, terrain, runtimeAssets: catalog, lighting: lighting, surfaceDetail: profile.TerrainDetail,
            textureDetail: profile.Textures, residency: profile.TerrainResidency.ForGameplay(terrain.Chunks.Count), environment: profile.Environment,
            presentationProfile: theatre.Map.Profile) { DebugChunksEnabled = false };
        int helpers = request.FrameHelpers ?? SimpleInstanceRenderer.HelpersFor(Environment.ProcessorCount);
        using var workers = new WorkerTeam(helpers, "ForgeLine Frame");
        using var objects = new SimpleInstanceRenderer(graphics, catalog, lighting: lighting, lodDiameterScale: profile.LodDiameterScale,
            textureDetail: profile.Textures, vegetationMotion: profile.VegetationMotion, environment: profile.Environment, vegetation: profile.Vegetation, workers: workers) { SoldierMotion = profile.SoldierMotion, MovingFittings = profile.MovingFittings };
        using var particles = new ParticleVfxRenderer(graphics, catalog, profile.Particles, lighting, terrain, ground.PresentationProfile, profile.Textures);
        var lights = new LocalLightRenderer(graphics, lighting);
        var air = new AirLightRenderer(lighting, terrain);
        using var clouds = new CloudRenderer(graphics, lighting, profile.MovingClouds, profile.Environment.CloudCover);
        var world = new RenderWorld();
        var keptShadows = new KeptShadows { Enabled = request.KeepsShadows };
        RtsCameraSettings cameraSettings = BattleTheatreTour.CreateCameraSettings(theatre.Fronts[0], terrain.WorldBounds, RtsReferenceZoom.CloseTactical, wholeMap: false);
        var camera = new RtsCamera(cameraSettings);
        RtsCameraState start = camera.CaptureState();
        int width = Scaled(request.Width), height = Scaled(request.Height);

        var shownTick = theatre.CurrentTick;
        world.Update(theatre.Snapshots);
        double? detailMilliseconds = null;
        for (int i = 0; i < WarmupFrames; i++)
        {
            objects.WarmsUp = true;
            Frame(1, 0);
            objects.WarmsUp = false;
            long settling = Stopwatch.GetTimestamp();
            objects.SettleDetail(TimeSpan.FromSeconds(30));
            detailMilliseconds ??= Stopwatch.GetElapsedTime(settling).TotalMilliseconds;
        }
        AssetStreamingDiagnostics? assetsAtStart = objects.StreamingDiagnostics;
        graphics.WaitForIdle();

        int ticks = (int)Math.Round(request.Seconds * theatre.TicksPerSecond), unitsAtStart = theatre.CountUnits();
        var tick = new List<double>(ticks); var extraction = new List<double>(ticks); var tickBytes = new List<double>(ticks);
        var preparation = new List<double>(ticks); var pictureAge = new List<double>(ticks);
        var frame = new List<double>(ticks * FramesPerTick); var frameBytes = new List<double>(ticks * FramesPerTick); var gpu = new List<double>(ticks * FramesPerTick);
        var shadowGpu = new List<double>(ticks * FramesPerTick);
        var objectUploads = new List<double>(ticks * FramesPerTick); var decorationUploads = new List<double>(ticks * FramesPerTick);
        ulong lastFence = graphics.Diagnostics.Frame?.GpuSubmissionFence ?? 0;
        int[] collections = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        // Every front gets the same time, so the larger map takes longer.
        double round = BattleTheatreTour.Seconds * request.MapScale * request.MapScale;
        double delta = 1.0 / (theatre.TicksPerSecond * FramesPerTick);
        int reinforcements = 0, turnTicks = (int)(TurnSeconds * theatre.TicksPerSecond), fewestUnits = unitsAtStart;
        if (!request.FrontsInTurns) theatre.StartFighting();
        for (int i = 0; i < ticks; i++)
        {
            if (request.FrontsInTurns && i % turnTicks == 0)
            {
                fewestUnits = Math.Min(fewestUnits, theatre.CountUnits());
                reinforcements += theatre.FightOnly(i / turnTicks);
            }
            shownTick = theatre.CurrentTick;
            Task? beside = request.TicksBesidePictures ? Task.Run(Advance) : null;
            if (beside is null) { Advance(); shownTick = theatre.CurrentTick; }
            for (int f = 1; f <= FramesPerTick; f++)
            {
                if (!platform.PumpEvents()) throw new OperationCanceledException("The window was closed.");
                double seconds = (i * FramesPerTick + f) * delta;
                camera.ApplyState(BattleTheatreTour.PoseAt(theatre.Fronts, cameraSettings, start, seconds, round));
                long allocated = GC.GetAllocatedBytesForCurrentThread(), begin = Stopwatch.GetTimestamp();
                // A snapshot may become ready between two pictures.
                world.Update(theatre.Snapshots);
                Frame(f / (float)FramesPerTick, delta);
                frame.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
                objectUploads.Add(objects.SubmissionMetrics.FrameUploadBytes);
                decorationUploads.Add(objects.DecorationDiagnostics.FrameUploadBytes);
                frameBytes.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
                Observe();
            }
            beside?.GetAwaiter().GetResult();
            preparation.Add(theatre.Snapshots.LastPreparationMilliseconds);
            if (theatre.Snapshots.TryReadLatest(out PresentationSnapshot shown)) pictureAge.Add(theatre.CurrentTick - shown.Tick.Value);
        }
        graphics.WaitForIdle();
        Observe();
        var diagnostics = graphics.Diagnostics;
        if (diagnostics.Resources.TextureBindingFailureCount != 0 || diagnostics.Health.SubmissionFaultCount != 0 || diagnostics.Debug.Enabled && diagnostics.Debug.ErrorCount != 0)
            throw new InvalidOperationException("The live battle was drawn with failed bindings or submissions.");
        return new
        {
            schemaVersion = 1, commit = request.Commit, adapter = diagnostics.Device, request.Software, request.Width, request.Height, request.Quality, resolutionScale = profile.ResolutionScale, mapMeters = terrain.WorldBounds.Maximum.X - terrain.WorldBounds.Minimum.X, memory = ((IGraphicsFrameObservation)graphics).SampleMemoryBudget(), shadows = profile.Shadows.Quality,
            matchSeconds = request.Seconds, ticks, framesPerTick = FramesPerTick, ticksBesidePictures = request.TicksBesidePictures, frameThreads = workers.Size,
            processors = Environment.ProcessorCount, units = new { start = unitsAtStart, end = theatre.CountUnits(), fewestBeforeReinforcement = request.FrontsInTurns ? fewestUnits : (int?)null, reinforcements },
            // In the first ten seconds most code runs for the first time.
            afterTenSeconds = tick.Count <= SettlingSeconds * (int)theatre.TicksPerSecond ? null : new { tickMilliseconds = Distribution(Later(tick)), extractionMilliseconds = Distribution(Later(extraction)) },
            tickMilliseconds = Distribution(tick), extractionMilliseconds = Distribution(extraction), preparationMilliseconds = Distribution(preparation),
            pictureAgeTicks = Distribution(pictureAge), skippedTicks = theatre.Snapshots.SkippedTicks,
            frameMilliseconds = Distribution(frame), longestFrames = Longest(frame, delta), longestTicks = Longest(tick, 1 / theatre.TicksPerSecond), longestExtractions = Longest(extraction, 1 / theatre.TicksPerSecond), gpuMilliseconds = Distribution(gpu), shadowGpuMilliseconds = Distribution(shadowGpu),
            uploadedBytes = new { objects = Distribution(objectUploads), decorations = Distribution(decorationUploads) },
            assets = new { startViewMilliseconds = detailMilliseconds, start = assetsAtStart, end = objects.StreamingDiagnostics },
            shadowViews = new { renewed = keptShadows.Renewals, usedAgain = keptShadows.Reuses },
            allocatedBytes = new { perTickWithExtraction = Distribution(tickBytes), perFrame = Distribution(frameBytes) },
            collections = new { gen0 = GC.CollectionCount(0) - collections[0], gen1 = GC.CollectionCount(1) - collections[1], gen2 = GC.CollectionCount(2) - collections[2] },
            peakWorkingSetBytes = Process.GetCurrentProcess().PeakWorkingSet64
        };

        void Advance()
        {
            // Systems also allocate on the threads of the job scheduler, so ticks count the whole process.
            long before = GC.GetTotalAllocatedBytes(precise: true);
            tick.Add(theatre.Advance().TotalMilliseconds);
            tickBytes.Add(GC.GetTotalAllocatedBytes(precise: true) - before);
            extraction.Add(theatre.LastExtraction.TotalMilliseconds);
        }

        List<double> Later(List<double> values) => values[(SettlingSeconds * (int)theatre.TicksPerSecond)..];

        int Scaled(int size) => Math.Max(1, (int)Math.Ceiling(size * (double)profile.ResolutionScale));

        void Observe()
        {
            var latest = graphics.Diagnostics;
            if (latest.Frame is not { } completed || completed.GpuSubmissionFence <= lastFence) return;
            lastFence = completed.GpuSubmissionFence;
            if (latest.GpuFrameMilliseconds is { } milliseconds) gpu.Add(milliseconds);
            if (latest.DirectionalShadows?.GpuMilliseconds is { } shadows) shadowGpu.Add(shadows);
        }

        void Frame(float alpha, double elapsed)
        {
            bool keepsShadows = request.KeepsShadows && graphics.MayUseEarlierFrames && profile.Shadows.CascadeCount > 1;
            GraphicsShadowCascades? shadow = profile.Shadows.Enabled ? DirectionalShadowProjection.Create(camera, width, height, lighting, profile.Shadows, keepsShadows) : null;
            double visualSeconds = (shownTick + alpha) / theatre.TicksPerSecond;
            particles.Prepare(world, camera, width, height, elapsed, share: alpha);
            if (world.CurrentSnapshot is { } shown) ground.Observe(shown);
            ground.Prepare(camera, width, height);
            objects.Prepare(camera, world, new(width, height, alpha, shadow, profile.Shadows.MaximumCasters, visualSeconds, true) { KeepsShadows = keepsShadows }, particles);
            graphics.RenderFrame(GraphicsColor.ForgeLineClear, context =>
            {
                var passes = new ClientWorldPassRecorder(ground, objects, particles, lights, world, camera, alpha, visualSeconds, keptShadows: keptShadows, air: air, clouds: clouds);
                ClientWorldPassSequence.Record(context,
                    composition.Atmosphere.Enabled ? SceneAtmosphereSettings.CreateView(camera, context.Width, context.Height) : null,
                    shadow, profile.Shadows, ref passes);
                context.BeginPass(GraphicsFramePass.Overlay);
            });
            objects.Submit();
            objects.Retire();
        }
    }

    private readonly record struct MemoryAfterBattle(ulong GraphicsBytes, int GraphicsResources, long ManagedBytes, long PrivateBytes);

    private readonly record struct SlowMoment(double Seconds, double Milliseconds);

    private static object Distribution(List<double> values) => VisualReferenceCapture.Distribution([.. values]);

    /// <summary>The slowest pictures or ticks and when they came, in match seconds.</summary>
    private static SlowMoment[] Longest(List<double> frames, double secondsPerFrame) =>
        frames.Select((milliseconds, index) => new SlowMoment(Math.Round(index * secondsPerFrame, 2), milliseconds))
            .OrderByDescending(static moment => moment.Milliseconds).Take(10).ToArray();
}
