using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

internal enum CrewLevel : byte { Calm, Ready, Caution, Warning }

/// <summary>One readout: a caption, a value and, if it has a limit, how full it is.</summary>
internal readonly record struct CrewField(string Caption, string Value, double? Share = null, CrewLevel Level = CrewLevel.Calm);

/// <summary>One type of a larger selection. The shares are means of the units that have the value.</summary>
internal readonly record struct CrewRow(RtsUiIcon Symbol, string Name, int Count, double? Health, double? Ammunition, double? Fuel, double Weakest, bool HasWeakest);

/// <summary>
/// The words and numbers of the display for the selected units, made once per tick from the snapshot. A single unit or
/// building gets readouts, several get a table by type.
/// </summary>
internal sealed class CrewDisplay
{
    internal const int MaximumFields = 8, MaximumRows = 6;
    /// <summary>A shorter wait is part of steady fire and would only flicker.</summary>
    internal const double ShortestReload = 1;

    internal string Title { get; private init; } = "";
    /// <summary>Rank, order and direction.</summary>
    internal string Subtitle { get; private init; } = "";
    internal RtsUiIcon Symbol { get; private init; }
    /// <summary>What the weapon or the building does now, and why it does nothing.</summary>
    internal string Status { get; private init; } = "";
    internal CrewLevel StatusLevel { get; private init; }
    internal IReadOnlyList<CrewField> Fields { get; private init; } = [];
    internal UnitId Unit { get; private init; }
    internal BuildingId Building { get; private init; }
    internal CrewDetail? Detail { get; private init; }
    internal IReadOnlyList<CrewRow> Rows { get; private init; } = [];
    /// <summary>Selected objects that have no row of their own.</summary>
    internal int Others { get; private init; }

    /// <summary>Whether the screen shows the display, so that its place is taken.</summary>
    internal static bool IsShown(PresentationSnapshot? snapshot, IReadOnlyCollection<EntityId>? selected) =>
        selected is { Count: > 0 } && snapshot is { SessionId.IsSpecified: true, PlacementPreview: null, PlayerExperience: { IsMatchComplete: false } experience } &&
        experience.Tick == snapshot.Tick && experience.Selection.Count > 0 && experience.Selection.Kind is not (PlayerSelectionKind.None or PlayerSelectionKind.Infrastructure);

    internal static CrewDisplay? Create(PresentationSnapshot? snapshot, IReadOnlyCollection<EntityId> selected)
    {
        if (!IsShown(snapshot, selected)) return null;
        PlayerSelectionSummary summary = snapshot!.PlayerExperience!.Value.Selection;
        if (summary.Count > 1 || selected.Count > 1) return Group(snapshot, summary, selected);
        CrewDetail? detail = snapshot.Crew is { } crew && crew.Entity == summary.PrimaryEntity && crew.Tick == snapshot.Tick ? crew : null;
        return summary.CommonUnitId.IsSpecified ? One(snapshot, summary, detail) : Structure(snapshot, summary, detail);
    }

