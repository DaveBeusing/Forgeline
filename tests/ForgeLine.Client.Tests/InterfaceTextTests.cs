using System.Globalization;
using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

/// <summary>Draws every state of the surface catalog in both languages and looks at each line of text.</summary>
[Collection("Exclusive native and timing qualification")]
public sealed class InterfaceTextTests
{
    // These states hold invented names that are longer than any real one, to show that long text ends with dots.
    private static readonly UiReferenceScenario[] Overlong = [UiReferenceScenario.SettingsLong, UiReferenceScenario.ControlsLong,
        UiReferenceScenario.LoadGame, UiReferenceScenario.LoadBroken, UiReferenceScenario.SelectionLongName,
        UiReferenceScenario.NotificationsExpanded, UiReferenceScenario.NotificationDetails];

    [Theory]
    [InlineData("en-US", 1920, 1080, 1f)] [InlineData("de-DE", 1920, 1080, 1f)]
    public void NoTextIsSmallerThan14PixelsAndNoneIsCut(string language, int width, int height, float scale)
    {
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        Draw(language, width, height, scale, static state => state != UiReferenceScenario.World, (state, samples, _) =>
        {
            foreach (UiTextSample line in samples)
            {
                if (line.Size < 13.99f) problems.Add($"{state}: {line.Size:0.0} px: {line.Text}");
                if ((line.Cut || line.Text.Contains('…', StringComparison.Ordinal)) && !Overlong.Contains(state)) problems.Add($"{state}: cut at {line.Size:0.0} px: {line.Text}");
            }
        });
        if (Environment.GetEnvironmentVariable("FORGELINE_TEXT_REPORT") is { Length: > 0 } report) File.WriteAllLines($"{report}-{language}-{width}x{height}x{scale.ToString(CultureInfo.InvariantCulture)}.txt", problems);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("en-US")] [InlineData("de-DE")]
    public void EveryWarningAndEveryLineOfTheMinimapFitsItsPlace(string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try
        {
            var layout = GameplayHudLayout.Create(1920, 1080, 96);
            var problems = new List<string>();
            void Look(string text, float room) { if (UiFontMetrics.Default.Measure(text, 14) is float needed && needed > room) problems.Add($"{needed:0} of {room:0}: {text}"); }
            var warnings = Enum.GetValues<PlayerAlertState>().Where(static kind => kind != PlayerAlertState.None).Select(AlertLifecycleTracker.Label).Concat([
                "PRODUCTION BLOCKED / NO INPUT", "PRODUCTION BLOCKED / NO POWER", "PRODUCTION BLOCKED / OUTPUT FULL", "PRODUCTION BLOCKED / PAUSED",
                "PRODUCTION BLOCKED / MULTIPLE CURRENT CAUSES", "POWER BROWNOUT", "POWER OFFLINE", "POWER CONSTRAINED / MULTIPLE STATES", "POWER OFFLINE / 3 SHARED CAUSE(S) / LIMITED",
                "SUPPLY CRITICAL / UNSUPPLIED", "WORK COMPLETED / 12 UNIT(S) / 12 BUILDING(S)", "AIR ATTACK / NORTHEAST"]);
            float title = ActionableAlertLayout.TitleWidth(layout);
            foreach (string warning in warnings) Look(HudText.Say(warning), title);
            float line = RtsMinimapInteractionLayout.GetLegendRect(layout).Width - 10 * HudInformationLayout.MinimapScale(layout);
            foreach (StrategicOverlayMode mode in Enum.GetValues<StrategicOverlayMode>())
            {
                Look(HudText.Get(RtsStrategicOverlayHudModel.Label(mode)) + ", 128 " + HudText.Get(mode == StrategicOverlayMode.Front ? "Layer.Sectors" : "Layer.Marks"), line);
                if (mode != StrategicOverlayMode.None) Look(HudText.Get(RtsStrategicOverlayHudModel.Legend(mode)), line);
            }
            Look(HudText.Format("Goal.Points", 1000, 1000, 1000), line);
            Look(HudText.Format("Goal.TownFalls", 60), line);
            foreach (string from in new[] { "NORTH", "NORTHEAST", "EAST", "SOUTHEAST", "SOUTH", "SOUTHWEST", "WEST", "NORTHWEST" })
            {
                Look(HudText.Format("Goal.LastAttack", HudText.Get(from), "12:34"), line);
                Look(HudText.Format("Goal.Attack", 10, 12, HudText.Get(from)), line);
                Look(HudText.Format("Goal.NextAttack", 10, 12, HudText.Get(from), "2:30"), line);
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    internal static void Draw(string language, int width, int height, float scale, Func<UiReferenceScenario, bool> wanted,
        Action<UiReferenceScenario, IReadOnlyList<UiTextSample>, Func<byte[]>> look)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try
        {
            const uint Dpi = 96;
            var catalog = RuntimeAssetCatalog.Load(Path.Combine(WorldAudioMixerTests.RepositoryRoot(), "assets/runtime"));
            using var platform = new WindowsPlatform();
            using IWindow window = platform.CreateWindow(new("FORGELINE interface text", 1280, 720));
            using var graphics = GraphicsDeviceFactory.CreateForWindow(window, new() { ForceSoftwareAdapter = true, EnableVSync = false });
            graphics.Resize(width, height);
            var battlefield = CentralDivideBattlefield.Create();
            var terrain = CentralDivideTerrainFactory.Create(battlefield);
            var fixture = VisualReferenceScene.Create(VisualReferenceSceneKind.BattlefieldCombat, terrain);
            using var hud = new GameplayHudRenderer(graphics, catalog) { Chart = Task.FromResult(MapChart.Create(battlefield, terrain, [], fixture.Snapshot.ChunkDecorations)) };
            using var frontend = new FrontendOverlayRenderer(graphics);
            frontend.PrepareSkin(catalog);
            Assert.True(frontend.SkinReady);
            var layout = GameplayHudLayout.Create(width, height, Dpi, scale);
            foreach (UiReferenceScenario state in Enum.GetValues<UiReferenceScenario>().Where(wanted))
            {
                var camera = new RtsCamera(RtsVisualReference.CreatePictureCameraSettings(fixture.Target, state == UiReferenceScenario.MinimapStrategic ? RtsReferenceZoom.Strategic : RtsReferenceZoom.NormalGameplay));
                (PresentationSnapshot snapshot, PlayerActionPanelView panel) = UiReferenceStates.Hud(fixture.Snapshot, state, width, height, Dpi, scale);
                var world = new RenderWorld(); var buffer = new PresentationSnapshotBuffer(); buffer.Publish(snapshot); world.Update(buffer);
                if (ObjectActionRingCapture.IsRing(state)) panel = ObjectActionRingCapture.View(snapshot, state, world, camera, layout, Dpi, scale);
                else if (panel.IsOpen) panel = ObjectActionRingCapture.Present(snapshot, panel, world, camera, layout, Dpi, scale);
                bool targets = state == UiReferenceScenario.Targeting;
                var selected = panel.Ring.Group is not null ? snapshot.PlayerActions!.Tactical!.SelectedEntities.ToArray() :
                    fixture.Snapshot.Instances.ToArray().Where(static i => i.Selectable.IsSelectable).Take(3).Select(static i => i.Entity).ToArray();
                var information = RtsInformationLayerView.Empty with { SelectedEntities = selected, MinimapEnabled = true, HasPointer = targets, PointerPosition = new Vector2(width, height) * .5f };
                var targeting = targets ? new TacticalTargetingView(TacticalTargetingMode.Attack, 2, 1, 1, 0) { HasPointerTarget = true, PointerTargetValid = true, PointerWorldTarget = fixture.Target } : default;
                var ux = UiReferenceStates.IsOnboarding(state) || state >= UiReferenceScenario.GroupRing ? default(PreAlphaUxView) with
                {
                    ShowOnboarding = true, Guidance = new EarlyGameGuidanceController().Update(snapshot, true, layout: layout),
                    Onboarding = OnboardingPresentation.Resolve(layout, UiReferenceStates.OnboardingCollapse(state), detailed: true)
                } : default;
                HoverTooltipView Tooltip(Vector2 place, int index) => new(snapshot.SessionId, default, default, place, true, width, height, layout.Scale, panel.Mode, DockControl: 2, DockIndex: index);
                var hover = state switch
                {
                    UiReferenceScenario.GameplayTooltip => Tooltip(new(width * .65f, height * .6f), 0),
                    UiReferenceScenario.DockQueueTooltip or UiReferenceScenario.DockTechnologyTooltip or UiReferenceScenario.LogisticsPolicyTooltip => Tooltip(new(width * .65f, height * .45f), panel.SelectedIndex),
                    UiReferenceScenario.RingTooltip when panel.Ring.Geometry.IsValid => Tooltip(panel.Ring.Geometry.LabelCenter(0), 0),
                    _ => default
                };
                if (hover.DockControl == 0 && panel.Ring is { Open: true, Resolved: true, Geometry.IsValid: true } ring)
                    hover = new(snapshot.SessionId, default, default, ring.Geometry.Center, true, width, height, layout.Scale, SelectionStatus: true, SelectionRevision: ring.SelectionRevision, MenuRevision: ring.Revision);
                var operations = UiReferenceStates.IsRules(state) ? UiReferenceStates.RuleView(snapshot, state) : state switch
                {
                    UiReferenceScenario.NotificationDetails => new OperationsView(true, Session: snapshot.SessionId, Notifications: true),
                    UiReferenceScenario.Operations or UiReferenceScenario.OperationsEmpty or UiReferenceScenario.OperationsMissing =>
                        new OperationsView(true, Session: snapshot.SessionId, Selected: snapshot.Operations is { Facilities.Count: > 0 } data ? data.Facilities[0].Entity : default),
                    _ => default
                };
                FrontendSurfaceView? page = UiReferenceStates.IsFrontend(state) ? UiReferenceStates.Frontend(state, width, height, Dpi, scale) : null;
                void Record(IGraphicsCommandContext context)
                {
                    context.BeginPass(GraphicsFramePass.Overlay);
                    if (page is null || page.Value.Kind == FrontendSurfaceKind.PauseMenu || page.Value.PauseContext)
                        hud.Render(context, camera, snapshot, terrain.WorldBounds, information, panel, targeting, FormationTemplate.Compact, CombatGroupOverviewView.Empty, ux, Dpi, scale,
                            hoverTooltip: hover, operations: operations);
                    if (page is { } view) frontend.Render(context, view);
                }
                var clear = new GraphicsColor(.32f, .34f, .27f, 1);
                graphics.RenderFrame(clear, Record);
                var samples = UiTextBatch.Samples = [];
                try { graphics.RenderFrame(clear, Record); }
                finally { UiTextBatch.Samples = null; }
                look(state, samples, () => graphics.CaptureFrame(clear, Record));
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
