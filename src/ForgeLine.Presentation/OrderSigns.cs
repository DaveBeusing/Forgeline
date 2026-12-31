using ForgeLine.Input;

namespace ForgeLine.Presentation;

/// <summary>Signs of orders, menus and controls. The shapes come from build/Author-MapSymbols.py.</summary>
public enum OrderSign : byte
{
    None = 0,
    Attack, AttackMove, Move, Stop, Hold, Retreat, FireMission, CeaseFire, Recover, Repair, HoldFire, ReturnFire, FireAtWill, Suppress, Cover, Exact,
    Smoke, SmokeRetreat, SmokeRounds, SmokeAuto, SmokeOrder, AdvanceFast, AdvanceBalanced, AdvanceCareful, Board, Unload, UnloadSmoke, Reinforce,
    Combat, Build, Process, Units, Transport, Supply, Technology,
    Back, Next, Previous, Close, Remove, Settings, More, Less, Priority, Repeat, Automatic, Limits, Apply, Pause, Resume, List, Split, Select, Formation, Lock, Time,
    Protect, AirOnly, HoldForAir, CrewsFirst, SpecialistsFirst, NearestFirst, BringTo,
    Drone, DroneCircle, DroneBack, FlyLow, FlyHigh, Jam, JamOff, Hunt,
    LiftLand, LiftRope, LiftPickUp, LiftPressOn, LiftBreakOff,
    CargoAmmunition, CargoFuel, CargoReplacements, CargoMaterials, CargoOnce, CargoRoute, CargoFirst, CargoLater, CargoLimit,
    GunshipCrew, GunshipMissiles, GunshipRockets, GunshipGun, GunshipHover, GunshipRun,
    FlightStrike, FlightRun, FlightPatrol, FlightEscort,
    LoadBombs, LoadClusters, LoadRockets
}

internal static class OrderSigns
{
    private static readonly string[][] Ids = [.. Enum.GetNames<OrderSign>().Select(name => new[] { 24, 32, 48 }
        .Select(size => $"ui.symbol.directorate.order_{FileName(name)}.p{size}").ToArray())];

    internal static IEnumerable<string> RequiredSprites => Ids.Skip(1).SelectMany(ids => ids);
    internal static string Id(OrderSign sign, float pixels) => Ids[(int)sign][pixels <= 27 ? 0 : pixels <= 38 ? 1 : 2];
    internal static string FileName(string name) => string.Concat(name.Select((letter, index) =>
        char.IsUpper(letter) ? (index > 0 ? "_" : "") + char.ToLowerInvariant(letter) : letter.ToString()));

    internal static OrderSign Mode(PlayerActionPanelMode mode) => mode switch
    {
        PlayerActionPanelMode.Construction => OrderSign.Build,
        PlayerActionPanelMode.Production => OrderSign.Process,
        PlayerActionPanelMode.UnitProduction => OrderSign.Units,
        PlayerActionPanelMode.Logistics => OrderSign.Transport,
        PlayerActionPanelMode.Supply => OrderSign.Supply,
        PlayerActionPanelMode.Technology => OrderSign.Technology,
        _ => OrderSign.Combat
    };

    /// <summary>The orders of the combat menu have the same places as in <see cref="PlayerActionDockHudModel.ResolveItemTitle"/>.</summary>
    internal static OrderSign Tactical(int index) => index switch
    {
        0 => OrderSign.Attack, 1 => OrderSign.AttackMove, 2 => OrderSign.Stop, 3 => OrderSign.Hold, 4 => OrderSign.Retreat, 5 => OrderSign.FireMission,
        6 => OrderSign.CeaseFire, 7 => OrderSign.Recover, 8 => OrderSign.HoldFire, 9 => OrderSign.ReturnFire, 10 => OrderSign.FireAtWill, 11 => OrderSign.Suppress,
        12 => OrderSign.Cover, 13 => OrderSign.Exact, 14 => OrderSign.Smoke, 15 => OrderSign.SmokeRetreat, 16 => OrderSign.SmokeRounds,
        17 => OrderSign.AdvanceFast, 18 => OrderSign.AdvanceBalanced, 19 => OrderSign.AdvanceCareful, 20 => OrderSign.SmokeAuto, 21 => OrderSign.SmokeOrder,
        22 => OrderSign.Board, 23 => OrderSign.Unload, 24 => OrderSign.UnloadSmoke, 25 => OrderSign.Reinforce,
        26 => OrderSign.Protect, 27 => OrderSign.AirOnly, 28 => OrderSign.HoldForAir, 29 => OrderSign.CrewsFirst, 30 => OrderSign.SpecialistsFirst,
        31 => OrderSign.NearestFirst, 32 => OrderSign.BringTo, 33 => OrderSign.Drone, 34 => OrderSign.DroneCircle, 35 => OrderSign.DroneBack,
        36 => OrderSign.FlyLow, 37 => OrderSign.FlyHigh, 38 => OrderSign.Jam, 39 => OrderSign.JamOff, 40 => OrderSign.Hunt,
        41 => OrderSign.LiftLand, 42 => OrderSign.LiftRope, 43 => OrderSign.LiftPickUp, 44 => OrderSign.LiftPressOn, 45 => OrderSign.LiftBreakOff,
        46 => OrderSign.CargoAmmunition, 47 => OrderSign.CargoFuel, 48 => OrderSign.CargoReplacements, 49 => OrderSign.CargoMaterials, 50 => OrderSign.CargoOnce, 51 => OrderSign.CargoRoute,
        52 => OrderSign.CargoFirst, 53 => OrderSign.CargoLater, 54 => OrderSign.CargoLimit,
        55 => OrderSign.GunshipCrew, 56 => OrderSign.GunshipMissiles, 57 => OrderSign.GunshipRockets, 58 => OrderSign.GunshipGun, 59 => OrderSign.GunshipHover, 60 => OrderSign.GunshipRun,
        61 => OrderSign.FlightStrike, 62 => OrderSign.FlightRun, 63 => OrderSign.FlightPatrol, 64 => OrderSign.FlightEscort,
        65 => OrderSign.LoadBombs, 66 => OrderSign.LoadClusters, 67 => OrderSign.LoadRockets, _ => OrderSign.None
    };