    private static CrewDisplay One(PresentationSnapshot snapshot, in PlayerSelectionSummary summary, CrewDetail? detail)
    {
        CombatGroupMemberReadModel member = default;
        bool known = snapshot.CombatGroups is { } members && members.TryGet(summary.PrimaryEntity, out member);
        var (status, level) = WeaponStatus(snapshot, summary, detail);
        var fields = new List<CrewField>();
        double health = summary.HealthFraction;
        fields.Add(new(HudText.Get(detail?.Soldiers is null ? "Crew.Health" : "Crew.Strength"), detail?.Soldiers is { } squad ? Of(squad.Standing, squad.All)
            : detail is null ? Percent(health) : Of((int)Math.Ceiling(detail.Health), (int)Math.Round(detail.MaximumHealth)), health, Level(health, .5, .25)));
        if (detail?.Weapon is { } weapon)
        {
            double share = weapon.MaximumShots > 0 ? (double)weapon.Shots / weapon.MaximumShots : 0;
            fields.Add(new(HudText.Get("Crew.Shots"), Of(weapon.Shots, weapon.MaximumShots), share, weapon.Shots == 0 ? CrewLevel.Warning : Level(share, .35, .1)));
            bool ready = weapon.ReloadSeconds <= 0;
            fields.Add(new(HudText.Get("Crew.Reload"), ready ? HudText.Get("Crew.Ready") : Seconds(weapon.ReloadSeconds), weapon.ReloadShare, ready ? CrewLevel.Ready : CrewLevel.Calm));
            fields.Add(new(HudText.Get("Crew.Range"), weapon.MinimumRange > 0 ? $"{weapon.MinimumRange:0}–{weapon.MaximumRange:0} m" : $"{weapon.MaximumRange:0} m"));
        }
        if (detail?.Drones is { } drones)
            fields.Add(new(HudText.Get("Crew.Drones"), Of((int)drones.Ready, drones.Maximum), drones.Ready / drones.Maximum, drones.Ready < 1 ? CrewLevel.Warning : CrewLevel.Calm));
        if (detail?.Flight is { } flight)
            fields.Add(new(HudText.Get("Crew.FlightTime"), Seconds(flight.Left), flight.Maximum > 0 ? Math.Clamp(flight.Left / flight.Maximum, 0, 1) : 0,
                flight.Maximum > 0 ? Level(flight.Left / flight.Maximum, .35, .15) : CrewLevel.Calm));
        if (detail?.JammerRange > 0) fields.Add(new(HudText.Get("Crew.JammerRange"), $"{detail.JammerRange:0} m"));
        if (detail?.Load is { } load)
            fields.Add(new(HudText.Get("Crew.Load"), Of((int)Math.Round(load), (int)Math.Round(detail.LoadCapacity)), detail.LoadCapacity > 0 ? load / detail.LoadCapacity : 0));
        if (summary.HasSupply && detail?.UsesFuel != false)
            fields.Add(new(HudText.Get("Crew.Fuel"), Percent(summary.FuelFraction), summary.FuelFraction, Level(summary.FuelFraction, .35, .1)));
        if (summary.TacticalProtection is { } protection)
        {
            bool covered = protection.IsInfantry && protection.DamageMultiplier < 1;
            fields.Add(new(HudText.Get("Crew.Cover"), covered ? $"{HudText.Get("Crew.Damage")} −{(1 - protection.DamageMultiplier) * 100:0} %"
                : HudText.Get(protection.ScreenName.Length > 0 ? "Crew.Hidden" : protection.IsInfantry ? "Crew.Open" : "Crew.NoCover"), Level: covered ? CrewLevel.Ready : CrewLevel.Calm));
        }
        if (summary.Experience is { } experience)
        {
            UnitRank rank = experience.Rank;
            double from = UnitExperienceRules.PointsFor(rank), to = rank == UnitRank.Elite ? from : UnitExperienceRules.PointsFor(rank + 1);
            fields.Add(new(HudText.Get("Crew.Experience"), HudText.Get("Crew.Rank" + rank), to > from ? Math.Clamp((experience.Points - from) / (to - from), 0, 1) : 1));
        }
        if (detail?.Smoke is { } smoke) fields.Add(new(HudText.Get("Crew.Smoke"), Of(smoke.Left, smoke.Maximum), smoke.Maximum > 0 ? (double)smoke.Left / smoke.Maximum : 0));
        else if (detail?.Soldiers is not null)
        {
            var fire = summary.BattlefieldStatus.Suppression;
            fields.Add(new(HudText.Get("Crew.UnderFire"), HudText.Get("Crew.Fire" + fire), Level: fire switch
            { SuppressionLevel.Pinned => CrewLevel.Warning, SuppressionLevel.Suppressed => CrewLevel.Caution, _ => CrewLevel.Calm }));
        }
        if (detail?.SightRange > 0) fields.Add(new(HudText.Get("Crew.Sight"), $"{detail.SightRange:0} m"));
        if (detail?.MaximumSpeed > 0) fields.Add(new(HudText.Get("Crew.Speed"), $"{detail.MaximumSpeed * 3.6:0} km/h"));
        string order = known ? Order(member) : "";
        return new()
        {
            Title = HudText.Get(summary.DisplayName),
            Subtitle = detail is { Soldiers: null } ? Join(order, $"{detail.Heading:000}°") : order,
            Symbol = MapSymbolCatalog.Unit(summary.CommonUnitId),
            Unit = summary.CommonUnitId,
            Status = status,
            StatusLevel = level,
            Fields = fields.Count > MaximumFields ? fields[..MaximumFields] : fields,
            Detail = detail
        };
    }

