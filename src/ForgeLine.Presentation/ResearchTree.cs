using System.Globalization;
using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;

namespace ForgeLine.Presentation;

/// <summary>The order of the projects as a tree: path by path, and every project directly below the one that it needs.</summary>
internal static class ResearchTree
{
    internal static List<TechnologyDefinition> Order(IEnumerable<TechnologyDefinition> definitions)
    {
        TechnologyDefinition[] all = [.. definitions.OrderBy(static item => item.Phase).ThenBy(static item => item.Id.Value)];
        var result = new List<TechnologyDefinition>(all.Length);
        foreach (IGrouping<TechnologyPath, TechnologyDefinition> path in all.GroupBy(static item => TechnologyIds.PathOf(item.Id)).OrderBy(static group => group.Key)) Add(path, default);
        return result;

        void Add(IEnumerable<TechnologyDefinition> path, TechnologyId parent)
        {
            foreach (TechnologyDefinition item in path)
                if (Parent(item.Id, item.Prerequisites) == parent)
                {
                    result.Add(item);
                    Add(path, item.Id);
                }
        }
    }

    /// <summary>The project above this one in its path. A project that needs several stands below the last one.</summary>
    internal static TechnologyId Parent(TechnologyId technology, IEnumerable<TechnologyId> needed) =>
        needed.LastOrDefault(other => TechnologyIds.PathOf(other) == TechnologyIds.PathOf(technology));
}

/// <summary>Places of the research view. It takes the place of the list of units and keeps its sizes.</summary>
internal sealed class ResearchTreeLayout
{
    internal const int Keys = UnitMenuLayout.Keys, Details = 8;
    private const float Width = 560, Header = 26, Heading = 18, Row = 22, Line = 18, Gap = 4, Text = 14, Indent = 14;

    internal readonly record struct PathHeading(TechnologyPath Path, HudRect Bounds);

    private GameplayHudLayout _layout;
    private TechnologyId[] _projects = [];

    internal HudRect Panel { get; private init; }
    internal HudRect Title { get; private init; }
    internal float Scale { get; private init; }
    internal float TextSize { get; private init; }
    internal HudRect[] Rows { get; private init; } = [];
    /// <summary>The row of the project above, or -1 at the start of a path.</summary>
    internal int[] Parents { get; private init; } = [];
    internal int[] Depths { get; private init; } = [];
    internal PathHeading[] Headings { get; private init; } = [];
    internal HudRect[] Lines { get; private init; } = [];

    internal static ResearchTreeLayout Create(in GameplayHudLayout layout, IReadOnlyList<PlayerTechnologyActionReadModel> projects)
    {
        HudRect area = layout.PageArea, crew = layout.CrewBounds;
        float bottom = !crew.IsEmpty && crew.X < area.Right && crew.Right > area.X ? MathF.Min(area.Bottom, crew.Y - layout.Gap) : area.Bottom;
        int paths = projects.Select(static item => TechnologyIds.PathOf(item.TechnologyId)).Distinct().Count();
        float needed = Header + paths * Heading + projects.Count * Row + Details * Line + 2 * Gap;
        float scale = MathF.Max(0, MathF.Min(layout.Scale, (bottom - area.Y) / needed));
        area = area with { Width = MathF.Min(area.Width, Width * scale), Height = needed * scale };
        float x = area.X + 6 * scale, width = MathF.Max(0, area.Width - 12 * scale), y = area.Y + Header * scale;
        var rows = new HudRect[projects.Count];
        int[] parents = new int[projects.Count], depths = new int[projects.Count];
        var headings = new List<PathHeading>();
        for (int index = 0; index < projects.Count; index++)
        {
            PlayerTechnologyActionReadModel project = projects[index];
            TechnologyPath path = TechnologyIds.PathOf(project.TechnologyId);
            if (index == 0 || path != headings[^1].Path)
            {
                headings.Add(new(path, new(x, y, width, Heading * scale)));
                y += Heading * scale;
            }

            TechnologyId parent = ResearchTree.Parent(project.TechnologyId, project.Prerequisites.Select(static item => item.TechnologyId));
            parents[index] = -1;
            for (int other = 0; other < index; other++) if (projects[other].TechnologyId == parent) parents[index] = other;
            depths[index] = parents[index] < 0 ? 0 : depths[parents[index]] + 1;
            rows[index] = new(x, y, width, (Row - 1) * scale);
            y += Row * scale;
        }

        y += Gap * scale;
        var lines = new HudRect[Details];
        for (int index = 0; index < Details; index++, y += Line * scale) lines[index] = new(x, y, width, Line * scale);
        return new()
        {
            _layout = layout, _projects = [.. projects.Select(static item => item.TechnologyId)], Panel = area, Title = new(x, area.Y, width, Header * scale), Scale = scale,
            TextSize = Text * scale, Rows = rows, Parents = parents, Depths = depths, Headings = [.. headings], Lines = lines
        };
    }

