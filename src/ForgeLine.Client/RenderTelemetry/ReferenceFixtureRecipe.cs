using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation;
using ForgeLine.World;
using ForgeLine.Game;
using ForgeLine.Input;

namespace ForgeLine.Client;

// One authored native world state, shared by the reference runner and real render owner.
// No simulation is started and no authoritative commands or world state are modified.
internal sealed class ReferenceFixtureRecipe
{
    private readonly DebugLine[] _lines;
    private readonly DebugLabel[] _labels;
    internal VisualReferenceScene Fixture { get; }
    internal PresentationSnapshot Snapshot { get; }
    internal PlayerActionPanelView Panel { get; }
    internal RtsCameraSettings CameraSettings { get; }
    internal RtsCameraState InitialCamera { get; }
    internal RtsInformationLayerView Information { get; }
    internal DebugDraw Indicators { get; }
    internal TerrainPresentationProfile TerrainProfile { get; }
    internal RenderQualitySettings Settings { get; }
    internal GraphicsAtmosphereSettings Atmosphere { get; }
    internal SceneLightingSettings Lighting { get; }
    internal RtsReferenceDisplay Display { get; }
    internal uint RasterDpi { get; }
    internal float UiScale { get; }
    internal double VisualSeconds { get; }
    // The gallery's short flashes are already one tick old. Preserve that phase instead of aging them past expiry.
    internal double ParticlePrimingStepSeconds => ParticlePrimingStepSecondsFor(Fixture.Kind);
    internal static double ParticlePrimingStepSecondsFor(VisualReferenceSceneKind kind) =>
        kind == VisualReferenceSceneKind.WeaponEffectsGalleryV1 ? 0 : .1;
    internal string Fingerprint { get; }
    internal object IdentityInputs { get; }
    internal string InputBytesBase64 { get; }
    internal string CaseKey { get; }
    internal int OwnerObservationVersion { get; }
    internal int OwnerCycleCapacity { get; }
    internal string? PostWindowControlDirectory { get; }
    internal int RepeatCaptures { get; }
    internal bool CaptureStageDiagnostics { get; }
    internal bool CaptureShadowDiagnostics { get; }
    internal bool ContinueAfterMismatch { get; }
    internal ReferenceCollectorMode CollectorMode { get; }
    internal string? AdapterBindingDirectory { get; }
    internal string SnapshotFingerprint { get; }
    internal ReferenceCameraPath CameraPath { get; }
    internal int Warmups { get; }
    internal int Samples { get; }
    internal bool Software { get; }
    internal string OutputRoot { get; }
    internal string RuntimeFingerprint { get; }
    internal RtsCameraState[] SampleCameras { get; }

