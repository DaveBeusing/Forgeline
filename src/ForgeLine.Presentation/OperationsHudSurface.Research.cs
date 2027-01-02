using System.Globalization;
using System.Numerics;
using ForgeLine.Input;

namespace ForgeLine.Presentation;

internal sealed partial class OperationsHudSurface
{
    private ResearchTreeLayout? _researchPlaces;
    private ResearchWords? _researchWords;

    /// <summary>Every text of the view. It stays the same until the stock, a project, the language or the chosen row changes.</summary>
    private sealed record ResearchWords(IReadOnlyList<PlayerTechnologyActionReadModel> Projects, CultureInfo Culture, int Chosen, GameplayBindingRegistry Bindings, ResearchTreeLayout Places)
    {
        internal string Title { get; } = ResearchTreeText.Text("Title");
        internal string[] Headings { get; } = [.. Places.Headings.Select(static heading => ResearchTreeText.Path(heading.Path))];
        internal string[] States { get; } = [.. Projects.Select(ResearchTreeText.State)];
        internal string[][] Costs { get; } = [.. Projects.Select(static item => item.Costs.Take(4).Select(UnitMenuText.Amount).ToArray())];
        internal string[] Times { get; } = [.. Projects.Select(ResearchTreeText.Time)];
        internal string[] Details { get; } = ResearchTreeText.Details(Projects, Chosen, Bindings.Prompt(GameplayAction.CancelJob), Bindings.Prompt(GameplayAction.NextItem), Places.Lines[0].Width - 6 * Places.Scale, Places.TextSize);

        internal bool Fits(IReadOnlyList<PlayerTechnologyActionReadModel> projects, int chosen, GameplayBindingRegistry bindings, ResearchTreeLayout places) => ReferenceEquals(Projects, projects) &&
            ReferenceEquals(Culture, CultureInfo.CurrentUICulture) && Chosen == chosen && ReferenceEquals(Bindings, bindings) && ReferenceEquals(Places, places);
    }

    /// <summary>One row per project below the one that it needs, and below the tree what the chosen project does.</summary>
    private void RenderResearchTree(in GameplayHudRenderContext context)
    {
        if (PlayerActionDockHudModel.ResolveActions(context.Snapshot)?.Technology is not { Count: > 0 } projects) return;
        ResearchTreeLayout places = ResearchTreeLayout.Reuse(ref _researchPlaces, context.Layout, projects);
        if (places.Scale <= 0) return;
        _scale = places.Scale;
        _panelOpacity = 1;
        _panelText = true;
        LastPanelTextSize = places.TextSize;
        LastVisiblePanelBounds = places.Panel;
        Plate(places.Panel, "panel.primary", GameplayHudVisualStyle.PanelBackground);
        Vector4 normal = GameplayHudVisualStyle.TextPrimary, quiet = GameplayHudVisualStyle.TextSecondary, warning = GameplayHudVisualStyle.Warning;
        int chosen = Math.Clamp(context.ActionPanel.SelectedIndex, 0, projects.Count - 1);
        GameplayBindingRegistry bindings = context.ActionPanel.Bindings ?? GameplayBindingRegistry.Default;
        if (_researchWords?.Fits(projects, chosen, bindings, places) != true) _researchWords = new(projects, CultureInfo.CurrentUICulture, chosen, bindings, places);
        ResearchWords words = _researchWords;
        Cell(words.Title, places.Title, 16 * _scale, normal, true);
        for (int index = 0; index < places.Headings.Length; index++) Cell(words.Headings[index], places.Headings[index].Bounds, places.TextSize, quiet, true);
        for (int index = 0; index < places.Rows.Length; index++)
        {
            PlayerTechnologyActionReadModel project = projects[index];
            HudRect row = places.Rows[index];
            string state = words.States[index];
            bool done = project.State == PlayerTechnologyState.Completed, running = project.State == PlayerTechnologyState.Researching;
            Vector4 color = state.Length > 0 && !done && !running ? quiet : normal;
            Plate(row, "control.button_compact", index == chosen ? GameplayHudVisualStyle.PanelSelected : GameplayHudVisualStyle.PanelRaised);
            if (project.Progress > 0 && !done) Quad(new(row.X, row.Bottom - 3 * _scale, row.Width * (float)Math.Clamp(project.Progress, 0, 1), 3 * _scale), GameplayHudVisualStyle.Focus);
            if (index == chosen) FocusFrame(row);
            if (index < ResearchTreeLayout.Keys) Cell(s_unitKeys[index], places.Key(index), places.TextSize, color, true, true);
            Cell(HudText.Get(project.DisplayName), places.Name(index), places.TextSize, color, true);
            if (state.Length > 0) Cell(state, UnitMenuLayout.Cell(row, UnitMenuLayout.ValuesAt, UnitMenuLayout.TimeAt), places.TextSize, done || running ? normal : warning);
            for (int item = 0; state.Length == 0 && item < Math.Min(4, project.Costs.Count); item++)
            {
                HudRect amount = UnitMenuLayout.Cost(row, item, out HudRect sign);
                _skin.Icon(ResourcePowerHudModel.GetResourceIcon(project.Costs[item].ResourceId), sign.X, sign.Y, sign.Width);
                Cell(words.Costs[index][item], amount, places.TextSize, normal);
            }

            if (!done) Cell(words.Times[index], UnitMenuLayout.Cell(row, UnitMenuLayout.TimeAt, 1), places.TextSize, color);
        }

        for (int index = 0; index < places.Rows.Length; index++)
        {
            if (places.Parents[index] < 0) continue;
            (HudRect down, HudRect across) = places.Branch(index);
            Quad(down, quiet);
            Quad(across, quiet);
        }

        for (int line = 0; line < places.Lines.Length; line++) Cell(words.Details[line], places.Lines[line], places.TextSize, line is 1 or 7 ? quiet : normal, line == 0);
        _panelText = false;
    }
}