    /// <summary>The same places again while neither the window nor the projects change. Stock and progress change often and move nothing.</summary>
    internal static ResearchTreeLayout Reuse(ref ResearchTreeLayout? last, in GameplayHudLayout layout, IReadOnlyList<PlayerTechnologyActionReadModel> projects)
    {
        bool same = last is not null && last._layout == layout && last._projects.Length == projects.Count;
        for (int index = 0; same && index < projects.Count; index++) same = last!._projects[index] == projects[index].TechnologyId;
        return same ? last! : last = Create(layout, projects);
    }

    internal HudRect Key(int row) => UnitMenuLayout.Cell(Rows[row], 0, UnitMenuLayout.IconAt);

    internal HudRect Name(int row)
    {
        HudRect cell = UnitMenuLayout.Cell(Rows[row], UnitMenuLayout.IconAt, UnitMenuLayout.ValuesAt);
        float indent = Depths[row] * Indent * Scale;
        return cell with { X = cell.X + indent, Width = cell.Width - indent };
    }

    /// <summary>The line down from the project above, and the one across to this project.</summary>
    internal (HudRect Down, HudRect Across) Branch(int row)
    {
        HudRect name = Name(row), parent = Rows[Parents[row]];
        float x = name.X - Indent * Scale * .5f, middle = Rows[row].Y + Rows[row].Height / 2, line = MathF.Max(1, Scale);
        return (new(x, parent.Bottom, line, middle - parent.Bottom), new(x, middle, name.X + 2 * Scale - x, line));
    }

    internal int RowAt(Vector2 point) => Array.FindIndex(Rows, row => row.Contains(point));
}

/// <summary>What the player reads in the research view.</summary>
internal static class ResearchTreeText
{
    internal static string Path(TechnologyPath path) => Text("Path" + ((int)path).ToString(CultureInfo.InvariantCulture));

    /// <summary>What stands in the way of a project or how far it is, or nothing. The price then stands in its place.</summary>
    internal static string State(PlayerTechnologyActionReadModel project)
    {
        switch (project.State)
        {
            case PlayerTechnologyState.Completed: return Text("Done");
            case PlayerTechnologyState.Researching: return Text("Running", Math.Floor(project.Progress * 100));
            case PlayerTechnologyState.Available: return "";
        }

        if (project.ActiveRequest.IsValid) return Text("Paused", HudText.Get(PlayerActionDockHudModel.ResolveTechnologyBlockLabel(project.BlockReason)));
        switch (project.BlockReason)
        {
            case TechnologyResearchBlockReason.UnmetPrerequisite:
                foreach (PlayerTechnologyPrerequisiteReadModel needed in project.Prerequisites) if (!needed.Completed) return Text("After", UnitMenuText.Name(needed.DisplayName));
                break;
            case TechnologyResearchBlockReason.MissingFacility: return UnitMenuText.Text("Missing", UnitMenuText.Name(project.RequiredFacilityName));
            case TechnologyResearchBlockReason.MissingMaterials:
                foreach (PlayerActionResourceAmount cost in project.Costs) if (!cost.IsAvailable) return UnitMenuText.Text("Missing", UnitMenuText.Name(cost.DisplayName));
                break;
            case TechnologyResearchBlockReason.ResearchInProgress: return "";
        }

        return HudText.Get(PlayerActionDockHudModel.ResolveTechnologyBlockLabel(project.BlockReason));
    }

    internal static string Time(PlayerTechnologyActionReadModel project) => UnitMenuText.Text("Seconds", Math.Ceiling(project.ResearchTicks / (double)Simulation.FixedTickClock.DefaultTicksPerSecond));