    /// <summary>The reasons for not firing come from <see cref="FireStatusSnapshot"/>, so they are the same everywhere.</summary>
    private static (string Words, CrewLevel Level) WeaponStatus(PresentationSnapshot snapshot, in PlayerSelectionSummary summary, CrewDetail? detail)
    {
        if (detail?.Activity is { } activity && (detail.Weapon is null || activity.IsProblem))
            return (activity.Seconds > 0 ? $"{HudText.Get(activity.Label)}: {Seconds(activity.Seconds)}" : HudText.Get(activity.Label), activity.IsProblem ? CrewLevel.Caution : CrewLevel.Ready);
        if (detail?.Weapon is not { } weapon)
            return summary.Work is { Kind: PlayerWorkKind.Docking } work ? (HudText.Say(work.BlockReason.Length > 0 ? work.BlockReason : work.Activity), work.BlockReason.Length > 0 ? CrewLevel.Caution : CrewLevel.Calm)
                : (HudText.Get(detail is null ? "Crew.Active" : "Crew.Unarmed"), CrewLevel.Calm);
        if (weapon.Shots == 0) return (FireObstacleText.Get(new(FireObstacle.NoAmmunition)), CrewLevel.Warning);
        if (snapshot.FireStatus is { } fire && fire.Tick == snapshot.Tick && fire.Summary.Length > 0 && (fire.Find(detail.Entity) != FireObstacle.None || weapon.ReloadSeconds <= 0))
            return (fire.Summary, fire.Find(detail.Entity) == FireObstacle.Pinned ? CrewLevel.Warning : CrewLevel.Caution);
        if (summary.BattlefieldStatus.Suppression == SuppressionLevel.Pinned) return (FireObstacleText.Get(new(FireObstacle.Pinned)), CrewLevel.Warning);
        if (weapon.SetupSeconds is { } setup) return ($"{HudText.Get("Crew.SettingUp")}: {Seconds(setup)}", CrewLevel.Caution);
        if (weapon.IsPacked) return (HudText.Get("Crew.Packed"), CrewLevel.Caution);
        if (summary.BattlefieldStatus.FireMission is { } mission && mission is FireMissionStatus.Ordered or FireMissionStatus.Acquiring) return (HudText.Get("Crew.Aiming"), CrewLevel.Calm);
        if (weapon.ReloadSeconds > ShortestReload) return ($"{HudText.Get("Crew.Reloading")}: {Seconds(weapon.ReloadSeconds)}", CrewLevel.Calm);
        return (HudText.Get(weapon.HasTarget ? "Crew.Firing" : "Crew.ReadyToFire"), CrewLevel.Ready);
    }