    internal ReferenceFixtureRecipe(VisualReferenceScene fixture, TerrainWorld terrain, RuntimeAssetCatalog catalog,
        VisualReferenceCaptureRequest request, RtsReferenceDisplay display, RenderQuality quality, RtsReferenceZoom zoom,
        uint rasterDpi, float uiScale, string? runtimeFingerprint = null)
    {
        CaseKey = BuildCaseKey(fixture.Kind, request, display, quality, zoom, uiScale);
        Fixture = fixture; Display = display; RasterDpi = rasterDpi; UiScale = uiScale;
        Settings = (request.GraphicsSettings ?? new RenderQualitySettings()) with { Quality = quality };
        BiomeLook biome = BiomeLook.For(request.BiomeProfileId);
        Atmosphere = biome.Air(MatchDaylightPresets.Atmosphere(request.Daylight, GraphicsAtmosphereSettings.Default), request.Daylight) with { LocalHaze = request.LocalHaze };
        Lighting = biome.Light(MatchDaylightPresets.Lighting(request.Daylight, SceneLightingSettings.Default), request.Daylight);
        TerrainProfile = fixture.ResolveTerrainProfile(TerrainPresentationProfile.CreateCentralDivide(catalog));
        if (request.SurfaceMarks.Length > 0) TerrainProfile = TerrainProfile.WithSurfaceMarks(new TerrainSurfaceMarks(request.SurfaceMarks));
        CameraSettings = (fixture.Kind == VisualReferenceSceneKind.BattleTheatre
            ? BattleTheatreTour.CreateCameraSettings(fixture.Target, terrain.WorldBounds, zoom, request.WholeMap)
            : RtsVisualReference.CreatePictureCameraSettings(fixture.Target, zoom, request.InspectionDistanceMeters)) with
        {
            InitialYawRadians = request.YawDegrees == 45 ? RtsVisualReference.YawRadians : request.YawDegrees * MathF.PI / 180
        };
        InitialCamera = new RtsCamera(CameraSettings).CaptureState();
        (Snapshot, Panel) = UiReferenceStates.Hud(fixture.Snapshot, UiReferenceScenario.World, display.Width, display.Height, rasterDpi, uiScale);
        SnapshotFingerprint = ReferenceSnapshotHistory.Fingerprint(fixture.Fingerprint, fixture.PreviousSnapshot);
        VisualSeconds = fixture.Snapshot.Tick.Value * fixture.Snapshot.TickDuration.TotalSeconds;
        var selected = fixture.Overlay is not null ? [] : fixture.Snapshot.Instances.ToArray().Where(x => x.Selectable.IsSelectable).Take(3).Select(x => x.Entity).ToArray();
        Information = RtsInformationLayerView.Empty with { SelectedEntities = selected, PointerPosition = new(display.Width * .5f, display.Height * .5f),
            OverlayMode = fixture.Overlay?.Mode ?? StrategicOverlayMode.None };
        Indicators = fixture.Overlay?.Draw ?? new DebugDraw { Enabled = true };
        foreach (var instance in fixture.Snapshot.Instances.ToArray().Where(x => selected.Contains(x.Entity)))
        {
            if (fixture.Kind is VisualReferenceSceneKind.CommandCoreProduction or VisualReferenceSceneKind.InfantryRifleProduction or VisualReferenceSceneKind.InfantryEngineerProduction or VisualReferenceSceneKind.InfantryRepeated or VisualReferenceSceneKind.InfantryBattleProduction)
                RtsWorldMarkerVisualization.DrawSelected(Indicators, instance, new(0, .8f, .2f, 1), terrain);
            else Indicators.Circle(instance.Transform.Position + Vector3.UnitY, 5, new(0, .8f, .2f, 1));
        }
        _lines = Indicators.Lines.ToArray(); _labels = Indicators.Labels.ToArray();
        CameraPath = request.CameraPath; Samples = request.Samples;
        Warmups = request.RunProfile == ReferenceRunProfile.RendererCold ? 0 : request.Warmups;
        OwnerObservationVersion=request.OwnerObservationVersion;OwnerCycleCapacity=request.OwnerCycleCapacity;PostWindowControlDirectory=request.PostWindowControlDirectory;
        CollectorMode = request.CollectorMode; RepeatCaptures = request.RepeatCaptures; AdapterBindingDirectory = request.AdapterBindingDirectory;
        Software = request.Software; OutputRoot = request.OutputRoot;
        CaptureStageDiagnostics = request.CaptureStageDiagnostics; CaptureShadowDiagnostics = request.CaptureShadowDiagnostics;
        ContinueAfterMismatch = request.ContinueAfterMismatch;
        RuntimeFingerprint = runtimeFingerprint ?? VisualReferenceCapture.RuntimeFingerprint(catalog.RuntimeRoot);
        SampleCameras = Enumerable.Range(0, Samples).Select(i => CameraPath == ReferenceCameraPath.Fronts
            ? BattleTheatreTour.PoseAt(fixture.CameraStops, CameraSettings, InitialCamera, i * BattleTheatreTour.Seconds / Samples)
            : ReferencePerformanceSamples.CameraPose(InitialCamera, CameraPath, i, Samples)).ToArray();
        IdentityInputs = new
        {
            recipeVersion = 1, fixture.Kind, SnapshotFingerprint, VisualSeconds, request.MechanicalSeconds,
            alpha = 1, particleAgeSeconds = fixture.Kind == VisualReferenceSceneKind.WeaponEffectsGalleryV1
                ? fixture.Snapshot.TickDuration.TotalSeconds : .2,
            particleDelta = 0, paused = true, Settings, Atmosphere,
            request.SurfaceMarks, Display, RasterDpi, UiScale, CameraSettings, CameraPath, Samples,
            ui = WorldUiIdentity(Panel, Information), selected, lines = Indicators.Lines.ToArray(), labels = Indicators.Labels.ToArray(), RuntimeFingerprint
        };
        byte[] inputBytes = SerializeIdentityInputs(IdentityInputs);
        InputBytesBase64 = Convert.ToBase64String(inputBytes);
        Fingerprint = Convert.ToHexString(SHA256.HashData(inputBytes));
    }
    internal static byte[] SerializeIdentityInputs(object inputs) => JsonSerializer.SerializeToUtf8Bytes(inputs, VisualReferenceCapture.JsonOptions);
    internal static object WorldUiIdentity(in PlayerActionPanelView panel, in RtsInformationLayerView information)
    {
        // World fixtures have no interactive ring. Do not silently drop its span-backed state.
        if (panel.IsOpen || panel.Ring.UsesRing || panel.Ring.Open || panel.Ring.Group is not null)
            throw new NotSupportedException("Interactive panel/ring states need their separate authored UI contract.");
        var bindings = panel.Bindings ?? GameplayBindingRegistry.Default;
        var ring = panel.Ring;
        return new
        {
            scenario = UiReferenceScenario.World,
            panel = new
            {
                panel.Mode, panel.SelectedIndex, panel.Priority, panel.ProductionMode, panel.DesiredStockQuantity,
                panel.LogisticsPriority, panel.StockThresholdField, panel.StockMinimum, panel.StockTarget, panel.StockMaximum,
                panel.AutomaticResupplyEnabled, panel.AutomaticFuelThreshold, panel.AutomaticAmmunitionThreshold,
                panel.PointerCaptured, panel.OriginX, panel.OriginY, panel.SupplyPriority, panel.HoveredIndex,
                panel.PointerPressed, panel.ContextualPending, panel.ContextualActivationTick, panel.ContextualSessionId,
                panel.SelectionPending, panel.ContextualHoveredIndex, panel.ContextualPressed, panel.Motion,
                panel.LogisticsSteps, panel.StockPreview, panel.StockConflict,
                bindings = GameplayBindingRegistry.Definitions.Select(definition => new
                { definition.Action, key = bindings.Key(definition.Action), prompt = bindings.Prompt(definition.Action) }).ToArray(),
                ring = new { ring.Entity, ring.Session, ring.SelectionRevision, ring.Revision, ring.SingleOwned,
                    ring.Open, ring.Resolved, ring.Opacity, ring.HoveredSlot, ring.Pressed, ring.GroupFactsCurrent,
                    ring.VisibleMembers, ring.Global, ring.GlobalAnchor,
                    geometry = new { ring.Geometry.Anchor, ring.Geometry.Center, ring.Geometry.InnerRadius, ring.Geometry.OuterRadius, ring.Geometry.Count },
                    group = (object?)null }
            },
            information
        };
    }
    internal static string BuildCaseKey(VisualReferenceSceneKind kind, VisualReferenceCaptureRequest request,
        RtsReferenceDisplay display, RenderQuality quality, RtsReferenceZoom zoom, float uiScale)
    {
        string key = $"{kind}-{display.Width}x{display.Height}-{quality}-{zoom}";
        if (request.Daylight != MatchDaylight.ClearDay) key += $"-{request.Daylight}";
        if (request.BiomeProfileId is { } climate) key += "-" + climate.Split('.')[1];
        if (request.RasterDpi != 0) key += $"-Dpi{request.RasterDpi}";
        if (request.YawDegrees != 45) key += "-Yaw" + request.YawDegrees.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (request.MechanicalSeconds is double seconds) key += "-MechanicalT" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (request.InspectionDistanceMeters != 0) key += "-Inspection" + request.InspectionDistanceMeters.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (request.WholeMap) key += "-WholeMap";
        if (request.RunProfile != ReferenceRunProfile.Warm) key += $"-{request.RunProfile}";
        if (request.CameraPath != ReferenceCameraPath.Fixed) key += $"-{request.CameraPath}";
        if (uiScale != 1) key += FormattableString.Invariant($"-UiWorld-Scale{uiScale:0.00}");
        return key;
    }
    internal int FrameCount => checked(Warmups + Samples + (CameraPath == ReferenceCameraPath.Fixed ? 0 : 3));
    internal RenderWorld CreateWorld() => ReferenceSnapshotHistory.Create(Snapshot, Fixture.PreviousSnapshot);
    internal RtsCameraState CameraAt(int ordinal) => ordinal < Warmups || ordinal >= Warmups + Samples ? InitialCamera : SampleCameras[ordinal - Warmups];
    internal ClientRenderFrame Frame(int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(ordinal, FrameCount);
        var camera = CameraAt(ordinal);
        return new(camera, Display.Width, Display.Height, false, default, Panel, default, FormationTemplate.Compact,
            _lines, _labels, [], [], RasterDpi, Information, UiScale,
            MetricsActive: false);
    }
}