    /// <summary>Path and phase, price with stock, effect on up to three lines, what the project needs, what it opens, and the keys.</summary>
    internal static string[] Details(IReadOnlyList<PlayerTechnologyActionReadModel> projects, int chosen, string cancelKey, string nextKey, float width, float size)
    {
        PlayerTechnologyActionReadModel project = projects[chosen];
        string[] needs = [.. project.Prerequisites.Select(static item => UnitMenuText.Name(item.DisplayName)), UnitMenuText.Name(project.RequiredFacilityName)];
        bool start = TechnologyIds.PathOf(project.TechnologyId) == TechnologyPath.Basics;
        string next = string.Join(", ", projects.Where(other => other.Prerequisites.Any(item => item.TechnologyId == project.TechnologyId))
            .Select(other => start ? Path(TechnologyIds.PathOf(other.TechnologyId)) : UnitMenuText.Name(other.DisplayName)).Distinct());
        (string first, string rest) = Wrap(Effect(project.EffectDescription), width, size);
        (string second, string third) = Wrap(rest, width, size);
        return [Text("Place", UnitMenuText.Name(project.DisplayName), Path(TechnologyIds.PathOf(project.TechnologyId)), (int)project.Phase),
            string.Join("  ", project.Costs.Select(static cost => string.Create(CultureInfo.InvariantCulture, $"{UnitMenuText.Name(cost.DisplayName)} {cost.RequiredQuantity:0}/{Math.Floor(cost.AvailableQuantity):0}"))),
            first, second, third, Text("Needs", string.Join(", ", needs)), next.Length > 0 ? Text("Next", next) : Text("Last"), Text("Keys", nextKey, cancelKey)];
    }

    private static string Effect(string description) =>
        string.Join(" ", description.Split([". ", "; "], StringSplitOptions.RemoveEmptyEntries).Select(static sentence => HudText.Get(sentence.TrimEnd('.'))));

    private static (string First, string Second) Wrap(string text, float width, float size)
    {
        if (UiFontMetrics.Default.Measure(text, size, false) <= width) return (text, "");
        int cut = text.Length;
        do cut = text.LastIndexOf(' ', cut - 1); while (cut > 0 && UiFontMetrics.Default.Measure(text.AsSpan(0, cut), size, false) > width);
        return cut <= 0 ? (text, "") : (text[..cut], text[(cut + 1)..]);
    }

    internal static string Text(string name, params object[] values) => UnitMenuText.Text("Research." + name, values);
}

public sealed partial class PlayerActionPanelController
{
    private ResearchTreeLayout? _researchPlaces;

    /// <summary>Handles the number keys and the pointer in the research view. One key or one click starts a project.</summary>
    private void UpdateResearchTree(InputState input, PlayerActionSnapshot actions, in GameplayHudLayout layout, bool freshPress, bool blocked, bool pending)
    {
        ResearchTreeLayout places = ResearchTreeLayout.Reuse(ref _researchPlaces, layout, actions.Technology);
        bool inside = input.HasPointerPosition && places.Panel.Contains(input.PointerPosition);
        int hovered = inside ? places.RowAt(input.PointerPosition) : -1;
        _unitMenu = new(true, places.Panel, hovered, IsPointerInside: inside);
        if (hovered >= 0) SelectedIndex = hovered;
        if (blocked) return;
        for (int index = 0; index < ResearchTreeLayout.Keys; index++)
        {
            PlatformKey key = CombatGroupInputController.ResolveKey((index + 1) % ResearchTreeLayout.Keys);
            bool pressed = Pressed(input, key);
            if (input.IsKeyDown(key)) input.SuppressKeyUntilRelease(key);
            if (pressed && index < actions.Technology.Count) Research(index);
        }

        if (freshPress && input.TryGetMousePressPosition(PlatformMouseButton.Left, out Vector2 origin))
            _unitPress = places.Panel.Contains(origin) ? places.RowAt(origin) : -1;
        if (!input.WasMouseButtonReleased(PlatformMouseButton.Left)) return;
        int press = _unitPress;
        _unitPress = -1;
        if (press >= 0 && press == hovered) Research(press);

        void Research(int index)
        {
            SelectedIndex = index;
            if (pending) return;
            ActivateTechnology(actions.Technology);
            PlayerTechnologyActionReadModel project = actions.Technology[index];
            string state = ResearchTreeText.State(project);
            Feedback = UnitMenuText.Name(project.DisplayName) + ": " + (_pendingRequest.HasValue ? ResearchTreeText.Text("Started") : state.Length > 0 ? state : ResearchTreeText.Text("Busy"));
            _feedbackRemaining = TimeSpan.FromSeconds(3);
        }
    }
}
