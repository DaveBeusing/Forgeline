using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal enum HudAlertSeverity : byte
{
    Information = 0,
    Warning = 1,
    Critical = 2
}

internal static class ResourcePowerHudModel
{
    public const int AuthoritativeResourceCount = ResourceStripLayout.Resources;
    public const ulong CommandFeedbackLifetimeTicks = 80;

    public static bool IsCommandFeedbackVisible(
        in PlayerExperienceSnapshot experience)
    {
        PlayerCommandFeedback feedback =
            experience.Feedback;

        return feedback.Kind !=
                   PlayerCommandFeedbackKind.None &&
               feedback.State !=
                   PlayerCommandFeedbackState.None &&
               experience.Tick.Value >=
                   feedback.ResolvedAtTick.Value &&
               experience.Tick.Value -
                   feedback.ResolvedAtTick.Value <=
                   CommandFeedbackLifetimeTicks;
    }

    public static string ResolvePowerStateLabel(
        in PlayerPowerSummary power) =>
        !double.IsFinite(power.Generation) || !double.IsFinite(power.Demand) ? "UNAVAILABLE" :
        power.IsConstrained
            ? "CONSTRAINED"
            : "STABLE";

    public static int ResolveNotificationCount(
        in PlayerExperienceSnapshot experience) =>
        CountActiveAlerts(
            experience.Alerts) +
        (IsCommandFeedbackVisible(
            experience)
            ? 1
            : 0);

    public static HudAlertSeverity ResolveAlertSeverity(
        PlayerAlertState alert) =>
        alert switch
        {
            PlayerAlertState.CommandCoreDestroyed or PlayerAlertState.CommandCoreUnderAttack =>
                HudAlertSeverity.Critical,
            PlayerAlertState.CommandCoreDamaged =>
                HudAlertSeverity.Critical,
            PlayerAlertState.SupplyCritical =>
                HudAlertSeverity.Critical,
            PlayerAlertState.ProductionBlocked =>
                HudAlertSeverity.Warning,
            PlayerAlertState.CargoFleetShortage or PlayerAlertState.SectorEndangered or PlayerAlertState.AirAttack or PlayerAlertState.DepositRunsOut =>
                HudAlertSeverity.Warning,
            PlayerAlertState.LowPower =>
                HudAlertSeverity.Warning,
            _ =>
                HudAlertSeverity.Information
        };

    public static int CountActiveAlerts(
        PlayerAlertState alerts)
    {
        int count = 0;

        if (HasAlert(
                alerts,
                PlayerAlertState.LowPower))
        {
            count++;
        }

        if (HasAlert(
                alerts,
                PlayerAlertState.ProductionBlocked))
        {
            count++;
        }

        if (HasAlert(
                alerts,
                PlayerAlertState.SupplyCritical))
        {
            count++;
        }

        if (HasAlert(
                alerts,
                PlayerAlertState.CommandCoreDamaged))
        {
            count++;
        }

        if (HasAlert(
                alerts,
                PlayerAlertState.CommandCoreDestroyed))
        {
            count++;
        }

        if (HasAlert(
                alerts,
                PlayerAlertState.CargoFleetShortage))
        {
            count++;
        }

        if (HasAlert(alerts, PlayerAlertState.CommandCoreUnderAttack)) count++;
        if (HasAlert(alerts, PlayerAlertState.WorkCompleted)) count++;
        if (HasAlert(alerts, PlayerAlertState.SectorEndangered)) count++;
        if (HasAlert(alerts, PlayerAlertState.AirAttack)) count++;
        if (HasAlert(alerts, PlayerAlertState.DepositRunsOut)) count++;
        return count;
    }

    public static bool HasAlert(
        PlayerAlertState alerts,
        PlayerAlertState alert) =>
        (alerts & alert) !=
        PlayerAlertState.None;

    public static string GetResourceLabel(int index) => index switch
    {
        0 => "Ferrous Ore", 1 => "Volatiles", 2 => "Silicates", 3 => "Steel",
        4 => "Fuel", 5 => "Electronics", 6 => "Ammunition", 7 => "Rare Elements", _ => string.Empty
    };

