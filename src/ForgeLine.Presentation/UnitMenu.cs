using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;

namespace ForgeLine.Presentation;

/// <summary>The list of all units of the selected factory, or the research view. It opens together with the UNITS or TECHNOLOGY actions.</summary>
/// <param name="Hovered">The row under the pointer, or -1.</param>
/// <param name="ShowsValues">Shows what the units can do in place of the prices.</param>
public readonly record struct UnitMenuView(bool Open, HudRect Bounds = default, int Hovered = -1, bool HoversRepeat = false, bool ShowsValues = false, bool IsPointerInside = false);

/// <summary>Places of the list. The panel takes the place of the operations panel, which is never open at the same time, and ends above the crew display.</summary>
internal sealed class UnitMenuLayout
{
    /// <summary>The number keys reach these rows.</summary>
    internal const int Keys = 10;
    internal const int Details = 6;
    private const float Width = 520, Header = 26, Heading = 18, Row = 22, Line = 18, Gap = 4, Text = 14;

    internal readonly record struct GroupHeading(UnitGroup Group, HudRect Bounds);

    private readonly GameplayHudLayout _layout;
    private readonly IReadOnlyList<PlayerUnitProductionActionReadModel> _units;

    private UnitMenuLayout(in GameplayHudLayout layout, IReadOnlyList<PlayerUnitProductionActionReadModel> units) => (_layout, _units) = (layout, units);

    internal HudRect Panel { get; private init; }
    internal float Scale { get; private init; }
    internal HudRect Switch { get; private init; }
    internal HudRect[] Rows { get; private init; } = [];
    internal HudRect[] Repeats { get; private init; } = [];
    internal GroupHeading[] Headings { get; private init; } = [];
    internal HudRect[] Lines { get; private init; } = [];
    internal float TextSize { get; private init; }

    internal static UnitMenuLayout Create(in GameplayHudLayout layout, IReadOnlyList<PlayerUnitProductionActionReadModel> units)
    {
        HudRect area = layout.PageArea, crew = layout.CrewBounds;
        float bottom = !crew.IsEmpty && crew.X < area.Right && crew.Right > area.X ? MathF.Min(area.Bottom, crew.Y - layout.Gap) : area.Bottom;
        int groups = units.Select(static unit => unit.Group).Distinct().Count();
        float needed = Header + groups * Heading + units.Count * Row + Details * Line + 2 * Gap;
        float scale = MathF.Max(0, MathF.Min(layout.Scale, (bottom - area.Y) / needed)), wide = MathF.Min(scale, area.Width / Width), row = Row * scale;
        area = area with { Width = MathF.Min(area.Width, Width * scale), Height = needed * scale };
        float x = area.X + 6 * scale, width = MathF.Max(0, area.Width - 12 * scale), y = area.Y + Header * scale, repeat = 54 * wide;
        var rows = new HudRect[units.Count];
        var repeats = new HudRect[units.Count];
        var headings = new List<GroupHeading>();
        for (int index = 0; index < units.Count; index++)
        {
            if (index == 0 || units[index].Group != units[index - 1].Group)
            {
                headings.Add(new(units[index].Group, new(x, y, width, Heading * scale)));
                y += Heading * scale;
            }

            rows[index] = new(x, y, width - repeat - 2 * scale, row - scale);
            repeats[index] = new(x + width - repeat, y, repeat, row - scale);
            y += row;
        }

        y += Gap * scale;
        var lines = new HudRect[Details];
        for (int index = 0; index < Details; index++, y += Line * scale) lines[index] = new(x, y, width, Line * scale);
        float button = 96 * wide;
        return new(layout, units)
        {
            Panel = area, Scale = scale, Rows = rows, Repeats = repeats, Headings = [.. headings], Lines = lines,
            Switch = new(area.Right - button - 6 * scale, area.Y + 3 * scale, button, (Header - 5) * scale), TextSize = Text * scale
        };
    }

    /// <summary>The same places again while neither the window nor the units change.</summary>
    internal static UnitMenuLayout Reuse(ref UnitMenuLayout? last, in GameplayHudLayout layout, IReadOnlyList<PlayerUnitProductionActionReadModel> units) =>
        last is not null && ReferenceEquals(last._units, units) && last._layout == layout ? last : last = Create(layout, units);

    /// <summary>Places inside a row, from the left edge as a share of its width.</summary>
    internal static HudRect Cell(in HudRect row, float from, float to) => new(row.X + row.Width * from, row.Y, row.Width * (to - from), row.Height);

    /// <summary>The place of the symbol and the amount of one material in a price of up to four.</summary>
    internal static HudRect Cost(in HudRect row, int index, out HudRect icon)
    {
        float step = (TimeAt - ValuesAt) / 4;
        HudRect cell = Cell(row, ValuesAt + index * step, ValuesAt + (index + 1) * step);
        float size = MathF.Min(cell.Height * .75f, cell.Width * .3f);
        icon = new(cell.X, cell.Y + (cell.Height - size) / 2, size, size);
        // The text keeps a margin of its own, so the places may touch.
        return cell with { X = cell.X + size * .8f, Width = cell.Width * 1.08f - size * .8f };
    }