// One outstanding pose request; ACK is only issued after an actual successful host presentation.
internal sealed class ReferenceFixtureSequence(int count)
{
    private readonly object _gate = new();
    private int _requested = -1, _acknowledged = -1;
    internal void Request(int ordinal)
    {
        lock (_gate)
        {
            if (ordinal != _requested + 1 || _requested != _acknowledged || ordinal >= count)
                throw new InvalidOperationException("Fixture requests must be contiguous with one outstanding presentation.");
            _requested = ordinal;
        }
    }
    internal bool TryRead(out int ordinal)
    {
        lock (_gate) { ordinal = _requested; return _requested > _acknowledged; }
    }
    internal void Acknowledge(int ordinal)
    {
        lock (_gate)
        {
            if (_requested != ordinal || _acknowledged + 1 != ordinal)
                throw new InvalidOperationException("Fixture presentation ACK is stale, duplicate or skipped.");
            _acknowledged = ordinal;
        }
    }
    internal int Acknowledged { get { lock (_gate) return _acknowledged; } }
}

internal static class ReferenceFixturePresentation
{
    internal static void RequireSuccessful(ulong beforeCount, ulong afterCount, GraphicsFrameSubmission? before, GraphicsFrameSubmission? after)
    {
        if (afterCount != checked(beforeCount + 1) || after is not { SubmittedFence: > 0, Generation: > 0, ResourceGeneration: > 0 } actual ||
            before is not { } previous || actual.Generation != previous.Generation || actual.SubmittedFence <= previous.SubmittedFence || actual.Submission != checked(previous.Submission + 1))
            throw new InvalidDataException("Every fixture attempt must submit and present one new actual frame; skipped/stale attempts cannot be retried or consumed.");
    }
}