    public static RtsUiIcon GetResourceIcon(
        int index) =>
        index switch
        {
            0 => RtsUiIcon.ResourceFerrousOre,
            1 => RtsUiIcon.ResourceVolatiles,
            2 => RtsUiIcon.ResourceSilicates,
            3 => RtsUiIcon.ResourceSteel,
            4 => RtsUiIcon.ResourceFuel,
            5 => RtsUiIcon.ResourceElectronics,
            6 => RtsUiIcon.ResourceAmmunition,
            7 => RtsUiIcon.ResourceRareElements,
            _ => throw new ArgumentOutOfRangeException(
                nameof(index))
        };

    public static RtsUiIcon GetResourceIcon(ForgeLine.Core.ResourceId resource) =>
        resource == ResourceIds.FerrousOre ? RtsUiIcon.ResourceFerrousOre :
        resource == ResourceIds.Volatiles ? RtsUiIcon.ResourceVolatiles :
        resource == ResourceIds.Silicates ? RtsUiIcon.ResourceSilicates :
        resource == ResourceIds.RareElements ? RtsUiIcon.ResourceRareElements :
        resource == ResourceIds.Steel ? RtsUiIcon.ResourceSteel :
        resource == ResourceIds.Fuel ? RtsUiIcon.ResourceFuel :
        resource == ResourceIds.Electronics ? RtsUiIcon.ResourceElectronics :
        resource == ResourceIds.Ammunition ? RtsUiIcon.ResourceAmmunition : RtsUiIcon.None;

    public static double GetResourceQuantity(
        in PlayerResourceSummary resources,
        int index) =>
        index switch
        {
            0 => resources.FerrousOre,
            1 => resources.Volatiles,
            2 => resources.Silicates,
            3 => resources.Steel,
            4 => resources.Fuel,
            5 => resources.Electronics,
            6 => resources.Ammunition,
            7 => resources.RareElements,
            _ => throw new ArgumentOutOfRangeException(
                nameof(index))
        };

    public static int ResolveVisibleResourceCount(
        float availableWidth,
        float cellWidth)
    {
        if (!float.IsFinite(availableWidth) ||
            !float.IsFinite(cellWidth) ||
            availableWidth <= 0.0f ||
            cellWidth <= 0.0f)
        {
            return 0;
        }

        return Math.Clamp(
            (int)MathF.Floor(
                availableWidth /
                cellWidth),
            0,
            AuthoritativeResourceCount);
    }
}

internal sealed class ResourcePowerHudSurface : IGameplayHudSurface
{
    private readonly ResourcePowerHudRenderer _renderer;

    public ResourcePowerHudSurface(
        IGraphicsDevice graphics,
        RuntimeAssetCatalog? runtimeAssets)
    {
        _renderer =
            new ResourcePowerHudRenderer(
                graphics,
                runtimeAssets);
    }

    public GameplayHudRegion Regions =>
        GameplayHudRegion.TopStatusBar |
        GameplayHudRegion.AlertStack;

    public UiTextDiagnostics TextDiagnostics => _renderer.TextDiagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _renderer.SkinDiagnostics;
    public int LastRenderedVertexCount => _renderer.LastRenderedVertexCount;
    public void ConfigureDisplay(TacticalDisplaySettings settings) => _renderer.ConfigureDisplay(settings);

    public void Render(
        in GameplayHudRenderContext context) =>
        _renderer.Render(
            context.Graphics,
            context.Snapshot,
            context.Layout,
            context.RuntimeMetrics,
            context.ShowRuntimeMetrics,
            dockExpanded: context.ActionPanel.DockExpanded, localFeedback: context.PreAlphaUx.Placement.Visible ? "" : context.PreAlphaUx.InteractionHint,
            presentationTime: context.PresentationTime, animateNotifications: context.AnimateNotifications,
            expansion: context.NotificationExpansion);

