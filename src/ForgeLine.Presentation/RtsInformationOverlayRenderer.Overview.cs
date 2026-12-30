using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private const int MaximumCountLabel = 999;
    private readonly OverviewSymbols _overviewSymbols = new();
    private readonly HashSet<EntityId> _overviewSelection = [];
    private readonly string?[] _countLabels = new string?[MaximumCountLabel + 1];
    internal int LastOverviewSymbols { get; private set; }

    private void EmitOverviewSymbols(RtsCamera camera, PresentationSnapshot snapshot, in RtsInformationLayerView view,
        in GameplayHudLayout layout, int width, int height)
    {
        float strength = RtsOverviewDetail.SymbolStrength(camera);
        if (strength <= 0 || snapshot.PlayerExperience is not { IsMatchComplete: false } experience ||
            experience.Tick != snapshot.Tick) return;
        float scale = layout.Scale;
        _overviewSymbols.Update(snapshot, camera, experience.Player, width, height, scale);
        _overviewSelection.Clear();
        if (view.SelectedEntities is { } selected)
            foreach (EntityId entity in selected) _overviewSelection.Add(entity);

        var clip = new HudRect(0, layout.TopStatusBar.Bottom, width, MathF.Max(0, height - layout.TopStatusBar.Bottom));
        HudRect minimap = view.MinimapEnabled ? layout.Minimap : default;
        int hovered = view.HasPointer && !view.IsDragSelecting && clip.Contains(view.PointerPosition) && RtsOverviewDetail.ShowsSymbols(camera)
            ? _overviewSymbols.Pick(view.PointerPosition) : -1;
        _skin.IconClip(clip);
        _text.Clip = clip;
        EmitSymbols(_overviewSymbols, snapshot, clip, minimap, hovered, camera.Distance <= SymbolDetailMeters, strength, scale, width, height);
        _text.Clip = null;
        _skin.IconClip(new(0, 0, width, height));
    }

    private void EmitSymbols(OverviewSymbols groups, PresentationSnapshot snapshot, in HudRect clip, in HudRect minimap, int hovered, bool details, float strength,
        float scale, int width, int height)
    {
        float size = OverviewSymbols.SizePixels * scale, half = size * .5f, line = MathF.Max(1, 2 * scale);
        bool military = Military;
        ReadOnlySpan<OverviewSymbol> symbols = groups.Symbols;
        for (int i = 0; i < symbols.Length; i++)
        {
            ref readonly OverviewSymbol symbol = ref symbols[i];
            float x = symbol.Screen.X - half, y = symbol.Screen.Y - half;
            if (!symbol.OnScreen || y < clip.Y || y + size > clip.Bottom || x + size < clip.X || x > clip.Right ||
                minimap.Intersects(new(x, y, size, size))) continue;
            LastOverviewSymbols++;
            float opacity = symbol.Current ? strength : strength * .6f;
            Vector4 team = _displaySettings.TeamColor(symbol.Enemy, symbol.Enemy ? UnitHighlights.Enemy : UnitHighlights.Friendly);
            Vector4 frame = groups.ContainsAny(i, _overviewSelection) ? RtsSelectionVisualStyle.Selected :
                i == hovered ? (symbol.Enemy ? RtsSelectionVisualStyle.ForeignHover : RtsSelectionVisualStyle.Hovered) : team;
            frame.W *= opacity; team.W *= opacity;
            if (military)
            {
                EmitMilitarySymbol(symbol, x, y, size, scale, frame == RtsSelectionVisualStyle.Selected with { W = RtsSelectionVisualStyle.Selected.W * opacity },
                    i == hovered, details, strength, width, height);
                continue;
            }

            EmitQuad(x, y, size, size, new(.025f, .03f, .04f, (_displaySettings.HighContrast ? 1 : .82f) * opacity), width, height);
            // Enemies have a full frame and own symbols an underline, so the side does not depend on color.
            EmitQuad(x, y + size - line, size, line, frame, width, height);
            if (symbol.Enemy || i == hovered || frame != team)
            {
                EmitQuad(x, y, size, line, frame, width, height);
                EmitQuad(x, y + line, line, size - 2 * line, frame, width, height);
                EmitQuad(x + size - line, y + line, line, size - 2 * line, frame, width, height);
            }

            if (symbol.IsAir) EmitAirMark(new(symbol.Screen.X, y - 2 * line), size, line, frame, width, height);

            float icon = size * .64f;
            EmitIcon(symbol.Icon, x + (size - icon) * .5f, y + 3 * scale, icon, width, height, opacity);
            if (symbol.Health < 1)
            {
                Vector4 health = symbol.Health <= .25f ? ForgeLineUiPalette.Critical :
                    symbol.Health <= .5f ? ForgeLineUiPalette.Warning : RtsSelectionVisualStyle.Selected;
                health.W *= opacity;
                EmitQuad(x + line, y + size - 3 * line, (size - 2 * line) * MathF.Max(0, symbol.Health), line, health, width, height);
            }

            if (symbol.Supply != BattlefieldSupplyStatus.Supplied && symbol.Kind is OverviewSymbolKind.Unit or OverviewSymbolKind.Convoy or OverviewSymbolKind.AirUnit)
                EmitIcon(RtsUiIconCatalog.ResolveSupply(symbol.Supply), x - 4 * scale, y - 4 * scale, 11 * scale, width, height, opacity);
            if (symbol.Count > 1)
                _text.AddCentered(CountLabel(symbol.Count), new(x + size - 10 * scale, y - 5 * scale, 20 * scale, 13 * scale),
                    11 * scale, new(1, 1, 1, opacity), width, height);
        }

        for (int i = 0; military && i < symbols.Length; i++)
        {
            ref readonly OverviewSymbol symbol = ref symbols[i];
            float x = symbol.Screen.X - half, y = symbol.Screen.Y - half;
            if (symbol.OnScreen && y >= clip.Y && y + size <= clip.Bottom && !minimap.Intersects(new(x, y, size, size)))
                EmitMilitaryText(symbol, x, y, size, scale, i == hovered, snapshot, strength, width, height);
        }
    }

    /// <summary>A roof above a symbol. Only what flies has it, so air and ground differ by shape and not by color.</summary>
    private void EmitAirMark(Vector2 foot, float size, float line, Vector4 color, int width, int height)
    {
        Vector2 top = foot - new Vector2(0, size * .22f), side = new(size * .5f, 0);
        EmitPixelLine(foot - side, top, line, color, width, height);
        EmitPixelLine(top, foot + side, line, color, width, height);
    }

    private string CountLabel(int count) => count > MaximumCountLabel ? "999+" :
        _countLabels[count] ??= count.ToString(CultureInfo.InvariantCulture);
}
