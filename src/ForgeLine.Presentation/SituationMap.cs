using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>What the situation map shows. The order is the order of the keys 1 to 9.</summary>
[Flags]
public enum SituationLayers : ushort
{
    None = 0,
    Units = 1,
    Supply = 2,
    Energy = 4,
    Sight = 8,
    Movement = 16,
    Front = 32,
    FireAreas = 64,
    Mines = 128,
    Objectives = 256
}

/// <param name="Selected">The report that Enter leads to.</param>
/// <param name="PointerHeight">Height of the ground under the pointer, or no number outside the map.</param>
public readonly record struct SituationMapView(bool Open, SituationLayers Layers, int Selected, bool HasPointer = false, Vector2 PointerPosition = default,
    float PointerHeight = float.NaN)
{
    /// <summary>The data that the simulation has to collect for the layers. One layer alone costs less than all.</summary>
    public StrategicOverlayMode Mode => (Layers & (SituationLayers.Supply | SituationLayers.Energy | SituationLayers.Sight | SituationLayers.Front)) switch
    {
        SituationLayers.None => StrategicOverlayMode.None,
        SituationLayers.Front => StrategicOverlayMode.Front,
        SituationLayers.Sight => StrategicOverlayMode.Sensors,
        SituationLayers.Energy => StrategicOverlayMode.Power,
        _ => StrategicOverlayMode.All
    };
}

/// <summary>Where the parts of the situation map are. Drawing and input use the same places.</summary>
public readonly record struct SituationMapLayout(HudRect LayerPanel, HudRect MapPanel, HudRect ReportPanel, HudRect Map, float Scale)
{
    public const int Layers = 9;
    internal const float Header = 40, Footer = 30, Padding = 10, RowHeight = 56, KeyHeight = 46, ButtonHeight = 36, BalanceHeight = 150;

    public static SituationMapLayout Create(in GameplayHudLayout layout, in AxisAlignedBounds world)
    {
        if (layout.SafeArea.IsEmpty) return default;
        float top = layout.TopStatusBar.IsEmpty ? layout.SafeArea.Y : layout.TopStatusBar.Bottom + layout.Gap;
        var area = new HudRect(layout.SafeArea.X, top, layout.SafeArea.Width, layout.SafeArea.Bottom - top);
        if (area.IsEmpty) return default;
        float scale = MathF.Min(layout.Scale, MathF.Min(area.Width / 1180, area.Height / 560)), gap = MathF.Min(layout.Gap, 12 * scale), left = 236 * scale, right = 372 * scale;
        float width = world.Maximum.X - world.Minimum.X, depth = world.Maximum.Z - world.Minimum.Z, aspect = width > 0 && depth > 0 ? width / depth : 1;
        float height = area.Height - (Header + Footer) * scale, room = area.Width - left - right - 2 * gap - 2 * Padding * scale;
        // A square map leaves room beside it. Long reports use it better than an empty border.
        right += Math.Clamp(room - height * aspect, 0, 120 * scale);
        var middle = new HudRect(area.X + left + gap, area.Y, area.Width - left - right - 2 * gap, area.Height);
        room = middle.Width - 2 * Padding * scale;
        Vector2 size = room / aspect <= height ? new(room, room / aspect) : new(height * aspect, height);
        return new(area with { Width = left }, middle, new(middle.Right + gap, area.Y, right, area.Height),
            new(middle.X + (middle.Width - size.X) * .5f, middle.Y + Header * scale + (height - size.Y) * .5f, size.X, size.Y), scale);
    }

    public HudRect LayerKey(int index)
    {
        float room = (LayerPanel.Height - (Header + 2 * Padding) * Scale) / Layers, step = MathF.Min(room, KeyHeight * Scale);
        return new(LayerPanel.X + Padding * Scale, LayerPanel.Y + (Header + Padding) * Scale + index * step, LayerPanel.Width - 2 * Padding * Scale, step - 4 * Scale);
    }

    public HudRect CloseKey => new(ReportPanel.X + Padding * Scale, ReportPanel.Bottom - (Padding + ButtonHeight) * Scale, ReportPanel.Width - 2 * Padding * Scale, ButtonHeight * Scale);
    public HudRect JumpKey => CloseKey with { Y = CloseKey.Y - (ButtonHeight + 6) * Scale };
    /// <summary>Own and known enemy forces. A low screen leaves them out for the reports.</summary>
    public HudRect Balance => ReportPanel.Height < 640 * Scale ? default : new(CloseKey.X, JumpKey.Y - BalanceHeight * Scale, CloseKey.Width, BalanceHeight * Scale);
    public int Rows => Math.Max(1, (int)(((Balance.IsEmpty ? JumpKey.Y : Balance.Y) - ReportPanel.Y - (Header + 6) * Scale) / (RowHeight * Scale)));

    /// <summary>The first report of the list, so that the selected one is always in it.</summary>
    public int First(int selected) => Math.Max(0, selected - Rows + 1);

    public HudRect Row(int line) => new(ReportPanel.X + 2 * Scale, ReportPanel.Y + (Header + line * RowHeight) * Scale, ReportPanel.Width - 4 * Scale, RowHeight * Scale);
}