    public void RenderWaiting(IGraphicsCommandContext graphics, in GameplayHudLayout layout,
        in RuntimeMetricsView metrics, bool showRuntimeMetrics = false) =>
        _renderer.Render(graphics, null, layout, metrics, showRuntimeMetrics);

    public void Dispose() =>
        _renderer.Dispose();
}

internal sealed partial class ResourcePowerHudRenderer : IDisposable
{
    private const int MaxVertices = 131_072;
    private const int VertexStride = 24;
    private const float GlyphPixelSize = 1.25f;
    private const float GlyphAdvance = 7.5f;

    private static readonly Vector4 PanelColor =
        GameplayHudVisualStyle.PanelBackground;
    private static readonly Vector4 DividerColor =
        GameplayHudVisualStyle.Border;
    private static readonly Vector4 TextColor =
        GameplayHudVisualStyle.TextPrimary;
    private static readonly Vector4 MutedTextColor =
        GameplayHudVisualStyle.TextSecondary;

    private readonly IGraphicsDevice _graphics;
    private readonly UiTextBatch _text;
    internal void ConfigureDisplay(TacticalDisplaySettings settings) => _text.HighContrast = settings.HighContrast;
    private readonly GameplayHudSkin _skin;
    private readonly IGraphicsPipeline _pipeline;
    private readonly Dictionary<int, IGraphicsBuffer> _vertexBuffers =
        new(4);
    private readonly OverlayVertex[] _vertices =
        new OverlayVertex[MaxVertices];
    private readonly RuntimeUiIconPalette? _runtimePalette;
    private readonly NotificationSurfaceMotion _notificationMotion = new();

    private int _vertexCount;
    private float _scale = 1.0f;
    private bool _disposed;

    public ResourcePowerHudRenderer(
        IGraphicsDevice graphics,
        RuntimeAssetCatalog? runtimeAssets)
    {
        _graphics =
            graphics ??
            throw new ArgumentNullException(nameof(graphics));

        _pipeline =
            FlatColorPipeline.Create(
                graphics);
        _runtimePalette =
            runtimeAssets is null
                ? null
                : new RuntimeUiIconPalette(
                    runtimeAssets);
        _text = new UiTextBatch(graphics);
        try { _skin = new(graphics, runtimeAssets, icons: true, portraits: false); }
        catch { _text.Dispose(); _pipeline.Dispose(); throw; }
    }

    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;
    public GameplayHudSkinDiagnostics SkinDiagnostics => _skin.Diagnostics;
    public int LastRenderedVertexCount { get; private set; }

