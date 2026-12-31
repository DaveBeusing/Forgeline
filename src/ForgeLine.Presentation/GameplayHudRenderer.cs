using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum GameplayHudState : byte
{
    WaitingForSnapshot,
    WaitingForPlayerData,
    Ready
}

public sealed class GameplayHudRenderer : IDisposable
{
    private readonly IGameplayHudSurface[] _surfaces;
    private readonly ResourcePowerHudSurface? _statusSurface;
    private readonly RtsInformationHudSurface? _information;
    private bool _disposed;
    private GameplayHudSkinDiagnostics _frameSkin;

    public GameplayHudRenderer(
        IGraphicsDevice graphics,
        RuntimeAssetCatalog? runtimeAssets = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);

        var prepared = new List<IGameplayHudSurface>();
        try
        {
            prepared.Add(new OperationsWorldOverlaySurface(graphics));
            _statusSurface = new ResourcePowerHudSurface(graphics, runtimeAssets);
            prepared.Add(_statusSurface);
            // The enlarged map covers the crew display.
            prepared.Add(new CrewDisplaySurface(graphics, runtimeAssets));
            _information = new RtsInformationHudSurface(graphics, runtimeAssets);
            prepared.Add(_information);
            // The signs of the units never cover the words of the ring.
            prepared.Add(new PlayerActionRingHudSurface(graphics, runtimeAssets));
            prepared.Add(new SelectedUnitOrderStatusSurface(graphics));
            prepared.Add(new WorldHoverTooltipSurface(graphics, runtimeAssets));
            prepared.Add(new AimReadoutSurface(graphics, runtimeAssets));
            prepared.Add(new OperationsHudSurface(graphics, runtimeAssets));
            prepared.Add(new NavigationDiagnosticsHudSurface(graphics));
            _surfaces = prepared.ToArray();
        }
        catch
        {
            for (int i = prepared.Count - 1; i >= 0; i--) prepared[i].Dispose();
            throw;
        }
    }

    public GameplayHudState State { get; private set; }

    /// <summary>The printed part of the map. It may still be painted in the background.</summary>
    public Task<MapChart>? Chart { get => _information?.Chart; set
        {
            if (_information is not null) _information.Chart = value;
            foreach (IGameplayHudSurface surface in _surfaces) if (surface is OperationsHudSurface operations) operations.Chart = value;
        }
    }

    public int LastRenderedVertexCount { get; private set; }

    public GameplayHudSkinDiagnostics SkinDiagnostics
    {
        get
        {
            GameplayHudSkinDiagnostics result = default;
            foreach (var surface in _surfaces) result = result.Combine(surface.SkinDiagnostics);
            return result with { Draws = _frameSkin.Draws, Vertices = _frameSkin.Vertices,
                VertexUploadBytes = _frameSkin.VertexUploadBytes, MissingAssets = _frameSkin.MissingAssets, DroppedQuads = _frameSkin.DroppedQuads };
        }
    }

    public UiTextDiagnostics TextDiagnostics
    {
        get
        {
            int glyphs = 0, vertices = 0, missing = 0, dropped = 0; long upload = 0; bool ready = true; string? failure = null;
            foreach (var surface in _surfaces)
            {
                var text = surface.TextDiagnostics; glyphs += text.Glyphs; vertices += text.Vertices;
                missing += text.MissingGlyphs; dropped += text.DroppedGlyphs; upload += text.UploadBytes;
                ready &= text.AtlasReady; failure ??= text.FailureReason;
            }
            return new(glyphs, vertices, missing, dropped, upload, ready, failure);
        }
    }

    public int LastHoverTooltipVertexCount { get; private set; }
    public HudRect LastHoverTooltipBounds { get; private set; }
    public int LastGuidanceVertexCount { get; private set; }

    public static GameplayHudState ResolveState(PresentationSnapshot? snapshot) =>
        snapshot is null ? GameplayHudState.WaitingForSnapshot :
        snapshot.PlayerExperience is null ? GameplayHudState.WaitingForPlayerData : GameplayHudState.Ready;

    internal GameplayHudRenderer(
        IGameplayHudSurface[] surfaces)
    {
        ArgumentNullException.ThrowIfNull(surfaces);

        if (surfaces.Any(
                static surface =>
                    surface is null))
        {
            throw new ArgumentException(
                "Gameplay HUD surfaces cannot contain null entries.",
                nameof(surfaces));
        }

        _surfaces =
            surfaces.ToArray();
    }

    public void Render(
        IGraphicsCommandContext context,
        RtsCamera camera,
        PresentationSnapshot? snapshot,
        in AxisAlignedBounds worldBounds,
        in RtsInformationLayerView informationLayer,
        in PlayerActionPanelView actionPanel,
        in TacticalTargetingView tacticalTargeting,
        FormationTemplate activeFormation,
        CombatGroupOverviewView combatGroups,
        in PreAlphaUxView preAlphaUx,
        uint dpi,
        float uiScale,
        DebugDraw? gameplayOverlay = null,
        RuntimeMetricsView runtimeMetrics = default,
        HoverTooltipView hoverTooltip = default,
        bool showRuntimeMetrics = false,
        OperationsView operations = default,
        TimeSpan presentationTime = default,
        bool animateNotifications = false,
        bool animateOperations = false,
        NotificationExpansion notificationExpansion = default, NavigationDiagnosticsView navigationDiagnostics = default,
        TacticalDisplaySettings displaySettings = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(combatGroups);
        foreach (var surface in _surfaces) surface.ConfigureDisplay(displaySettings);

        GameplayHudLayout layout =
            GameplayHudLayout.Create(
                context.Width,
                context.Height,
                dpi,
                uiScale).For(snapshot is null ? HudViewMode.Full : informationLayer.View);
        bool mapOpen = snapshot is not null && informationLayer.SituationMap.Open;
        // Its report list has the warnings.
        if (mapOpen) layout = layout with { AlertStack = default, SecondaryView = default, Minimap = default };
        else if (preAlphaUx.Mode == PreAlphaUxMode.None) layout = layout.WithCrew(snapshot, informationLayer.SelectedEntities, operations);
        _frameSkin = default;
        State = ResolveState(snapshot);
        LastRenderedVertexCount = 0;
        LastHoverTooltipVertexCount = 0;
        LastHoverTooltipBounds = default;
        LastGuidanceVertexCount = 0;
        if (snapshot is null)
        {
            _statusSurface?.RenderWaiting(context, layout, runtimeMetrics, showRuntimeMetrics);
            _frameSkin = _statusSurface?.SkinDiagnostics ?? default;
            LastRenderedVertexCount = _statusSurface?.LastRenderedVertexCount ?? 0;
            return;
        }
        var renderContext =
            new GameplayHudRenderContext(
                context,
                camera,
                snapshot,
                worldBounds,
                informationLayer,
                actionPanel,
                tacticalTargeting,
                activeFormation,
                combatGroups,
                preAlphaUx,
                layout,
                dpi,
                uiScale,
                gameplayOverlay,
                runtimeMetrics,
                hoverTooltip,
                showRuntimeMetrics,
                operations,
                presentationTime,
                animateNotifications,
                animateOperations,
                notificationExpansion, navigationDiagnostics);

        foreach (IGameplayHudSurface surface in _surfaces)
        {
            // The situation map needs the screen for itself. Only the status strip stays.
            if (mapOpen && surface is not (ResourcePowerHudSurface or RtsInformationHudSurface)) continue;
            surface.Render(
                renderContext);
            _frameSkin = _frameSkin.Combine(surface.SkinDiagnostics);
            LastRenderedVertexCount += surface.LastRenderedVertexCount;
            if (surface is RtsInformationHudSurface information)
                LastGuidanceVertexCount = information.LastGuidanceVertexCount;
            if (surface is WorldHoverTooltipSurface tooltip)
            {
                LastHoverTooltipVertexCount = surface.LastRenderedVertexCount;
                LastHoverTooltipBounds = tooltip.LastBounds;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        for (int index =
                 _surfaces.Length - 1;
             index >= 0;
             index--)
        {
            _surfaces[index].Dispose();
        }

        _disposed = true;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }
}
