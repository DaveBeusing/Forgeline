using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>
/// One marker above a squad, or above several squads that stand on the same spot of the screen. A <paramref name="Small"/>
/// one is only a dot: it marks an enemy whose own sign would cover that of a neighbor.
/// </summary>
internal readonly record struct InfantryMarker(RtsUiIcon Icon, Vector2 Screen, bool Enemy, bool Selected, bool Small = false,
    bool Air = false)
{
    internal int Count { get; init; }
    /// <summary>Lowest strength of the own units, or <see cref="OverviewSymbol.Unknown"/>.</summary>
    internal float Health { get; init; } = OverviewSymbol.Unknown;
}

/// <summary>
/// Marks infantry at tactical distances, and every enemy unit up to the overview. A soldier is only a few
/// pixels high there, so light and color of the model alone cannot separate a squad from the ground. Both
/// sides drive the same vehicles, so without a mark an enemy vehicle looks like an own one. Own vehicles
/// have none: unmarked means own. Military symbols mark every unit, because their frame alone shows the side.
/// </summary>
internal sealed class InfantryMarkers
{
    internal const int MaximumMarkers = 256;
    internal const float SizePixels = 16, MilitarySizePixels = 24, SmallSizePixels = 6;
    internal const float FadeStartMeters = 90, FadeEndMeters = 160;
    private readonly InfantryMarker[] _markers = new InfantryMarker[MaximumMarkers];
    private readonly int[] _votes = new int[MaximumMarkers];
    internal ReadOnlySpan<InfantryMarker> Markers => _markers.AsSpan(0, Count);
    internal int Count { get; private set; }

    /// <summary>
    /// Opacity: own soldiers up close speak for themselves, enemies stay marked, and overview symbols take over
    /// far away.
    /// </summary>
    internal static float Strength(RtsCamera camera, bool enemy) =>
        (enemy ? 1 : Math.Clamp((camera.Distance - FadeStartMeters) / (FadeEndMeters - FadeStartMeters), 0, 1)) *
        (1 - RtsOverviewDetail.SymbolStrength(camera));

    /// <summary>Uses only the player's own snapshot, so hidden enemies have no marker.</summary>
    internal void Update(PresentationSnapshot snapshot, RtsCamera camera, PlayerId player, HashSet<EntityId> selected,
        UnitHighlightMode mode, HudRect clip, float scale, int width, int height, bool military = false)
    {
        Count = 0;
        if (!player.IsSpecified || mode == UnitHighlightMode.Off || Strength(camera, enemy: true) <= 0) return;
        bool showOwn = Strength(camera, enemy: false) > 0;
        float size = (military ? MilitarySizePixels : SizePixels) * scale, half = size * .5f, spacing = size * .7f;
        var strengths = snapshot.CombatGroups is { } own && own.SessionId == snapshot.SessionId && own.Tick == snapshot.Tick ? own : null;
        RenderInstanceList instances = snapshot.Instances;
        for (int i = 0; i < instances.Length && Count < MaximumMarkers; i++)
        {
            ref readonly InstanceCore instance = ref instances.Core(i);
            UnitId unit = instance.Features.Unit.Unit;
            if (!instance.UnitFeature.IsSpecified || instance.UnitFeature.IsWreck || instance.Motion?.IsDying == true || !instance.Selectable.Owner.IsSpecified ||
                (instance.Visibility & RenderVisibilityMask.World) == 0) continue;
            bool enemy = instance.Selectable.Owner != player;
            if (!enemy && (!showOwn || !military && unit != UnitIds.RifleSquad && unit != UnitIds.CombatEngineer)) continue;
            bool marked = selected.Contains(instance.Entity);
            if (!marked && mode == UnitHighlightMode.SelectedOnly) continue;
            float top = PresentationBounds.ResolveLocalHalfExtents(instances[i]).Y;
            ScreenProjection anchor = camera.WorldToScreen(instance.Transform.Position + Vector3.UnitY * top, width, height);
            if (!anchor.IsVisible) continue;
            Vector2 screen = anchor.Position - new Vector2(0, half + 6 * scale);
            if (screen.X - half < clip.X || screen.X + half > clip.Right || screen.Y - half < clip.Y || screen.Y + half > clip.Bottom) continue;
            RtsUiIcon type = MapSymbolCatalog.Unit(unit);
            float health = !enemy && strengths is not null && strengths.TryGet(instance.Entity, out var member) && member.HasHealth
                ? (float)member.HealthFraction : OverviewSymbol.Unknown;
            int covered = Covering(screen, enemy, instance.UnitFeature.IsAirborne, spacing);
            if (covered >= 0)
            {
                ref InfantryMarker group = ref _markers[covered];
                group = group with { Selected = group.Selected | marked, Count = group.Count + 1, Health = MathF.Min(group.Health, health) };
                // The most frequent type names the group.
                if (group.Icon == type) _votes[covered]++;
                else if (--_votes[covered] < 0) { group = group with { Icon = type }; _votes[covered] = 1; }
                // Without any mark this enemy would look like an own vehicle.
                Vector2 dot = anchor.Position - new Vector2(0, (SmallSizePixels * .5f + 2) * scale);
                if (enemy && !CoveredByDot(dot, SmallSizePixels * scale * .7f))
                    _markers[Count++] = new(default, dot, true, marked, Small: true);
                continue;
            }
            _votes[Count] = 1;
            _markers[Count++] = new(type, screen, enemy, marked, Air: instance.UnitFeature.IsAirborne) { Count = 1, Health = health };
        }
    }

    private int Covering(Vector2 screen, bool enemy, bool air, float spacing)
    {
        for (int i = 0; i < Count; i++)
        {
            Vector2 offset = Vector2.Abs(_markers[i].Screen - screen);
            if (!_markers[i].Small && _markers[i].Enemy == enemy && _markers[i].Air == air && offset.X < spacing && offset.Y < spacing) return i;
        }
        return -1;
    }

    private bool CoveredByDot(Vector2 screen, float spacing)
    {
        for (int i = 0; i < Count; i++)
            if (_markers[i].Small && Vector2.Distance(_markers[i].Screen, screen) < spacing) return true;
        return false;
    }
}