    public void Render(
        IGraphicsCommandContext graphics,
        PresentationSnapshot? snapshot,
        in GameplayHudLayout layout,
        in RuntimeMetricsView metrics = default,
        bool showRuntimeMetrics = false, bool hideNotifications = false, bool dockExpanded = false, string localFeedback = "",
        TimeSpan presentationTime = default, bool animateNotifications = false,
        NotificationExpansion expansion = default)
    {
        ThrowIfDisposed();
        _text.Begin();
        ArgumentNullException.ThrowIfNull(graphics);
        if (graphics.Width > 0 && graphics.Height > 0) _skin.Begin(graphics, layout.Scale);

        if (graphics.Width <= 0 ||
            graphics.Height <= 0 ||
            layout.SafeArea.IsEmpty)
        {
            LastRenderedVertexCount = 0;
            return;
        }

        _vertexCount = 0;
        _scale = layout.Scale;

        if (layout.View != HudViewMode.Hidden)
        {
            if (snapshot?.PlayerExperience is PlayerExperienceSnapshot experience)
            {
                EmitStatusStrip(snapshot, experience, layout, graphics.Width, graphics.Height, presentationTime, animateNotifications);
                if (!hideNotifications)
                {
                    EmitNotificationStack(snapshot, experience, layout, dockExpanded, graphics.Width, graphics.Height, localFeedback,
                        presentationTime, animateNotifications, expansion);
                }
            }
            else if (!layout.TopStatusBar.IsEmpty)
            {
                HudRect bar = layout.TopStatusBar;
                if (!_skin.Panel(bar, "panel.resource")) EmitQuad(bar.X, bar.Y, bar.Width, bar.Height, PanelColor, graphics.Width, graphics.Height);
                ReadOnlySpan<char> label = HudText.Get(snapshot is null ? "Strip.WaitingMatch" : "Strip.WaitingPlayer");
                if (!_text.AddCentered(label, bar, 14 * MathF.Min(_scale, 1.5f), MutedTextColor,
                    graphics.Width, graphics.Height))
                    EmitText(label, bar.X + 8 * _scale, bar.Y + 12 * _scale,
                        MutedTextColor, graphics.Width, graphics.Height);
            }
        }
        _scale = layout.Scale;


        if (_vertexCount == 0 && _skin.Vertices == 0 && _text.VertexCount == 0)
        {
            LastRenderedVertexCount = 0;
            return;
        }

        _skin.Flush(graphics);
        if (_vertexCount > 0)
        {
            IGraphicsBuffer vertexBuffer =
                GetFrameVertexBuffer(
                    graphics.FrameIndex);
            vertexBuffer.SetData<OverlayVertex>(
                _vertices.AsSpan(
                    0,
                    _vertexCount));

            graphics.SetPipeline(
                _pipeline);
            graphics.SetVertexBuffer(
                vertexBuffer,
                VertexStride);
            graphics.Draw(
                _vertexCount);

        }

        _text.Render(graphics);
        LastRenderedVertexCount = _vertexCount + _text.VertexCount + _skin.Vertices;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (IGraphicsBuffer buffer in
                 _vertexBuffers.Values)
        {
            buffer.Dispose();
        }

        _vertexBuffers.Clear();
        _skin.Dispose();
        _text.Dispose();
        _pipeline.Dispose();
        _disposed = true;
    }

    /// <summary>Left-aligned sentence on the vertical midline of its row.</summary>
    private bool AddRow(ReadOnlySpan<char> text, in HudRect row, float size, Vector4 color, int width, int height) =>
        _text.Add(text, row.X, row.Y + (row.Height - UiFontMetrics.Default.Description.LineHeight * size /
            UiFontMetrics.Default.Description.PixelSize) * .5f, size, color, width, height, row.Width);

    private void EmitExpandedNotification(in HudRect bounds, in NotificationExpansion expansion,
        float fontSize, int width, int height)
    {
        float progress = Math.Clamp(expansion.Progress, 0, 1);
        if (!_skin.Panel(bounds, "panel.raised", NotificationSurfaceVisuals.BackgroundOpacity * progress))
            EmitQuad(bounds.X, bounds.Y, bounds.Width, bounds.Height,
                GameplayHudVisualStyle.PanelRaised with { W = NotificationSurfaceVisuals.BackgroundOpacity * progress }, width, height);
        if (progress < .999f || expansion.Content.Length == 0) return;
        float padding = MathF.Max(5, fontSize * .45f);
        float size = fontSize * .88f;
        float heightPerLine = UiFontMetrics.Default.Description.LineHeight /
            UiFontMetrics.Default.Description.PixelSize * size;
        float textWidth = MathF.Max(1, bounds.Width - padding * 2);
        int perPage = Math.Clamp((int)((bounds.Height - padding * 2) / heightPerLine) - 1, 1, 5);
        ReadOnlySpan<char> content = expansion.Content.AsSpan();
        int totalLines = 0, offset = 0;
        while (offset < content.Length)
        {
            _ = NotificationText.Line(content[offset..], textWidth, size, out int consumed);
            offset += Math.Max(1, consumed);
            totalLines++;
        }
        int pages = Math.Max(1, (totalLines + perPage - 1) / perPage);
        int page = (int)((uint)expansion.Page % (uint)pages);
        int first = page * perPage;
        offset = 0;
        for (int line = 0; line < first + perPage && offset < content.Length; line++)
        {
            ReadOnlySpan<char> value = NotificationText.Line(content[offset..], textWidth, size, out int consumed);
            if (line >= first)
            {
                var rect = new HudRect(bounds.X + padding,
                    bounds.Y + padding + (line - first) * heightPerLine, textWidth, heightPerLine);
                if (!AddRow(value, rect, size, TextColor, width, height))
                    EmitText(value, rect.X, rect.Y, TextColor, width, height);
            }
            offset += Math.Max(1, consumed);
        }
        Span<char> pageBuffer = stackalloc char[96];
        var label = new HudTextBuilder(pageBuffer);
        label.Append(HudText.Get("Alert.Page")); label.Append(" "); label.Append(page + 1); label.Append(" / "); label.Append(pages);
        if (pages > 1) { label.Append("   "); label.Append(HudText.Get("Alert.PageHint")); }
        var footer = new HudRect(bounds.X + padding, bounds.Bottom - padding - heightPerLine, textWidth, heightPerLine);
        if (!_text.AddCentered(label.Written, footer, size, MutedTextColor, width, height))
            EmitText(label.Written, footer.X, footer.Y, MutedTextColor, width, height);
    }