    /// <summary>The sign of a menu entry, or none if the entry has a picture of its own, such as a building or a unit.</summary>
    internal static OrderSign Item(PlayerActionPanelMode mode, int index, PlayerActionSnapshot? actions) => mode switch
    {
        PlayerActionPanelMode.Tactical => Tactical(index),
        PlayerActionPanelMode.Supply => index switch { 0 or 1 => OrderSign.Automatic, _ => OrderSign.Supply },
        PlayerActionPanelMode.Production when actions?.Production is { } plant => index < plant.QueueRecipes.Count ? OrderSign.Process
            : index - plant.QueueRecipes.Count < plant.Requests.Count && plant.Requests[index - plant.QueueRecipes.Count].Paused ? OrderSign.Resume : OrderSign.Pause,
        PlayerActionPanelMode.UnitProduction when actions?.UnitProduction is { } factory && index >= factory.Units.Count => OrderSign.List,
        PlayerActionPanelMode.Logistics when actions?.BridgeRepairs.Count > 0 => OrderSign.Repair,
        PlayerActionPanelMode.Logistics when actions?.ConveyorRouting is not null => OrderSign.Split,
        PlayerActionPanelMode.Logistics when actions?.Logistics is { } logistics && index >= logistics.Policies.Count =>
            index >= logistics.OrderStartIndex ? OrderSign.Transport : OrderSign.List,
        PlayerActionPanelMode.Technology => OrderSign.Technology,
        _ => OrderSign.None
    };

    internal static OrderSign Navigation(ActionRingNavigation navigation) => navigation switch
    {
        ActionRingNavigation.Group => OrderSign.Select,
        ActionRingNavigation.Back => OrderSign.Back,
        ActionRingNavigation.Close => OrderSign.Close,
        ActionRingNavigation.Next or ActionRingNavigation.NextItem => OrderSign.Next,
        ActionRingNavigation.Previous => OrderSign.Previous,
        ActionRingNavigation.Parameters => OrderSign.Settings,
        _ => OrderSign.None
    };

    internal static OrderSign Control(PlayerActionDockControlKind control, PlayerActionPanelMode mode) => control switch
    {
        PlayerActionDockControlKind.Activate => OrderSign.Apply,
        PlayerActionDockControlKind.Cancel => OrderSign.Remove,
        PlayerActionDockControlKind.CyclePrimary => OrderSign.Priority,
        PlayerActionDockControlKind.CycleSecondary => mode switch
        {
            PlayerActionPanelMode.Production => OrderSign.Repeat,
            PlayerActionPanelMode.Supply => OrderSign.Automatic,
            _ => OrderSign.Limits
        },
        PlayerActionDockControlKind.Decrease or PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.DecreaseMaximum => OrderSign.Less,
        PlayerActionDockControlKind.Increase or PlayerActionDockControlKind.IncreaseMinimum or PlayerActionDockControlKind.IncreaseMaximum => OrderSign.More,
        _ => OrderSign.None
    };

    /// <summary>Entries 0 to 7 of the group menu filter the selection, the others act on it.</summary>
    internal static OrderSign Group(int control) => control switch { 8 => OrderSign.Repair, 9 => OrderSign.Supply, 10 => OrderSign.Formation, _ => OrderSign.Select };
}
