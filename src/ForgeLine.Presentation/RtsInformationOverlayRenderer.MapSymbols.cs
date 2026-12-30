using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    /// <summary>Below this distance overview symbols also show readiness, ammunition and orders.</summary>
    internal const float SymbolDetailMeters = 2600;
    private const float LowAmmunition = .35f;
    private (MapSide Side, RtsUiIcon Type) _symbolLabelKey;
    private string _symbolLabel = string.Empty;

    private bool Military => _skin.MapSymbolsReady && _displaySettings.MapSymbols != MapSymbolMode.Pictures;

    private void EmitMilitarySymbol(in OverviewSymbol symbol, float x, float y, float size, float scale, bool selected, bool hovered,
        bool details, float opacity, int width, int height)
    {
        EmitMapSymbol(x, y, size, symbol.Side, symbol.Icon, symbol.IsAir, !symbol.Current, selected, hovered, symbol.Count, symbol.Health, scale, opacity, width, height);
        if (details && symbol.Readiness < 1)
            EmitQuad(x + 2 * scale, y + size, (size - 4 * scale) * MathF.Max(0, symbol.Readiness), MathF.Max(1, 1.5f * scale),
                ForgeLineUiPalette.Accent with { W = opacity }, width, height);
        float mark = 12 * scale;
        if (symbol.Kind is OverviewSymbolKind.Unit or OverviewSymbolKind.Convoy or OverviewSymbolKind.AirUnit)
        {
            if (details && symbol.Ammunition < LowAmmunition)
                EmitIcon(RtsUiIcon.StatusAmmunition, x - mark, y + 2 * scale, mark, width, height, opacity);
            else if (symbol.Supply != BattlefieldSupplyStatus.Supplied)
                EmitIcon(RtsUiIconCatalog.ResolveSupply(symbol.Supply), x - mark, y + 2 * scale, mark, width, height, opacity);
            if (details && symbol.Order != RtsUiIcon.None)
                EmitIcon(symbol.Order, x - mark, y + 14 * scale, mark, width, height, opacity);
        }
    }

    /// <summary>Numbers, ages and the name under the pointer. They follow all symbols, so that none covers them.</summary>
    private void EmitMilitaryText(in OverviewSymbol symbol, float x, float y, float size, float scale, bool hovered,
        PresentationSnapshot snapshot, float opacity, int width, int height)
    {
        EmitSymbolCount(symbol.Count, x, y, size, scale, opacity, width, height);
        if (!symbol.Current && snapshot.Tick.Value >= symbol.LastSeen.Value)
        {
            var age = TimeSpan.FromTicks((long)(snapshot.Tick.Value - symbol.LastSeen.Value) * snapshot.TickDuration.Ticks);
            Span<char> text = stackalloc char[16];
            if (age.TryFormat(text, out int length, age.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture))
                EmitSymbolText(text[..length], x + size * .5f, y + size + scale, scale, opacity, width, height);
        }

        if (!hovered) return;
        if (_symbolLabelKey != (symbol.Side, symbol.Icon))
        {
            _symbolLabelKey = (symbol.Side, symbol.Icon);
            _symbolLabel = MapSymbolCatalog.IsType(symbol.Icon)
                ? $"{MapSymbolCatalog.Label(symbol.Side)}: {MapSymbolCatalog.Label(symbol.Icon)}" : MapSymbolCatalog.Label(symbol.Side);
        }
        EmitSymbolText(_symbolLabel, x + size * .5f, y + size + (symbol.Current ? 3 : 19) * scale, scale, opacity, width, height);
    }

    private void EmitMapSymbol(float x, float y, float size, MapSide side, RtsUiIcon type, bool air, bool reported, bool selected, bool hovered,
        int count, float health, float scale, float opacity, int width, int height)
    {
        Vector4 color = MapSymbolCatalog.Color(side, _displaySettings) with { W = opacity };
        Vector4 outline = selected ? ForgeLineUiPalette.Accent with { W = opacity } : hovered ? ForgeLineUiPalette.Edge with { W = opacity } : default;
        _skin.Symbol(x, y, size, side, type, color, reported, outline);
        if (_displaySettings.MapSymbols == MapSymbolMode.Both && MapSymbolCatalog.IsType(type))
        {
            float picture = size * .6f;
            EmitQuad(x + size, y + size * .25f, picture, picture, new(.025f, .03f, .04f, .82f * opacity), width, height);
            EmitIcon(MapSymbolCatalog.Picture(type), x + size, y + size * .25f, picture, width, height, opacity);
        }

        // The rectangle and the square leave room above and below, a diamond and a clover do not.
        float top = y + size * (side switch { MapSide.Own => .2f, MapSide.Neutral => .15f, _ => 0 });
        if (air)
        {
            EmitAirMark(new(x + size * .5f, top - scale), size, MathF.Max(1, 2 * scale), color, width, height);
            top -= size * .22f + 2 * scale;
        }
        if (!MapSymbolCatalog.IsStructure(type)) EmitGroupSize(count, x + size * .5f, top - 2 * scale, scale, opacity, width, height);
        if (health >= 1) return;
        float barWidth = size - 2 * scale, barY = y + size * .84f;
        Vector4 strength = health <= .25f ? ForgeLineUiPalette.Critical : health <= .5f ? ForgeLineUiPalette.Warning : ForgeLineUiPalette.Ready;
        EmitQuad(x + scale, barY, barWidth, 4 * scale, new(.025f, .03f, .04f, .9f * opacity), width, height);
        EmitQuad(x + 2 * scale, barY + scale, (barWidth - 2 * scale) * MathF.Max(0, health), 2 * scale, strength with { W = opacity }, width, height);
    }

    private void EmitSymbolCount(int count, float x, float y, float size, float scale, float opacity, int width, int height)
    {
        if (count > 1) EmitSymbolText(CountLabel(count), x + size + 5 * scale, y - 9 * scale, scale, opacity, width, height);
    }

    private void EmitGroupSize(int count, float center, float bottom, float scale, float opacity, int width, int height)
    {
        var (marks, strokes) = MapSymbolCatalog.GroupSize(count);
        if (marks == 0) return;
        float markWidth = (strokes ? 2 : 3) * scale, markHeight = (strokes ? 6 : 3) * scale, step = markWidth + 2 * scale, edge = MathF.Max(1, scale);
        float left = center - (marks * step - 2 * scale) * .5f, top = bottom - markHeight;
        EmitQuad(left - edge, top - edge, marks * step - 2 * scale + 2 * edge, markHeight + 2 * edge, new(.025f, .03f, .04f, .8f * opacity), width, height);
        for (int i = 0; i < marks; i++)
            EmitQuad(left + i * step, top, markWidth, markHeight, ForgeLineUiPalette.Accent with { W = opacity }, width, height);
    }

    private void EmitSymbolText(ReadOnlySpan<char> text, float center, float top, float scale, float opacity, int width, int height)
    {
        float pixels = 14 * scale, textWidth = UiFontMetrics.Default.Measure(text, pixels, true) + 4 * scale;
        _skin.SymbolPlate(new(center - textWidth * .5f, top, textWidth, 15 * scale), new(.025f, .03f, .04f, .85f * opacity));
        _text.AddCentered(text, new(center - textWidth * .5f, top, textWidth, 15 * scale), pixels, ForgeLineUiPalette.TextPrimary with { W = opacity },
            width, height, bold: true);
    }

    /// <summary>Explains the frames in the help panel.</summary>
    private void EmitSymbolLegend(float x, float y, float right, float scale, int width, int height)
    {
        float size = 24 * scale, step = (right - x) / 5;
        for (int i = 0; i < 5; i++, x += step)
        {
            MapSide side = i < 4 ? (MapSide)i : MapSide.Enemy;
            _skin.Symbol(x, y, size, side, RtsUiIcon.SymbolArmor, MapSymbolCatalog.Color(side, _displaySettings), reported: i == 4);
            _text.Add(i < 4 ? MapSymbolCatalog.Label(side) : MapSymbolCatalog.Text("Report"), x + size + 6 * scale, y + 4 * scale, 14 * scale,
                ForgeLineUiPalette.TextPrimary, width, height, step - size - 10 * scale);
        }
    }

    /// <summary>The minimap shows frames only. A sign would not be readable at this size, except for the larger command core.</summary>
    private bool EmitMinimapSymbol(in RtsMinimapSymbol symbol, float x, float y, float scale, int width, int height)
    {
        switch (symbol.Kind)
        {
            case RtsMinimapSymbolKind.Resource:
                return false;
            // The command symbol marks the objective.
            case RtsMinimapSymbolKind.Objective:
                return true;
            // The light edge of the symbol marks a selection, and brackets the active group.
            case RtsMinimapSymbolKind.SelectedGroup:
                return !symbol.IsActiveGroup;
            case RtsMinimapSymbolKind.AttackNotification:
                EmitIcon(symbol.Icon, x + 6 * scale, y - 18 * scale, 14 * scale, width, height);
                return true;
        }

        Vector4 color = MapSymbolCatalog.Color(symbol.Side, _displaySettings);
        if (symbol.IsFieldWork)
        {
            EmitQuad(x - 2 * scale, y - 2 * scale, 4 * scale, 4 * scale, color, width, height);
            return true;
        }

        bool command = symbol.Type == RtsUiIcon.SymbolCommand;
        float size = (command ? 18 : 12) * scale;
        _skin.Symbol(x - size * .5f, y - size * .5f, size, symbol.Side, symbol.Type, color, !symbol.IsCurrent,
            symbol.IsSelected ? ForgeLineUiPalette.Accent : default, sign: command);
        if (symbol.IsAir) EmitAirMark(new(x, y - size * .5f), size, MathF.Max(1, scale), color, width, height);
        return true;
    }
}