    private void EmitNotificationAction(string label, in HudRect bounds, float fontSize, int width, int height, float visibility)
    {
        if (!_skin.Panel(bounds, "control.button_compact", visibility)) EmitQuad(bounds.X, bounds.Y, bounds.Width, bounds.Height,
            GameplayHudVisualStyle.PanelRaised with { W = visibility }, width, height);
        if (!_text.AddCentered(label, bounds, fontSize, TextColor with { W = visibility }, width, height))
        {
            int count = Math.Min(label.Length, Math.Max(0, (int)(bounds.Width / (GlyphAdvance * _scale))));
            EmitText(label.AsSpan(0, count), bounds.X, bounds.Y, TextColor with { W = visibility }, width, height);
        }
    }

    internal static string CommandLabel(
        PlayerCommandFeedbackKind kind) =>
        kind switch
        {
            PlayerCommandFeedbackKind.Movement =>
                "MOVE",
            PlayerCommandFeedbackKind.QueuedOrders =>
                "ORDER QUEUE",
            PlayerCommandFeedbackKind.Construction =>
                "BUILD",
            PlayerCommandFeedbackKind.Production =>
                "PROCESS",
            PlayerCommandFeedbackKind.UnitProduction =>
                "UNITS",
            PlayerCommandFeedbackKind.Logistics =>
                "LOGISTICS",
            PlayerCommandFeedbackKind.Supply =>
                "SUPPLY",
            PlayerCommandFeedbackKind.Tactical =>
                "TACTICAL",
            PlayerCommandFeedbackKind.Artillery =>
                "ARTILLERY",
            PlayerCommandFeedbackKind.Surrender =>
                "SURRENDER",
            _ =>
                "COMMAND"
        };

