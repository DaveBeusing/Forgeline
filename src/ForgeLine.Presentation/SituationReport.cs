using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum SituationReportKind : byte { Warning, Contact, Movement, LastSeen }

/// <summary>One line of the report list: something that needs attention, and where and when it was seen.</summary>
public readonly record struct SituationReport(SituationReportKind Kind, Vector3 Place, string Square, int Count, TimeSpan Age, RtsUiIcon Type, string Label = "", AlertSeverity Severity = default)
{
    /// <summary>Nobody sees the place any more.</summary>
    public bool IsOld => Kind == SituationReportKind.LastSeen;
    internal MapSide Side => MapSymbolCatalog.IsType(Type) ? MapSide.Enemy : MapSide.Unknown;

    /// <summary>Warnings first, then what is seen now, then the older reports with the latest at the top.</summary>
    public static IReadOnlyList<SituationReport> List(PresentationSnapshot snapshot, in AxisAlignedBounds world)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var list = new List<SituationReport>();
        if (ActionableAlertSnapshot.Resolve(snapshot) is { } alerts)
            foreach (ActionableAlert alert in alerts.Alerts)
                if (alert.Place is { } place)
                    list.Add(new(SituationReportKind.Warning, place, MapGrid.Name(world, place), 1, Since(snapshot, alert.Identity.Started.Value), alert.Icon, alert.Label, alert.Severity));

        int warnings = list.Count;
        if (snapshot.Intelligence is not { } intelligence) return list;
        var groups = new Dictionary<(string Square, RtsUiIcon Type, bool Current), int>();
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            RtsUiIcon type = MapSymbolCatalog.Report(contact.IdentityKey);
            var key = (Square: MapGrid.Name(world, contact.LastKnownPosition), type, contact.IsCurrent);
            TimeSpan age = Since(snapshot, contact.LastSeenTick.Value);
            if (groups.TryGetValue(key, out int index))
            {
                SituationReport same = list[index];
                list[index] = same with { Count = same.Count + 1, Age = age < same.Age ? age : same.Age, Place = age < same.Age ? contact.LastKnownPosition : same.Place };
                continue;
            }
            groups.Add(key, list.Count);
            list.Add(new(!contact.IsCurrent ? SituationReportKind.LastSeen : MapSymbolCatalog.IsType(type) ? SituationReportKind.Contact : SituationReportKind.Movement,
                contact.LastKnownPosition, key.Square, 1, age, type));
        }
        list.Sort(warnings, list.Count - warnings, Comparer<SituationReport>.Create(static (a, b) =>
            a.IsOld != b.IsOld ? a.IsOld.CompareTo(b.IsOld) : a.Age != b.Age ? a.Age.CompareTo(b.Age) : a.Count != b.Count ? b.Count.CompareTo(a.Count) :
            a.Square != b.Square ? string.CompareOrdinal(a.Square, b.Square) : a.Type.CompareTo(b.Type)));
        return list;
    }

    /// <summary>The line in the language of the player, such as "Contact in F4: 4 × Tank".</summary>
    public string Title()
    {
        if (Kind == SituationReportKind.Warning) return $"{HudText.Say(Label)}, {Square}";
        if (Kind == SituationReportKind.Movement) return HudText.Get("Report.Movement").Replace("{0}", Square, StringComparison.Ordinal);
        string type = MapSymbolCatalog.IsType(Type) ? Words(MapSymbolCatalog.Label(Type)) : HudText.Get("Report.Unknown");
        if (Count > 1) type = $"{Count} × {type}";
        return HudText.Get(IsOld ? "Report.LastSeen" : "Report.Contact").Replace("{0}", Square, StringComparison.Ordinal).Replace("{1}", type, StringComparison.Ordinal);

        // The names of the symbols are written in capitals.
        static string Words(string label) => CultureInfo.CurrentUICulture.TextInfo.ToTitleCase(label.ToLower(CultureInfo.CurrentUICulture));
    }

    private static TimeSpan Since(PresentationSnapshot snapshot, ulong tick) =>
        snapshot.Tick.Value > tick ? TimeSpan.FromTicks((long)(snapshot.Tick.Value - tick) * snapshot.TickDuration.Ticks) : TimeSpan.Zero;
}

