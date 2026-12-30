using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Noninteractive, world-anchored order caption, independent of rings and hover.</summary>
internal sealed class SelectedUnitOrderStatusSurface : IGameplayHudSurface
{
    private readonly UiTextBatch _text;
    public void ConfigureDisplay(TacticalDisplaySettings settings) => _text.HighContrast = settings.HighContrast;
    private bool _disposed;
    private string _source = "", _summary = "";
    /// <summary>The longest reason of a large group fits in one line.</summary>
    internal const float ReasonWidth = 560;

    public SelectedUnitOrderStatusSurface(IGraphicsDevice graphics)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _text = new UiTextBatch(graphics);
    }

    public GameplayHudRegion Regions => GameplayHudRegion.GlobalOverlay;
    public int LastRenderedVertexCount { get; private set; }
    public UiTextDiagnostics TextDiagnostics => _text.Diagnostics;

    public void Render(in GameplayHudRenderContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LastRenderedVertexCount = 0;
        _text.Begin();
        if (context.PreAlphaUx.Mode != PreAlphaUxMode.None ||
            context.Graphics.Width <= 0 || context.Graphics.Height <= 0 ||
            !context.Snapshot.SessionId.IsSpecified ||
            context.Snapshot.PlayerExperience is not { IsMatchComplete: false } experience ||
            experience.Tick != context.Snapshot.Tick ||
            context.Snapshot.SelectedOrders is not { } orders ||
            orders.Tick != context.Snapshot.Tick ||
            !orders.MatchesSelection(context.Snapshot.SessionId, context.InformationLayer.SelectedEntities) ||
            orders.Orders.Length == 0 || string.IsNullOrWhiteSpace(orders.Summary))
            return;

        float scale = context.Layout.Scale;
        float width = MathF.Min(420 * scale, MathF.Max(40, context.Layout.SafeArea.Width));
        var primary = orders.Orders[0];
        var anchor = context.Camera.WorldToScreen(
            primary.Origin + Vector3.UnitY * 5.0f,
            context.Graphics.Width, context.Graphics.Height);
        float x = anchor.IsVisible
            ? anchor.Position.X - width * 0.5f
            : context.Layout.SafeArea.X + 12 * scale;
        float y = anchor.IsVisible
            ? anchor.Position.Y - 24 * scale
            : context.Layout.TopStatusBar.Bottom + 12 * scale;
        x = Math.Clamp(x, context.Layout.SafeArea.X,
            MathF.Max(context.Layout.SafeArea.X, context.Layout.SafeArea.Right - width));
        y = Math.Clamp(y, context.Layout.TopStatusBar.Bottom + 4 * scale,
            MathF.Max(context.Layout.TopStatusBar.Bottom + 4 * scale,
                context.Layout.SafeArea.Bottom - 40 * scale));

        // The read model joins the order and its state with a dash.
        if (_source != orders.Summary) { _source = orders.Summary; _summary = HudText.Say(_source.Replace(" — ", " / ", StringComparison.Ordinal)); }
        string summary = _summary;
        const float textSize = 13;
        float size = textSize * Math.Clamp(scale, 0.7f, 2.0f);
        _text.Add(summary, x + scale, y + scale, size,
            new Vector4(0, 0, 0, 0.82f),
            context.Graphics.Width, context.Graphics.Height, width, bold: true);
        _text.Add(summary, x, y, size,
            RtsSelectionVisualStyle.Selected with { W = 0.93f },
            context.Graphics.Width, context.Graphics.Height, width, bold: true);
        string obstacle = context.Snapshot.FireStatus is { } fire && fire.Tick == context.Snapshot.Tick ? fire.Summary : "";
        if (obstacle.Length > 0)
        {
            float below = y + size * 1.3f, room = MathF.Min(ReasonWidth * scale, MathF.Max(40, context.Layout.SafeArea.Width));
            float left = Math.Clamp(x, context.Layout.SafeArea.X, MathF.Max(context.Layout.SafeArea.X,
                context.Layout.SafeArea.Right - MathF.Min(room, UiFontMetrics.Default.Measure(obstacle, size) * 1.1f)));
            _text.Add(obstacle, left + scale, below + scale, size, new Vector4(0, 0, 0, 0.82f),
                context.Graphics.Width, context.Graphics.Height, room, bold: true);
            _text.Add(obstacle, left, below, size, GameplayHudVisualStyle.Warning,
                context.Graphics.Width, context.Graphics.Height, room, bold: true);
        }
        _text.Render(context.Graphics);
        LastRenderedVertexCount = _text.VertexCount;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _text.Dispose();
        _disposed = true;
    }
}