    internal static string ResolveFailureLabel(
        in PlayerCommandFeedback feedback)
    {
        if (feedback.PlacementFailure !=
            BuildingPlacementFailureReason.None)
        {
            return PlayerActionDockHudModel.ResolvePlacementFailureLabel(feedback.PlacementFailure);
        }

        if (feedback.BuildRejection !=
            BuildCommandRejectionReason.None)
        {
            return feedback.BuildRejection switch
            {
                BuildCommandRejectionReason.UnknownBuilding =>
                    "UNKNOWN BUILDING",
                BuildCommandRejectionReason.InvalidSourceInventory =>
                    "INVALID SOURCE",
                BuildCommandRejectionReason.SourceInventoryOwnershipMismatch =>
                    "SOURCE OWNER",
                BuildCommandRejectionReason.InsufficientResources =>
                    "NO MATERIALS",
                BuildCommandRejectionReason.PlacementInvalid =>
                    "PLACEMENT",
                _ =>
                    "BUILD REJECTED"
            };
        }

        if (feedback.ActionFailure !=
            PlayerLogisticsActionFailureReason.None)
        {
            return feedback.ActionFailure switch
            {
                PlayerLogisticsActionFailureReason.InvalidTarget =>
                    "INVALID TARGET",
                PlayerLogisticsActionFailureReason.ForeignOwnership =>
                    "FOREIGN TARGET",
                PlayerLogisticsActionFailureReason.UnsupportedTarget =>
                    "UNSUPPORTED",
                PlayerLogisticsActionFailureReason.MissingPolicy =>
                    "NO POLICY",
                PlayerLogisticsActionFailureReason.InvalidThresholds =>
                    "THRESHOLDS",
                PlayerLogisticsActionFailureReason.ResupplyUnavailable =>
                    "NO RESUPPLY",
                _ =>
                    "ACTION REJECTED"
            };
        }

        if (feedback.TacticalFailure !=
            PlayerTacticalActionFailureReason.None)
        {
            return feedback.TacticalFailure switch
            {
                PlayerTacticalActionFailureReason.NoEligibleUnits =>
                    "NO UNITS",
                PlayerTacticalActionFailureReason.TargetUnavailable =>
                    "NO TARGET",
                PlayerTacticalActionFailureReason.TargetNotIdentified =>
                    "TARGET UNKNOWN",
                PlayerTacticalActionFailureReason.FriendlyTarget =>
                    "FRIENDLY TARGET",
                PlayerTacticalActionFailureReason.TargetNotTargetable =>
                    "NOT TARGETABLE",
                PlayerTacticalActionFailureReason.UnsupportedTargetClass =>
                    "NO WEAPON",
                PlayerTacticalActionFailureReason.NoEligibleArtillery =>
                    "NO ARTILLERY",
                PlayerTacticalActionFailureReason.ArtilleryTargetUnavailable =>
                    "NO ARTY TARGET",
                PlayerTacticalActionFailureReason.ArtilleryOutOfRange =>
                    "OUT OF RANGE",
                PlayerTacticalActionFailureReason.NoRecoveryProvider =>
                    "NO RECOVERY",
                PlayerTacticalActionFailureReason.NoSuppressiveWeapon =>
                    "NO SUPPRESSIVE WEAPON",
                PlayerTacticalActionFailureReason.NoSmoke =>
                    "NO SMOKE CHARGES",
                _ =>
                    "TACTICAL REJECTED"
            };
        }

        return "";
    }

    internal static void AppendQuantity(
        ref HudTextBuilder builder,
        double value)
    {
        if (!double.IsFinite(value)) { builder.Append("N/A"); return; }
        Span<char> amount = stackalloc char[16];
        builder.Append(amount[..ReadoutFormat.ShortAmount(amount, Math.Max(0.0, value))]);
    }

    private void EmitText(
        ReadOnlySpan<char> text,
        float x,
        float y,
        Vector4 color,
        int width,
        int height)
    {
        if (_text.Add(text, x, y, UiTypography.Style(UiTextRole.Telemetry).Size * _scale, color, width, height)) return;

        for (int index = 0;
             index < text.Length;
             index++)
        {
            EmitGlyph(
                char.ToUpperInvariant(
                    text[index]),
                x +
                    index *
                    GlyphAdvance *
                    _scale,
                y,
                color,
                width,
                height);
        }
    }

    private void EmitGlyph(
        char character,
        float x,
        float y,
        Vector4 color,
        int width,
        int height)
    {
        string pattern =
            GlyphPattern(
                character);

        if (pattern.Length == 0)
        {
            return;
        }

        for (int row = 0;
             row < 7;
             row++)
        {
            for (int column = 0;
                 column < 5;
                 column++)
            {
                if (pattern[
                        row * 5 +
                        column] !=
                    '1')
                {
                    continue;
                }

                EmitQuad(
                    x +
                    column *
                        GlyphPixelSize *
                        _scale,
                    y +
                    row *
                        GlyphPixelSize *
                        _scale,
                    GlyphPixelSize *
                        _scale,
                    GlyphPixelSize *
                        _scale,
                    color,
                    width,
                    height);
            }
        }
    }