/// <summary>Input of the situation map. While it is open, nothing below it gets a key or a click.</summary>
public sealed class SituationMapController
{
    private const SituationLayers Default = SituationLayers.Units | SituationLayers.Movement | SituationLayers.Front | SituationLayers.FireAreas |
        SituationLayers.Mines | SituationLayers.Objectives;
    private SituationLayers _layers = Default;
    private int _selected;

    public SituationMapView View { get; private set; }

    public void Close(InputState input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!View.Open) return;
        View = default;
        input.SuppressHeldInput();
    }

    /// <summary>Returns the place that the camera shall show. The map is closed then.</summary>
    /// <param name="available">False while a menu, the end of the match or another window needs the input.</param>
    public Vector3? Update(InputState input, GameplayBindingRegistry bindings, PresentationSnapshot? snapshot, in GameplayHudLayout layout, TerrainWorld terrain, bool available)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(terrain);
        if (!available || snapshot?.PlayerExperience is not { IsMatchComplete: false }) { Close(input); return null; }
        PlatformKey key = bindings.Key(GameplayAction.Overlay);
        if (input.WasKeyPressed(key))
        {
            input.SuppressKeyUntilRelease(key);
            if (View.Open) { Close(input); return null; }
            _selected = 0;
            View = new(true, _layers, 0);
        }
        if (!View.Open) return null;
        if (input.WasKeyPressed(PlatformKey.Escape))
        {
            input.SuppressKeyUntilRelease(PlatformKey.Escape);
            Close(input);
            return null;
        }

        AxisAlignedBounds world = terrain.WorldBounds;
        var places = SituationMapLayout.Create(layout, world);
        IReadOnlyList<SituationReport> reports = SituationReport.List(snapshot, world);
        Vector3? jump = null;
        for (int i = 0; i < SituationMapLayout.Layers; i++)
            if (input.WasKeyPressed(PlatformKey.D1 + i)) _layers ^= (SituationLayers)(1 << i);
        int step = (input.WasKeyPressed(PlatformKey.Down) || input.WheelDelta < 0 ? 1 : 0) - (input.WasKeyPressed(PlatformKey.Up) || input.WheelDelta > 0 ? 1 : 0);
        _selected = Math.Clamp(_selected + step, 0, Math.Max(0, reports.Count - 1));
        bool go = input.WasKeyPressed(PlatformKey.Enter), close = false;
        if (input.TryGetMousePressPosition(PlatformMouseButton.Left, out Vector2 press))
        {
            for (int i = 0; i < SituationMapLayout.Layers; i++)
                if (places.LayerKey(i).Contains(press)) _layers ^= (SituationLayers)(1 << i);
            int first = places.First(_selected);
            for (int line = 0; line < places.Rows && first + line < reports.Count; line++)
                if (places.Row(line).Contains(press)) (_selected, go) = (first + line, true);
            go |= places.JumpKey.Contains(press);
            close = places.CloseKey.Contains(press);
            if (places.Map.Contains(press)) jump = Ground(press);
        }
        if (go && reports.Count > 0) jump = reports[_selected].Place;
        if (jump.HasValue || close) { Close(input); return jump; }
        bool over = input.HasPointerPosition && places.Map.Contains(input.PointerPosition);
        View = new(true, _layers, _selected, input.HasPointerPosition, input.PointerPosition, over ? Ground(input.PointerPosition).Y : float.NaN);
        return null;

        Vector3 Ground(Vector2 point)
        {
            Vector3 place = MapGrid.Place(point, places.Map, world);
            return terrain.TrySampleHeight(place.X, place.Z, out float height) ? place with { Y = height } : place;
        }
    }
}
