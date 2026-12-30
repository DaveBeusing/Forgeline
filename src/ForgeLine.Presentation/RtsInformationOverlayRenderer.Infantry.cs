using System.Numerics;
using ForgeLine.Core;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private readonly InfantryMarkers _infantryMarkers = new();
    private readonly HashSet<EntityId> _infantrySelection = [];
    internal int LastInfantryMarkers { get; private set; }

    private void EmitInfantryMarkers(RtsCamera camera, PresentationSnapshot snapshot, in RtsInformationLayerView view,
        in GameplayHudLayout layout, int width, int height)
    {
        LastInfantryMarkers = 0;
        float ownStrength = InfantryMarkers.Strength(camera, enemy: false), enemyStrength = InfantryMarkers.Strength(camera, enemy: true);
        if (enemyStrength <= 0 || snapshot.PlayerExperience is not { IsMatchComplete: false } experience ||
            experience.Tick != snapshot.Tick) return;
        _infantrySelection.Clear();
        if (view.SelectedEntities is { } selected)
            foreach (EntityId entity in selected) _infantrySelection.Add(entity);
        float scale = layout.Scale;
        var clip = new HudRect(0, layout.TopStatusBar.Bottom, width, MathF.Max(0, height - layout.TopStatusBar.Bottom));
        bool military = Military;
        _infantryMarkers.Update(snapshot, camera, experience.Player, _infantrySelection, _displaySettings.UnitHighlights,
            clip, scale, width, height, military);
        HudRect minimap = view.MinimapEnabled ? layout.Minimap : default;
        float size = (military ? InfantryMarkers.MilitarySizePixels : InfantryMarkers.SizePixels) * scale, line = MathF.Max(1, 2 * scale), icon = size * .72f;
        _skin.IconClip(clip);
        _text.Clip = clip;
        foreach (ref readonly InfantryMarker marker in _infantryMarkers.Markers)
        {
            if (marker.Small) continue;
            float x = marker.Screen.X - size * .5f, y = marker.Screen.Y - size * .5f;
            if (minimap.Intersects(new(x, y, size, size))) continue;
            LastInfantryMarkers++;
            float strength = marker.Enemy ? enemyStrength : ownStrength;
            if (military)
            {
                EmitMapSymbol(x, y, size, marker.Enemy ? MapSide.Enemy : MapSide.Own, marker.Icon, marker.Air, false, marker.Selected, false,
                    marker.Count, marker.Health, scale, strength, width, height);
                continue;
            }
            Vector4 frame = marker.Selected ? RtsSelectionVisualStyle.Selected :
                _displaySettings.TeamColor(marker.Enemy, marker.Enemy ? UnitHighlights.Enemy : UnitHighlights.Friendly);
            frame.W *= strength;
            EmitQuad(x, y, size, size, new(.025f, .03f, .04f, (_displaySettings.HighContrast ? 1 : .72f) * strength), width, height);
            // The same rule as for overview symbols: enemies have a full frame, own squads an underline.
            EmitQuad(x, y + size - line, size, line, frame, width, height);
            if (marker.Enemy)
            {
                EmitQuad(x, y, size, line, frame, width, height);
                EmitQuad(x, y + line, line, size - 2 * line, frame, width, height);
                EmitQuad(x + size - line, y + line, line, size - 2 * line, frame, width, height);
            }
            if (marker.Air) EmitAirMark(new(marker.Screen.X, y - 2 * line), size, line, frame, width, height);
            EmitIcon(marker.Icon, x + (size - icon) * .5f, y + scale, icon, width, height, strength);
        }
        foreach (ref readonly InfantryMarker marker in _infantryMarkers.Markers)
        {
            float x = marker.Screen.X - size * .5f, y = marker.Screen.Y - size * .5f;
            if (military && !marker.Small && !minimap.Intersects(new(x, y, size, size)))
                EmitSymbolCount(marker.Count, x, y, size, scale, marker.Enemy ? enemyStrength : ownStrength, width, height);
        }
        // Dots come last, so that no larger sign hides them.
        float dot = InfantryMarkers.SmallSizePixels * scale;
        foreach (ref readonly InfantryMarker marker in _infantryMarkers.Markers)
        {
            if (!marker.Small) continue;
            float x = marker.Screen.X - dot * .5f, y = marker.Screen.Y - dot * .5f;
            if (minimap.Intersects(new(x, y, dot, dot))) continue;
            LastInfantryMarkers++;
            Vector4 fill = marker.Selected ? RtsSelectionVisualStyle.Selected : _displaySettings.TeamColor(true, UnitHighlights.Enemy);
            fill.W *= enemyStrength;
            EmitQuad(x, y, dot, dot, new(.025f, .03f, .04f, enemyStrength), width, height);
            EmitQuad(x + scale, y + scale, dot - 2 * scale, dot - 2 * scale, fill, width, height);
        }
        _text.Clip = null;
        _skin.IconClip(new(0, 0, width, height));
    }
}
