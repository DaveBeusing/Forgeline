using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.WorldSelection;

namespace ForgeLine.Presentation;

/// <summary>What the player points at or has selected. The default value highlights nothing.</summary>
public readonly record struct UnitHighlightView(
    PlayerId Player, EntityId Hovered = default, EntityId[]? Selected = null, EntityId[]? HoveredGroup = null);

/// <summary>
/// Chooses colors for units that are already in the player's snapshot. It adds no entity of its own,
/// so fog of war and contact rules decide what can be highlighted.
/// </summary>
internal sealed class UnitHighlights
{
    // From this many outlined units on, four directions replace eight.
    internal const int DetailedOutlineLimit = 48;
    internal const float SilhouetteDepthTolerance = 1.5f;
    internal const float OutlineDepthTolerance = .5f;
    private const float Diagonal = .70710678f;
    private static readonly Vector2[] Directions =
    [
        new(Diagonal, Diagonal), new(-Diagonal, Diagonal), new(Diagonal, -Diagonal), new(-Diagonal, -Diagonal),
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1)
    ];
    internal static readonly Vector4 Friendly = new(.34f, .82f, .92f, 1), Enemy = new(.95f, .30f, .20f, 1);

    private readonly HashSet<EntityId> _selected = [];
    private readonly HashSet<EntityId> _pointed = [];
    private TacticalDisplaySettings _settings = new();
    private PlayerId _player;
    private float _pixelScale = 1;

    internal uint Player => (uint)_player.Value;

    public bool Active => _player.IsSpecified && _settings.UnitHighlights != UnitHighlightMode.Off;

    public ReadOnlySpan<Vector2> OutlineDirections =>
        Directions.AsSpan(0, _selected.Count + _pointed.Count > DetailedOutlineLimit ? 4 : 8);

    /// <summary>Outline width in rendered pixels. It does not depend on the camera distance.</summary>
    public float OutlineWidth => MathF.Max(1, (_settings.HighContrast ? 3 : 2) * _pixelScale);

    public void Configure(in UnitHighlightView view, TacticalDisplaySettings settings, float pixelScale)
    {
        _settings = settings;
        _player = view.Player;
        _pixelScale = float.IsFinite(pixelScale) ? Math.Clamp(pixelScale, .25f, 8) : 1;
        _selected.Clear();
        _pointed.Clear();
        if (!Active) return;
        foreach (EntityId entity in view.Selected ?? []) _selected.Add(entity);
        foreach (EntityId entity in view.HoveredGroup ?? []) _pointed.Add(entity);
        if (view.Hovered.IsValid) _pointed.Add(view.Hovered);
    }

    internal IReadOnlyCollection<EntityId> Selected => _selected;
    internal IReadOnlyCollection<EntityId> Pointed => _pointed;

    /// <summary>The same colors for units that the graphics card chooses.</summary>
    internal void Describe(SelectionFrameData frame, Vector2 pixel)
    {
        frame[SelectionFrameData.HighlightMode] = _settings.UnitHighlights == UnitHighlightMode.All ? 1u : 2u;
        ReadOnlySpan<Vector2> directions = OutlineDirections;
        frame[SelectionFrameData.OutlineCount] = (uint)directions.Length;
        for (int i = 0; i < directions.Length; i++) frame.SetDirection(i, directions[i] * pixel * OutlineWidth);
        frame.Set(SelectionFrameData.SilhouetteTolerance, SilhouetteDepthTolerance);
        frame.Set(SelectionFrameData.OutlineTolerance, OutlineDepthTolerance);
        foreach (bool enemy in (ReadOnlySpan<bool>)[false, true])
        {
            Vector4 color = _settings.TeamColor(enemy, enemy ? Enemy : Friendly);
            frame.SetColors(enemy, color, color, PointedColor(color));
        }
    }

    /// <summary>Whose cloth a unit wears, even while no unit is highlighted: 0 nobody's, 1 the player's, 2 the enemy's.</summary>
    internal float TeamOf(in RenderInstance instance)
    {
        PlayerId owner = instance.Selectable.Owner;
        return !instance.UnitFeature.IsSpecified || instance.UnitFeature.IsWreck || !owner.IsSpecified ? 0 : owner == _player ? 1 : 2;
    }

    /// <summary>The colors of both sides for the shaders. Their highest byte stays empty, so that the bits are never an invalid number.</summary>
    internal (float Own, float Enemy) TeamColors()
    {
        return (Pack(_settings.TeamColor(false, Friendly)), Pack(_settings.TeamColor(true, Enemy)));

        static float Pack(Vector4 color) => BitConverter.UInt32BitsToSingle(Channel(color.X) | Channel(color.Y) << 8 | Channel(color.Z) << 16);
        static uint Channel(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * 255);
    }

    // Pointing at a unit or its group stands out from the current selection.
    private static Vector4 PointedColor(Vector4 color) => Vector4.Lerp(color, Vector4.One, .6f);

    /// <summary>Returns the colors for one drawn instance, or null for each effect that does not apply.</summary>
    public (Vector4? Silhouette, Vector4? Outline) Resolve(in RenderInstance instance)
    {
        PlayerId owner = instance.Selectable.Owner;
        if (!Active || !instance.UnitFeature.IsSpecified || instance.UnitFeature.IsWreck || !owner.IsSpecified ||
            instance.MechanicalPose.Infantry is { IsSpecified: true, Action: InfantryAction.Death }) return default;
        bool enemy = owner != _player;
        Vector4 color = _settings.TeamColor(enemy, enemy ? Enemy : Friendly);
        bool pointed = _pointed.Contains(instance.Entity), marked = pointed || _selected.Contains(instance.Entity);
        Vector4 outline = pointed ? PointedColor(color) : color;
        return (marked || _settings.UnitHighlights == UnitHighlightMode.All ? color : null, marked ? outline : null);
    }
}
