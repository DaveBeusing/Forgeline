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
    [InlineData("en-US", 1920, 1080, 1f)] [InlineData("de-DE", 1920, 1080, 1f)] [InlineData("de-DE", 1280, 720, 1f)]
    [InlineData("de-DE", 1920, 1080, 1.5f)] [InlineData("de-DE", 3440, 1440, 1f)] [InlineData("de-DE", 3840, 2160, 2f)]
    public void NoTextIsSmallerThan14PixelsAndNoneIsCut(string language, int width, int height, float scale)
    {
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        string? pictures = Environment.GetEnvironmentVariable("FORGELINE_INTERFACE_PICTURES");
        Draw(language, width, height, scale, static state => state != UiReferenceScenario.World, (state, samples, capture) =>
        {
            if (!string.IsNullOrEmpty(pictures)) ReferenceCaptureImage.WritePng(Path.Combine(pictures, $"{state}-{language}-{width}x{height}x{scale.ToString(CultureInfo.InvariantCulture)}.png"), width, height, capture());
            foreach (UiTextSample line in samples)
            {
                if (line.Size < 13.99f && height >= 1080) problems.Add($"{state}: {line.Size:0.0} px: {line.Text}");
                if ((line.Cut || line.Text.Contains('…', StringComparison.Ordinal)) && !Overlong.Contains(state)) problems.Add($"{state}: cut at {line.Size:0.0} px: {line.Text}");
            }
        });
        if (Environment.GetEnvironmentVariable("FORGELINE_TEXT_REPORT") is { Length: > 0 } report) File.WriteAllLines($"{report}-{language}-{width}x{height}x{scale.ToString(CultureInfo.InvariantCulture)}.txt", problems);
        Assert.Empty(problems);
    }

    [Fact]
    public void NoSurfaceTakesMemoryInEveryFrame()
    {
        var problems = new List<string>();
        var lines = new List<string>();
        Draw("de-DE", 2560, 1440, 1, static state => state != UiReferenceScenario.World, (state, _, _) => { }, (state, bytes, milliseconds, vertices) =>
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{state},{bytes},{milliseconds:0.000},{vertices}"));
            if (bytes > 0) problems.Add($"{state}: {bytes} bytes");
        });
        if (Environment.GetEnvironmentVariable("FORGELINE_INTERFACE_COST") is { Length: > 0 } report) File.WriteAllLines(report, lines);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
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
            float line = RtsInformationOverlayRenderer.LegendRoom(RtsMinimapInteractionLayout.GetLegendRect(layout), HudInformationLayout.MinimapScale(layout));
            void Lines(string text)
            {
                NotificationText.Line(text, line, 14, out int first);
                NotificationText.Line(text.AsSpan(first), line, 14, out int second);
                if (first + second < text.Length) problems.Add("More than two lines: " + text);
            }
            foreach (StrategicOverlayMode mode in Enum.GetValues<StrategicOverlayMode>().Where(static mode => mode != StrategicOverlayMode.None)) Lines(HudText.Get(RtsStrategicOverlayHudModel.Legend(mode)));
            Lines(HudText.Format("Goal.Points", 1000, 1000, 1000));
            Lines(HudText.Format("Goal.TownFalls", 60));
            foreach (string from in new[] { "NORTH", "NORTHEAST", "EAST", "SOUTHEAST", "SOUTH", "SOUTHWEST", "WEST", "NORTHWEST" })
            {
                Lines(HudText.Format("Goal.LastAttack", HudText.Get(from), "12:34"));
                Lines(HudText.Format("Goal.Attack", 10, 10, HudText.Get(from)));
                Lines(HudText.Format("Goal.NextAttack", 10, 10, HudText.Get(from), "2:30"));
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct()));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    internal static void Draw(string language, int width, int height, float scale, Func<UiReferenceScenario, bool> wanted,
        Action<UiReferenceScenario, IReadOnlyList<UiTextSample>, Func<byte[]>> look,
        Action<UiReferenceScenario, long, double, int>? cost = null)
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
                var selected = panel.Ring.Group is not null ? snapshot.PlayerActions!.Tactical!.SelectedEntities.ToArray() :
                    fixture.Snapshot.Instances.ToArray().Where(static i => i.Selectable.IsSelectable).Take(3).Select(static i => i.Entity).ToArray();
                var (information, targeting, ux, hover, operations, groups) = UiReferenceView.Create(snapshot, state, panel, layout, selected, fixture.Target);
                information = information with { MinimapEnabled = true };
                if (hover.DockControl == 0 && panel.Ring is { Open: true, Resolved: true, Geometry.IsValid: true } ring)
                    hover = new(snapshot.SessionId, default, default, ring.Geometry.Center, true, width, height, layout.Scale, SelectionStatus: true, SelectionRevision: ring.SelectionRevision, MenuRevision: ring.Revision);
                FrontendSurfaceView? page = UiReferenceStates.IsFrontend(state) ? UiReferenceStates.Frontend(state, width, height, Dpi, scale) : null;
                long bytes = 0, ticks = 0;
                void Record(IGraphicsCommandContext context)
                {
                    context.BeginPass(GraphicsFramePass.Overlay);
                    long allocated = GC.GetAllocatedBytesForCurrentThread(), started = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (page is null || page.Value.Kind == FrontendSurfaceKind.PauseMenu || page.Value.PauseContext)
                        hud.Render(context, camera, snapshot, terrain.WorldBounds, information, panel, targeting, FormationTemplate.Compact, groups, ux, Dpi, scale,
                            hoverTooltip: hover, operations: operations);
                    if (page is { } view) frontend.Render(context, view);
                    ticks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                    bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                }
                var clear = new GraphicsColor(.32f, .34f, .27f, 1);
                graphics.RenderFrame(clear, Record);
                if (cost is not null)
                {
                    // The least of several frames, because the runtime itself needs memory until it has optimized a method.
                    long leastBytes = long.MaxValue, leastTicks = long.MaxValue;
                    for (int frame = 0; frame < 200 && (leastBytes > 0 || frame < 6); frame++)
                    {
                        graphics.RenderFrame(clear, Record);
                        leastBytes = Math.Min(leastBytes, bytes); leastTicks = Math.Min(leastTicks, ticks);
                    }
                    cost(state, leastBytes, leastTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, hud.LastRenderedVertexCount);
                    continue;
                }
                var samples = UiTextBatch.Samples = [];
                try { graphics.RenderFrame(clear, Record); }
                finally { UiTextBatch.Samples = null; }
                look(state, samples, () => graphics.CaptureFrame(clear, Record));
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }
}