/// <summary>Own forces beside the enemy forces that are known, by branch.</summary>
public readonly record struct SituationBalance(string Label, int Own, int Enemy)
{
    public static SituationBalance[] Create(PresentationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        SituationBalance[] rows = [new("Balance.Vehicles", 0, 0), new("Balance.Infantry", 0, 0), new("Balance.Artillery", 0, 0)];
        PlayerId player = snapshot.PlayerExperience?.Player ?? default;
        for (int i = 0; i < snapshot.InstanceCount; i++)
        {
            ref readonly InstanceCore unit = ref snapshot.GetCore(i);
            if (unit.UnitFeature.IsSpecified && !unit.UnitFeature.IsWreck && unit.Motion?.IsDying != true && unit.Selectable.Owner == player &&
                Row(MapSymbolCatalog.Unit(unit.UnitFeature.Unit)) is >= 0 and var own)
                rows[own] = rows[own] with { Own = rows[own].Own + 1 };
        }
        foreach (IntelligenceContact contact in snapshot.Intelligence?.Contacts ?? [])
            if (Row(MapSymbolCatalog.Report(contact.IdentityKey)) is >= 0 and var known) rows[known] = rows[known] with { Enemy = rows[known].Enemy + 1 };
        return rows;
    }

    private static int Row(RtsUiIcon type) => type switch
    {
        RtsUiIcon.SymbolArmor or RtsUiIcon.SymbolLightArmor or RtsUiIcon.SymbolHeavyArmor or RtsUiIcon.SymbolInfantryCarrier or RtsUiIcon.SymbolReconnaissance => 0,
        RtsUiIcon.SymbolInfantry or RtsUiIcon.SymbolMachineGun or RtsUiIcon.SymbolAntiTank or RtsUiIcon.SymbolEngineer or RtsUiIcon.SymbolMedic or RtsUiIcon.SymbolMarksman => 1,
        RtsUiIcon.SymbolArtillery or RtsUiIcon.SymbolMortar or RtsUiIcon.SymbolAirDefence => 2,
        _ => -1
    };
}

public enum SituationArrowKind : byte { Attack, Move, Supply, Retreat, Defence }

/// <summary>Units with the same order close to each other, as one arrow.</summary>
public readonly record struct SituationArrow(SituationArrowKind Kind, Vector3 From, Vector3 To, int Count, float Seconds)
{
    private const float FromMeters = 300, ToMeters = 150;

    public static IReadOnlyList<SituationArrow> Group(IReadOnlyList<SituationOrder> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);
        var groups = new Dictionary<(SituationArrowKind, int, int, int, int), SituationArrow>();
        foreach (SituationOrder order in orders)
        {
            SituationArrowKind kind = order.Kind switch
            {
                SelectedUnitOrderKind.Attack or SelectedUnitOrderKind.AttackMove or SelectedUnitOrderKind.SuppressArea => SituationArrowKind.Attack,
                SelectedUnitOrderKind.Cargo or SelectedUnitOrderKind.Resupply => SituationArrowKind.Supply,
                SelectedUnitOrderKind.Retreat => SituationArrowKind.Retreat,
                SelectedUnitOrderKind.Hold => SituationArrowKind.Defence,
                _ => SituationArrowKind.Move
            };
            var key = (kind, Cell(order.Origin.X, FromMeters), Cell(order.Origin.Z, FromMeters), Cell(order.Target.X, ToMeters), Cell(order.Target.Z, ToMeters));
            groups[key] = groups.TryGetValue(key, out SituationArrow same)
                ? same with { From = same.From + order.Origin, To = same.To + order.Target, Count = same.Count + 1, Seconds = MathF.Max(same.Seconds, order.Seconds) }
                : new(kind, order.Origin, order.Target, 1, order.Seconds);
        }
        return [.. groups.Values.Select(static group => group with { From = group.From / group.Count, To = group.To / group.Count })];

        static int Cell(float meters, float size) => (int)MathF.Floor(meters / size);
    }
}