    private void EmitIcon(
        RtsUiIcon icon,
        float x,
        float y,
        float size,
        int width,
        int height,
        float visibility = 1)
    {
        if (_skin.Icon(icon, x, y, size, new Vector4(1, 1, 1, visibility))) return;
        RtsUiIconDefinition definition =
            RtsUiIconCatalog.Get(
                icon);
        string pattern =
            IconPattern(
                definition.Glyph);
        Vector4 color =
            ResolveColor(
                icon);
        color.W *= visibility;
        float pixel =
            MathF.Max(
                1.0f,
                size /
                5.0f);

        for (int row = 0;
             row < 5;
             row++)
        {
            for (int column = 0;
                 column < 5;
                 column++)
            {
                if (pattern[
                        row * 5 +
                        column] !=
                    '1')
                {
                    continue;
                }

                EmitQuad(
                    x +
                    column *
                        pixel,
                    y +
                    row *
                        pixel,
                    pixel,
                    pixel,
                    color,
                    width,
                    height);
            }
        }
    }

    private Vector4 ResolveColor(
        RtsUiIcon icon)
    {
        RtsUiIconDefinition definition =
            RtsUiIconCatalog.Get(
                icon);

        return _runtimePalette is not null &&
               _runtimePalette.TryResolve(
                   definition.AssetId,
                   out Vector4 runtimeColor)
            ? runtimeColor
            : definition.FallbackTint;
    }

    private void EmitQuad(
        float x,
        float y,
        float quadWidth,
        float quadHeight,
        Vector4 color,
        int width,
        int height)
    {
        if (_vertexCount >
                MaxVertices -
                6 ||
            width <= 0 ||
            height <= 0 ||
            quadWidth <= 0.0f ||
            quadHeight <= 0.0f)
        {
            return;
        }

        float left =
            x /
            width *
            2.0f -
            1.0f;
        float right =
            (x + quadWidth) /
            width *
            2.0f -
            1.0f;
        float top =
            1.0f -
            y /
            height *
            2.0f;
        float bottom =
            1.0f -
            (y + quadHeight) /
            height *
            2.0f;

        Vector2 topLeft =
            new(
                left,
                top);
        Vector2 topRight =
            new(
                right,
                top);
        Vector2 bottomLeft =
            new(
                left,
                bottom);
        Vector2 bottomRight =
            new(
                right,
                bottom);

        _vertices[_vertexCount++] =
            new OverlayVertex(
                topLeft,
                color);
        _vertices[_vertexCount++] =
            new OverlayVertex(
                bottomRight,
                color);
        _vertices[_vertexCount++] =
            new OverlayVertex(
                topRight,
                color);
        _vertices[_vertexCount++] =
            new OverlayVertex(
                topLeft,
                color);
        _vertices[_vertexCount++] =
            new OverlayVertex(
                bottomLeft,
                color);
        _vertices[_vertexCount++] =
            new OverlayVertex(
                bottomRight,
                color);
    }

    private IGraphicsBuffer GetFrameVertexBuffer(
        int frameIndex)
    {
        if (_vertexBuffers.TryGetValue(
                frameIndex,
                out IGraphicsBuffer? buffer))
        {
            return buffer;
        }

        buffer =
            _graphics.CreateBuffer(
                new GraphicsBufferDescription(
                    checked(
                        (ulong)_vertices.Length *
                        VertexStride),
                    GraphicsBufferMemory.Upload));
        _vertexBuffers.Add(
            frameIndex,
            buffer);
        return buffer;
    }

    private static string IconPattern(
        RtsUiGlyph glyph) =>
        glyph switch
        {
            RtsUiGlyph.Ore =>
                "01110" + "11111" + "11111" + "01110" + "00100",
            RtsUiGlyph.Drop =>
                "00100" + "01110" + "01110" + "11111" + "01110",
            RtsUiGlyph.Crystal =>
                "00100" + "01110" + "11111" + "01110" + "00100",
            RtsUiGlyph.Ingot =>
                "00000" + "11111" + "10001" + "11111" + "00000",
            RtsUiGlyph.Circuit =>
                "10101" + "01110" + "11111" + "01110" + "10101",
            RtsUiGlyph.Ammunition =>
                "10101" + "10101" + "10101" + "11111" + "01110",
            RtsUiGlyph.Power =>
                "00110" + "01100" + "11110" + "00110" + "01100",
            RtsUiGlyph.Alert or
            RtsUiGlyph.Critical =>
                "00100" + "00100" + "00100" + "00000" + "00100",
            _ =>
                "00100" + "01110" + "11111" + "01110" + "00100"
        };