    internal const float IconAt = .05f, NameAt = .095f, ValuesAt = .48f, TimeAt = .92f;

    internal int RowAt(Vector2 point, out bool repeat)
    {
        for (int index = 0; index < Rows.Length; index++)
        {
            repeat = Repeats[index].Contains(point);
            if (repeat || Rows[index].Contains(point)) return index;
        }

        repeat = false;
        return -1;
    }
}

/// <summary>What the player reads in the list of units.</summary>
public static class UnitMenuText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.UnitMenuText", typeof(UnitMenuText).Assembly);

    // The bar of the selection asks for these in every frame, so the names are not put together again.
    private static readonly string[] GroupKeys = Keys("Group"), ShortKeys = Keys("Short");

    public static string Group(UnitGroup group) => Text(GroupKeys[(int)group]);

    /// <summary>The name of a group where a line has little room for it.</summary>
    public static string GroupLabel(UnitGroup group) => group switch { UnitGroup.Tank => Text("Tanks"), UnitGroup.Transport => Text("Transport"), _ => Group(group) };

    public static string ShortGroup(UnitGroup group) => Text(ShortKeys[(int)group]);

    private static string[] Keys(string prefix) => [.. Enumerable.Range(0, UnitGroups.Count).Select(group => prefix + group.ToString(CultureInfo.InvariantCulture))];

    /// <summary>What stands in the way of an order, or nothing. The price then stands in its place.</summary>
    internal static string Obstacle(PlayerUnitProductionActionReadModel unit)
    {
        if (!unit.TechnologyUnlocked) return Text("Research");
        foreach (PlayerActionResourceAmount cost in unit.Costs)
            if (!cost.IsAvailable) return Text("Missing", Name(cost.DisplayName));
        return "";
    }

    internal static string Amount(PlayerActionResourceAmount cost) => Number(cost.RequiredQuantity);

    /// <summary>Two materials of the price with the stock of the factory.</summary>
    internal static string FullPrice(PlayerUnitProductionActionReadModel unit, int from) =>
        string.Join("  ", unit.Costs.Skip(from).Take(2).Select(static cost => string.Create(CultureInfo.InvariantCulture, $"{Name(cost.DisplayName)} {cost.RequiredQuantity:0}/{Stock(cost.AvailableQuantity)}")));

    internal static string Time(PlayerUnitProductionActionReadModel unit) =>
        Text("Seconds", Math.Ceiling(unit.ProductionTicks / (double)Simulation.FixedTickClock.DefaultTicksPerSecond));

    internal static string[] ValueNames => [Text("Range"), Text("Armour"), Text("Speed"), Text("Health")];

    internal static string[] Values(UnitFacts? facts) => facts is null ? ["", "", "", ""] :
        [facts.RangeMeters > 0 ? Number(facts.RangeMeters) + " m" : "-", facts.FrontArmour > 0 ? Number(facts.FrontArmour) : "-", Number(facts.KilometersPerHour), Number(facts.Health)];

    /// <summary>Price with stock, strengths, weaknesses and the keys for the unit that the player looks at.</summary>
    internal static string[] Details(PlayerUnitProductionActionReadModel unit, bool repeats, string valuesKey)
    {
        string[] matchups = Matchups(unit.Facts);
        string name = Name(unit.DisplayName);
        return [repeats ? Text("Repeats", name) : name, FullPrice(unit, 0), FullPrice(unit, 2), matchups[0], matchups[1], Text("Keys") + ", " + Text("RepeatKeys", valuesKey)];
    }

    /// <summary>What the unit is good against and what it has to fear.</summary>
    internal static string[] Matchups(UnitFacts? facts)
    {
        string good = facts is { GoodAgainst.Count: > 0 } ? Text("Good", string.Join(", ", facts.GoodAgainst.Select(Name))) : "";
        string weak = facts is { WeakAgainst.Count: > 0 } ? Text("Weak", string.Join(", ", facts.WeakAgainst.Select(Name))) : "";
        if (facts is { RangeMeters: <= 0 }) good = Text("Unarmed");
        else if (good.Length == 0 && weak.Length == 0) good = Text("Unmeasured");
        return [good, weak];
    }

    /// <summary>The name of a unit or resource in the language of the player.</summary>
    internal static string Name(string displayName) => HudText.Get(displayName);

    internal static string Text(string name, params object[] values)
    {
        string text = Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name;
        return values.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, values);
    }

    private static string Stock(double value) => value >= 10_000 ? Number(Math.Floor(value / 1000)) + "K" : Number(Math.Floor(value));

    private static string Number(double value) => value.ToString("0", CultureInfo.InvariantCulture);
}

public sealed partial class PlayerActionPanelController
{
    private UnitMenuView _unitMenu;
    private UnitMenuLayout? _unitPlaces;
    private int _unitPress = -1;
    private bool _unitPressRepeats, _unitPressSwitches;

