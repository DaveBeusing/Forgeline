namespace ForgeLine.Presentation;

public static class RtsStrategicOverlayHudModel
{
    public const int SelectorButtonCount = 8;

    public static string Label(StrategicOverlayMode mode) => mode switch
    {
        StrategicOverlayMode.Logistics => "BELT / CARGO / FIELD",
        StrategicOverlayMode.Conveyors => "LOCAL CONVEYORS", StrategicOverlayMode.Cargo => "REGIONAL CARGO",
        StrategicOverlayMode.FieldLogistics => "FIELD SERVICE ORDERS", StrategicOverlayMode.Supply => "SUPPLY",
        StrategicOverlayMode.Sensors => "SENSORS", StrategicOverlayMode.Navigation => "NAVIGATION",
        StrategicOverlayMode.Power => "POWER", StrategicOverlayMode.Front => "FRONT LINE", StrategicOverlayMode.All => "ALL LAYERS", _ => "OVERLAYS OFF"
    };
    public static string Legend(StrategicOverlayMode mode) => mode switch
    {
        StrategicOverlayMode.Logistics => "LOG: FILTER / X BLOCK / ? UNKNOWN",
        StrategicOverlayMode.Conveyors => "LOG: NEXT / SOLID BELT / X BLOCK",
        StrategicOverlayMode.Cargo => "LOG: NEXT / DASH ROAD / RESV LOAD",
        StrategicOverlayMode.FieldLogistics => "LOG: NEXT / DOT ORDER / RATE N/A",
        StrategicOverlayMode.Supply => "! CRITICAL P PIN S SUP L LOW",
        StrategicOverlayMode.Sensors => "GREEN COVER / AMBER SCREEN / RANGES",
        StrategicOverlayMode.Navigation => "BOX SECTOR POINT PORTAL",
        StrategicOverlayMode.Power => "X OFF DIAMOND BROWNOUT",
        StrategicOverlayMode.Front => "S SAFE C FIGHT T THREAT L LOST",
        StrategicOverlayMode.All => "LOCAL STATES - LOAD N/A", _ => "F10 SITUATION MAP F11 MINIMAP"
    };
    public static bool IsCurrent(PresentationSnapshot? snapshot, StrategicOverlayMode mode) =>
        snapshot is { SessionId.IsSpecified: true, PlayerExperience: { } experience, StrategicOverlay: { } overlay } &&
        !experience.IsMatchComplete && experience.Tick == snapshot.Tick && overlay.Tick == snapshot.Tick &&
        overlay.Session == snapshot.SessionId && overlay.Player == experience.Player && overlay.RequestedMode == mode;

    public static StrategicOverlayMode ModeForButton(
        int index) =>
        index switch
        {
            0 =>
                StrategicOverlayMode.None,
            1 =>
                StrategicOverlayMode.Logistics,
            2 =>
                StrategicOverlayMode.Supply,
            3 =>
                StrategicOverlayMode.Sensors,
            4 =>
                StrategicOverlayMode.Navigation,
            5 =>
                StrategicOverlayMode.Power,
            6 =>
                StrategicOverlayMode.Front,
            7 =>
                StrategicOverlayMode.All,
            _ =>
                StrategicOverlayMode.None
        };

    public static string ResolveShortLabel(
        StrategicOverlayMode mode) =>
        mode switch
        {
            StrategicOverlayMode.Logistics =>
                "Layer.Transport",
            StrategicOverlayMode.Supply =>
                "Layer.Supply",
            StrategicOverlayMode.Sensors =>
                "Layer.Sight",
            StrategicOverlayMode.Navigation =>
                "Layer.Movement",
            StrategicOverlayMode.Power =>
                "Layer.Energy",
            StrategicOverlayMode.Front =>
                "Layer.Front",
            StrategicOverlayMode.All =>
                "Layer.All",
            _ =>
                "Layer.Off"
        };

    public static RtsUiIcon ResolveIcon(
        StrategicOverlayMode mode) =>
        mode switch
        {
            StrategicOverlayMode.Logistics =>
                RtsUiIcon.UnitLogistics,
            StrategicOverlayMode.Supply =>
                RtsUiIcon.CommandSupply,
            StrategicOverlayMode.Sensors =>
                RtsUiIcon.UnitReconnaissance,
            StrategicOverlayMode.Navigation =>
                RtsUiIcon.CommandMove,
            StrategicOverlayMode.Power =>
                RtsUiIcon.StatusPower,
            StrategicOverlayMode.Front =>
                RtsUiIcon.CommandAttack,
            StrategicOverlayMode.All =>
                RtsUiIcon.MinimapSelectedGroup,
            _ =>
                RtsUiIcon.CommandCancel
        };
}