    private static string GlyphPattern(
        char value) =>
        value switch
        {
            'A' => "01110100011000111111100011000110001",
            'B' => "11110100011000111110100011000111110",
            'C' => "01111100001000010000100001000001111",
            'D' => "11110100011000110001100011000111110",
            'E' => "11111100001000011110100001000011111",
            'F' => "11111100001000011110100001000010000",
            'G' => "01111100001000010111100011000101111",
            'H' => "10001100011000111111100011000110001",
            'I' => "11111001000010000100001000010011111",
            'J' => "00111000100001000010100101001001100",
            'K' => "10001100101010011000101001001010001",
            'L' => "10000100001000010000100001000011111",
            'M' => "10001110111010110101100011000110001",
            'N' => "10001110011010110011100011000110001",
            'O' => "01110100011000110001100011000101110",
            'P' => "11110100011000111110100001000010000",
            'Q' => "01110100011000110001101011001001101",
            'R' => "11110100011000111110101001001010001",
            'S' => "01111100001000001110000010000111110",
            'T' => "11111001000010000100001000010000100",
            'U' => "10001100011000110001100011000101110",
            'V' => "10001100011000110001100010101000100",
            'W' => "10001100011000110101101011101110001",
            'X' => "10001100010101000100010101000110001",
            'Y' => "10001100010101000100001000010000100",
            'Z' => "11111000010001000100010001000011111",
            '0' => "01110100011001110101110011000101110",
            '1' => "00100011000010000100001000010001110",
            '2' => "01110100010000100010001000100011111",
            '3' => "11110000010000101110000010000111110",
            '4' => "00010001100101010010111110001000010",
            '5' => "11111100001000011110000010000111110",
            '6' => "01110100001000011110100011000101110",
            '7' => "11111000010001000100010000100001000",
            '8' => "01110100011000101110100011000101110",
            '9' => "01110100011000101111000010000101110",
            '.' => "00000000000000000000000000011000110",
            '/' => "00001000100010001000100001000000000",
            '-' or '—' => "00000000000000011111000000000000000",
            '>' => "10000010000010000010001000100010000",
            '+' => "00000001000010011111001000010000000",
            ' ' => "",
            _ => "11111000010001000100000000010000100"
        };

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct OverlayVertex(
        Vector2 Position,
        Vector4 Color);

    internal ref struct HudTextBuilder
    {
        private Span<char> _buffer;
        private int _length;

        public HudTextBuilder(
            Span<char> buffer)
        {
            _buffer = buffer;
            _length = 0;
        }

        public readonly ReadOnlySpan<char> Written =>
            _buffer[.._length];

        public void Append(
            string value)
        {
            if (value.AsSpan().TryCopyTo(
                    _buffer[_length..]))
            {
                _length +=
                    value.Length;
            }
        }

        // Long authorized alert labels must remain representable as bounded
        // summaries instead of silently disappearing when the buffer fills.
        public void Append(scoped ReadOnlySpan<char> value)
        {
            int count = Math.Min(value.Length, _buffer.Length - _length);
            if (count <= 0) return;
            value[..count].CopyTo(_buffer[_length..]);
            _length += count;
            if (count < value.Length) _buffer[_length - 1] = '…';
        }

        public void Append(
            int value)
        {
            if (value.TryFormat(
                    _buffer[_length..],
                    out int written,
                    provider:
                        CultureInfo.InvariantCulture))
            {
                _length +=
                    written;
            }
        }

        public void Append(
            double value,
            string format)
        {
            if (value.TryFormat(
                    _buffer[_length..],
                    out int written,
                    format,
                    CultureInfo.InvariantCulture))
            {
                _length +=
                    written;
            }
        }
    }


}