    /// <summary>Handles the number keys and the pointer in the list. Returns true after a change to the research actions.</summary>
    private bool UpdateUnitMenu(InputState input, PlayerActionSnapshot? actions, in GameplayHudLayout layout, bool freshPress, bool blocked)
    {
        if (Mode != PlayerActionPanelMode.UnitProduction || actions?.UnitProduction is not { Units.Count: > 0 } facility)
        {
            if (Mode == PlayerActionPanelMode.Technology && actions?.Technology.Count > 0)
            {
                UpdateResearchTree(input, actions, layout, freshPress, blocked, actions.PendingCommandCount > 0 || _pendingRequest.HasValue);
                return false;
            }

            _unitMenu = default;
            _unitPress = -1;
            _unitPressSwitches = false;
            return false;
        }

        UnitMenuLayout places = UnitMenuLayout.Reuse(ref _unitPlaces, layout, facility.Units);
        bool inside = input.HasPointerPosition && places.Panel.Contains(input.PointerPosition), repeat = false;
        int hovered = inside ? places.RowAt(input.PointerPosition, out repeat) : -1;
        bool switches = inside && places.Switch.Contains(input.PointerPosition);
        _unitMenu = new(true, places.Panel, hovered, repeat, _unitMenu.ShowsValues, inside);
        if (hovered >= 0) SelectedIndex = hovered;
        if (blocked) return false;
        if (Pressed(input, _bindings.Key(GameplayAction.SecondarySetting))) _unitMenu = _unitMenu with { ShowsValues = !_unitMenu.ShowsValues };
        bool shift = input.IsKeyDown(PlatformKey.LeftShift) || input.IsKeyDown(PlatformKey.RightShift),
            control = input.IsKeyDown(PlatformKey.LeftControl) || input.IsKeyDown(PlatformKey.RightControl);
        for (int index = 0; index < UnitMenuLayout.Keys; index++)
        {
            PlatformKey key = CombatGroupInputController.ResolveKey((index + 1) % UnitMenuLayout.Keys);
            bool pressed = Pressed(input, key);
            // The number keys belong to the open list and not to the control groups.
            if (input.IsKeyDown(key)) input.SuppressKeyUntilRelease(key);
            if (!pressed || index >= facility.Units.Count) continue;
            SelectedIndex = index;
            if (Choose(actions, facility, index, shift && control, shift, control)) return true;
        }

        if (freshPress && input.TryGetMousePressPosition(PlatformMouseButton.Left, out Vector2 origin))
        {
            _unitPress = places.Panel.Contains(origin) ? places.RowAt(origin, out _unitPressRepeats) : -1;
            _unitPressSwitches = places.Switch.Contains(origin);
        }

        if (!input.WasMouseButtonReleased(PlatformMouseButton.Left)) return false;
        (int press, bool pressSwitches, _unitPress, _unitPressSwitches) = (_unitPress, _unitPressSwitches, -1, false);
        if (pressSwitches && switches) _unitMenu = _unitMenu with { ShowsValues = !_unitMenu.ShowsValues };
        return press >= 0 && press == hovered && repeat == _unitPressRepeats && Choose(actions, facility, press, repeat, shift, control);
    }

    private bool Choose(PlayerActionSnapshot actions, PlayerUnitProductionFacilityActionReadModel facility, int index, bool repeat, bool shift, bool control)
    {
        PlayerUnitProductionActionReadModel unit = facility.Units[index];
        string name = UnitMenuText.Name(unit.DisplayName);
        if (!unit.TechnologyUnlocked) return OpenResearch(actions, unit.RequiredTechnologyCapability);
        if (repeat)
        {
            bool ends = facility.RepeatedUnit == unit.UnitId;
            _pendingRequest = PlayerActionRequest.RepeatUnitProduction(facility.Entity, ends ? UnitId.None : unit.UnitId);
            Tell(ends ? UnitMenuText.Text("RepeatOff") : UnitMenuText.Text("RepeatOn", name));
            return false;
        }

        if (!unit.HasInputs) { Tell(UnitMenuText.Obstacle(unit)); return false; }
        int count = control ? RepeatOrder.MaximumBatch : shift ? RepeatOrder.MaximumBatch / 2 : 1;
        _pendingRequest = PlayerActionRequest.QueueUnitProduction(facility.Entity, unit.UnitId, Priority, count);
        Tell(UnitMenuText.Text("Ordered", count, name));
        return false;

        void Tell(string text)
        {
            Feedback = text;
            _feedbackRemaining = TimeSpan.FromSeconds(3);
        }
    }

    /// <summary>Changes to the research that a unit or a building needs.</summary>
    private bool OpenResearch(PlayerActionSnapshot actions, TechnologyCapabilityId capability)
    {
        for (int index = 0; index < actions.Technology.Count; index++)
        {
            if (!actions.Technology[index].Unlocks.Contains(capability)) continue;
            ToggleMode(PlayerActionPanelMode.Technology);
            _unitMenu = default;
            if (Mode == PlayerActionPanelMode.Technology) SelectedIndex = index;
            return true;
        }

        return false;
    }
}
