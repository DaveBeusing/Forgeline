using System.Numerics;
using ForgeLine.Input;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface
{
    /// <summary>One row per unit under the heading of its group, and below what the chosen unit can do.</summary>
    private void RenderUnitMenu(in GameplayHudRenderContext context)
    {
        if (PlayerActionDockHudModel.ResolveActions(context.Snapshot)?.UnitProduction is not { Units.Count: > 0 } facility) return;
        UnitMenuView view = context.ActionPanel.UnitMenu;
        UnitMenuLayout places = UnitMenuLayout.Create(context.Layout, facility.Units);
        if (places.Scale <= 0) return;
        _scale = places.Scale;
        _panelOpacity = 1;
        _panelText = true;
        LastPanelTextSize = places.RowTextSize;
        LastVisiblePanelBounds = places.Panel;
        Plate(places.Panel, "panel.primary", GameplayHudVisualStyle.PanelBackground);
        Vector4 normal = GameplayHudVisualStyle.TextPrimary, quiet = GameplayHudVisualStyle.TextSecondary, warning = GameplayHudVisualStyle.Warning;
        int chosen = Math.Clamp(context.ActionPanel.SelectedIndex, 0, facility.Units.Count - 1);
        Cell(UnitMenuText.Text("Title"),
            new(places.Panel.X + 6 * _scale, places.Panel.Y, places.Panel.Width * .3f, 24 * _scale), 14 * _scale, normal, true);
        Plate(places.Switch, "control.button_compact", GameplayHudVisualStyle.PanelRaised);
        Cell(UnitMenuText.Text(view.ShowsValues ? "Prices" : "Values"), places.Switch, places.RowTextSize, normal, centered: true);
        foreach (UnitMenuLayout.GroupHeading heading in places.Headings) Cell(UnitMenuText.Group(heading.Group), heading.Bounds, MathF.Min(11 * _scale, heading.Bounds.Height * .85f), quiet, true);
        if (view.ShowsValues && places.Headings.Length > 0)
        {
            string[] names = UnitMenuText.ValueNames;
            for (int column = 0; column < names.Length; column++)
                Cell(names[column], Column(places.Rows[0], column) with { Y = places.Headings[0].Bounds.Y, Height = places.Headings[0].Bounds.Height }, 10 * _scale, quiet, centered: true);
        }

        for (int index = 0; index < places.Rows.Length; index++)
        {
            PlayerUnitProductionActionReadModel unit = facility.Units[index];
            HudRect row = places.Rows[index];
            bool repeats = facility.RepeatedUnit == unit.UnitId;
            string obstacle = UnitMenuText.Obstacle(unit);
            bool blocked = obstacle.Length > 0;
            Vector4 color = blocked ? quiet : normal;
            Plate(row, "control.button_compact", index == chosen ? GameplayHudVisualStyle.PanelSelected : GameplayHudVisualStyle.PanelRaised);
            if (index == chosen) FocusFrame(row);
            if (index < UnitMenuLayout.Keys) Cell(((index + 1) % UnitMenuLayout.Keys).ToString(System.Globalization.CultureInfo.InvariantCulture), UnitMenuLayout.Cell(row, 0, UnitMenuLayout.IconAt), places.RowTextSize, color, true, true);
            float icon = MathF.Min(16 * _scale, row.Height - 2 * _scale);
            _skin.Icon(RtsUiIconCatalog.ResolveUnitRole(unit.UnitId), row.X + row.Width * UnitMenuLayout.IconAt, row.Y + (row.Height - icon) / 2, icon);
            Cell(HudText.Get(unit.DisplayName), UnitMenuLayout.Cell(row, UnitMenuLayout.NameAt, UnitMenuLayout.ValuesAt), places.RowTextSize, color, true);
            if (view.ShowsValues)
            {
                string[] values = UnitMenuText.Values(unit.Facts);
                for (int column = 0; column < values.Length; column++) Cell(values[column], Column(row, column), places.RowTextSize, color, centered: true);
            }
            else
            {
                if (blocked) Cell(obstacle, UnitMenuLayout.Cell(row, UnitMenuLayout.ValuesAt, UnitMenuLayout.TimeAt), places.RowTextSize, warning);
                for (int item = 0; !blocked && item < Math.Min(4, unit.Costs.Count); item++)
                {
                    HudRect amount = UnitMenuLayout.Cost(row, item, out HudRect sign);
                    _skin.Icon(ResourcePowerHudModel.GetResourceIcon(unit.Costs[item].ResourceId), sign.X, sign.Y, sign.Width);
                    Cell(UnitMenuText.Amount(unit.Costs[item]), amount, places.RowTextSize, normal);
                }

                Cell(UnitMenuText.Time(unit), UnitMenuLayout.Cell(row, UnitMenuLayout.TimeAt, 1), places.RowTextSize, color);
            }

            HudRect again = places.Repeats[index];
            Plate(again, "control.button_compact", repeats ? GameplayHudVisualStyle.PanelSelected : GameplayHudVisualStyle.PanelRaised);
            if (repeats) Quad(new(again.X + _scale, again.Y + _scale, again.Width - 2 * _scale, again.Height - 2 * _scale), GameplayHudVisualStyle.Focus);
            else if (view.HoversRepeat && view.Hovered == index) FocusFrame(again);
            Cell(UnitMenuText.Text("Repeat"), again, places.RowTextSize * .85f, repeats ? GameplayHudVisualStyle.TextInverse : unit.TechnologyUnlocked ? normal : quiet, repeats, true);
        }

        string[] details = UnitMenuText.Details(facility.Units[chosen], facility.RepeatedUnit == facility.Units[chosen].UnitId, (context.ActionPanel.Bindings ?? GameplayBindingRegistry.Default).Prompt(GameplayAction.SecondarySetting));
        for (int line = 0; line < places.Lines.Length; line++) Cell(details[line], places.Lines[line], 12 * _scale, line is 1 or 4 ? quiet : normal, line == 0);
        _panelText = false;
    }

    internal static HudRect Column(in HudRect row, int column) =>
        UnitMenuLayout.Cell(row, UnitMenuLayout.ValuesAt + column * (1 - UnitMenuLayout.ValuesAt) / 4, UnitMenuLayout.ValuesAt + (column + 1) * (1 - UnitMenuLayout.ValuesAt) / 4);

    /// <summary>The size at which a text fits into its place. Words never lose letters down to <see cref="SmallestShare"/> of the usual size.</summary>
    internal static float FitText(string text, float width, float size, bool bold) =>
        size * Math.Clamp(width / MathF.Max(1, UiFontMetrics.Default.Measure(text, size, bold)) * .99f, SmallestShare, 1);

    internal const float SmallestShare = .7f;

    private void Cell(string text, in HudRect place, float size, Vector4 color, bool bold = false, bool centered = false)
    {
        if (text.Length == 0 || place.IsEmpty) return;
        HudRect inner = place with { X = place.X + 3 * _scale, Width = place.Width - 6 * _scale };
        float fitted = FitText(text, inner.Width, size, bold);
        if (centered) _text.AddCentered(text, inner, fitted, color, _width, _height, bold);
        else _text.Add(text, inner.X, inner.Y + (inner.Height - fitted * 1.2f) / 2, fitted, color, _width, _height, inner.Width, bold);
    }

    private void Plate(in HudRect bounds, string style, Vector4 color)
    {
        if (!_skin.Panel(bounds, style, OperationsPanelVisuals.BackgroundOpacity)) Quad(bounds, color with { W = OperationsPanelVisuals.BackgroundOpacity });
    }
}