    private static CrewDisplay Structure(PresentationSnapshot snapshot, in PlayerSelectionSummary summary, CrewDetail? detail)
    {
        var fields = new List<CrewField>();
        if (summary.HasHealth)
            fields.Add(new(HudText.Get("Crew.Health"), detail is null ? Percent(summary.HealthFraction) : Of((int)Math.Ceiling(detail.Health), (int)Math.Round(detail.MaximumHealth)),
                summary.HealthFraction, Level(summary.HealthFraction, .5, .25)));
        bool powered = !summary.HasPower || summary.PowerState == PowerOperationalState.Powered;
        if (detail?.PowerGeneration > 0) fields.Add(new(HudText.Get("Crew.Generates"), $"{detail.PowerGeneration:0}", Level: CrewLevel.Ready));
        if (summary.HasPower)
            fields.Add(new(HudText.Get("Crew.Energy"), HudText.Get(summary.PowerState switch
            { PowerOperationalState.Powered => "Crew.Powered", PowerOperationalState.Brownout => "Crew.Brownout", _ => "Crew.NoPower" }) +
                (detail?.PowerDemand > 0 ? $" ({detail.PowerDemand:0})" : ""), Level: powered ? CrewLevel.Ready : summary.PowerState == PowerOperationalState.Brownout ? CrewLevel.Caution : CrewLevel.Warning));
        if (detail?.StockCapacity > 0)
        {
            double share = detail.Stock / detail.StockCapacity;
            fields.Add(new(HudText.Get("Crew.Stock"), Of((int)Math.Round(detail.Stock), (int)Math.Round(detail.StockCapacity)), share, share >= .98 ? CrewLevel.Caution : CrewLevel.Calm));
        }
        int waiting = snapshot.PlayerActions is not { } actions ? 0
            : actions.UnitProduction is { } factory && factory.Entity == summary.PrimaryEntity ? factory.Requests.Count
            : actions.Production is { } plant && plant.Entity == summary.PrimaryEntity ? plant.Requests.Count : 0;
        PlayerWorkSummary work = summary.Work;
        if (work.Kind is PlayerWorkKind.UnitProduction or PlayerWorkKind.Processing)
        {
            fields.Add(new(HudText.Get("Crew.Orders"), Number(waiting)));
            fields.Add(new(HudText.Get("Crew.Progress"), Percent(work.Progress), work.Progress));
        }
        if (work.LoadingQueue is { } trucks) fields.Add(new(HudText.Get("Crew.Trucks"), Number(trucks.WaitingCount), Level: trucks.ExitBlocked ? CrewLevel.Caution : CrewLevel.Calm));
        if (detail?.Weapon is { } weapon) fields.Add(new(HudText.Get("Crew.Range"), $"{weapon.MaximumRange:0} m"));

        var (status, level) = work.Kind switch
        {
            PlayerWorkKind.Construction => ($"{HudText.Get("Crew.UnderConstruction")}: {Percent(work.Progress)}", CrewLevel.Calm),
            _ when work.State == PlayerWorkState.Blocked => ($"{HudText.Get("BLOCKED")}: {HudText.State(work.BlockReason)}", CrewLevel.Caution),
            PlayerWorkKind.UnitProduction when work.State == PlayerWorkState.Running => ($"{HudText.Get("Crew.Producing")}: {HudText.Get(work.Activity)}", CrewLevel.Ready),
            PlayerWorkKind.Processing when work.State == PlayerWorkState.Running => (HudText.Get("Crew.Working"), CrewLevel.Ready),
            _ when !powered => summary.PowerState == PowerOperationalState.Brownout ? (HudText.Get("Crew.Brownout"), CrewLevel.Caution) : (HudText.Get("Crew.NoPower"), CrewLevel.Warning),
            PlayerWorkKind.UnitProduction or PlayerWorkKind.Processing => (HudText.Get("Crew.Idle"), CrewLevel.Calm),
            _ => (HudText.Get("Crew.Operational"), CrewLevel.Ready)
        };
        return new()
        {
            Title = HudText.Get(summary.Work.Kind == PlayerWorkKind.Construction ? work.Activity : summary.DisplayName),
            Symbol = summary.CommonBuildingId.IsSpecified ? MapSymbolCatalog.Building(summary.CommonBuildingId) : RtsUiIcon.CommandBuild,
            Building = summary.CommonBuildingId,
            Status = status,
            StatusLevel = level,
            Fields = fields,
            Detail = detail
        };
    }

    private static CrewDisplay Group(PresentationSnapshot snapshot, in PlayerSelectionSummary summary, IReadOnlyCollection<EntityId> selected)
    {
        var types = new Dictionary<UnitId, Sum>();
        int found = 0;
        if (snapshot.CombatGroups is { } members)
            foreach (EntityId entity in selected)
            {
                if (!members.TryGet(entity, out var member) || !member.Unit.IsSpecified) continue;
                found++;
                Sum sum = types.GetValueOrDefault(member.Unit) ?? (types[member.Unit] = new());
                sum.Count++;
                if (member.HasHealth) { sum.Health += member.HealthFraction; sum.Healths++; sum.Weakest = Math.Min(sum.Weakest, member.HealthFraction); }
                if (member.HasSupply)
                {
                    sum.Fuel += member.FuelFraction; sum.Supplied++;
                    if (member.HasFirePolicy || member.CombatEligible) { sum.Ammunition += member.AmmunitionFraction; sum.Armed++; }
                }
            }
        double weakest = types.Count == 0 ? 1 : types.Values.Min(static sum => sum.Weakest);
        var rows = types.OrderBy(static type => MapSymbolCatalog.Unit(type.Key)).ThenBy(static type => type.Key.Value).Select(type => new CrewRow(MapSymbolCatalog.Unit(type.Key), HudText.Get(NameOf(type.Key)), type.Value.Count,
            Mean(type.Value.Health, type.Value.Healths), Mean(type.Value.Ammunition, type.Value.Armed), Mean(type.Value.Fuel, type.Value.Supplied),
            type.Value.Weakest, weakest < 1 && type.Value.Weakest <= weakest)).ToList();
        int others = selected.Count - found;
        if (rows.Count == 0 && summary.CommonBuildingId.IsSpecified)
        {
            // Several buildings of one type.
            rows.Add(new(MapSymbolCatalog.Building(summary.CommonBuildingId), HudText.Get(summary.DisplayName), others, summary.HasHealth ? summary.HealthFraction : null, null, null, 1, false));
            others = 0;
        }
        if (rows.Count > MaximumRows)
        {
            // The last line counts the rest. The weakest type always keeps its row.
            CrewRow[] ranked = [.. rows.OrderByDescending(static row => row.HasWeakest).ThenByDescending(static row => row.Count).Take(MaximumRows - 1)];
            others += rows.Except(ranked).Sum(static row => row.Count);
            rows = [.. rows.Where(ranked.Contains)];
        }
        return new() { Title = $"{Number(selected.Count)} {HudText.Get("Crew.Selected")}", Symbol = RtsUiIcon.MinimapSelectedGroup, Rows = rows, Others = others };

        static double? Mean(double sum, int count) => count == 0 ? null : sum / count;
    }

    private sealed class Sum
    {
        internal int Count, Healths, Armed, Supplied;
        internal double Health, Ammunition, Fuel, Weakest = 1;
    }

    internal static string NameOf(UnitId unit) => Units.Value.TryGet(unit, out UnitDefinition? definition) ? definition.DisplayName : "";
    private static readonly Lazy<UnitDefinitionCatalog> Units = new(DirectorateContent.CreateUnitCatalog);

    private static string Order(in CombatGroupMemberReadModel member) => HudText.Get(
        member.Patrolling ? "Crew.OrderPatrol"
        : member.HasOrder && member.OrderStatus is not (CombatOrderStatus.Complete or CombatOrderStatus.Cancelled) && member.Order != CombatOrderKind.Stop ? "Crew.Order" + member.Order
        : member.HasMovementIntent ? "Crew.OrderMove" : "Crew.OrderNone");

    private static CrewLevel Level(double share, double caution, double warning) => share <= warning ? CrewLevel.Warning : share <= caution ? CrewLevel.Caution : CrewLevel.Calm;
    private static string Join(string first, string second) => first.Length == 0 ? second : first + "  " + second;

    private static string Number(double value)
    {
        Span<char> text = stackalloc char[24];
        return text[..ReadoutFormat.Amount(text, value, 0, HudText.Language)].ToString();
    }

    private static string Of(int value, int maximum) => Number(value) + " / " + Number(maximum);

    private static string Percent(double share)
    {
        Span<char> text = stackalloc char[16];
        return text[..ReadoutFormat.Percent(text, share, HudText.Language)].ToString();
    }

    private static string Seconds(double seconds)
    {
        Span<char> text = stackalloc char[16];
        return text[..ReadoutFormat.Amount(text, seconds, seconds < 10 ? 1 : 0, HudText.Language)].ToString() + " s";
    }
}
