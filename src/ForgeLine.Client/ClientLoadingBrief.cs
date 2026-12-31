using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.Game;
using ForgeLine.Presentation;

namespace ForgeLine.Client;

/// <summary>What the loading screen tells besides its steps: the map and one unit with its numbers.</summary>
internal sealed record ClientLoadingBrief(bool Restores, string Place, Func<MapPreviewPicture?> Sheet, UnitDefinition Unit)
{
    private static readonly (UnitId Unit, string Fact)[] Facts =
    [
        (UnitIds.RifleSquad, "It holds woods and houses well. In the open it needs cover from tanks."),
        (UnitIds.CombatEngineer, "They repair vehicles and buildings and open the way through obstacles."),
        (UnitIds.ScoutVehicle, "It sees far and drives fast. Send it ahead before the tanks follow."),
        (UnitIds.MainBattleTank, "Its front takes much more than its sides and its rear. Turn it toward the enemy."),
        (UnitIds.MobileArtillery, "It shoots farther than it sees. Another unit has to find the target."),
        (UnitIds.SupplyTruck, "It brings fuel and ammunition to the front. Without it an attack stops."),
        (UnitIds.AntiTankTeam, "It waits for tanks from an ambush. Its first missile often decides."),
        (UnitIds.MortarTeam, "It fires over hills and houses, but it has to set up first."),
        (UnitIds.AirDefenceTeam, "It waits in woods and houses for helicopters. It needs two seconds to lock on."),
        (UnitIds.AirDefenceLauncher, "It fires only while it stands and its radar works. Aircraft hear the radar from far away.")
    ];

    /// <param name="request">The match that starts.</param>
    /// <param name="sheets">The sheets of the menus, if there was a menu.</param>
    /// <param name="turn">Counts the matches, so that each shows another unit.</param>
    internal static ClientLoadingBrief For(ClientSessionRequest request, ClientMapSheets? sheets, int turn)
    {
        var save = request.Kind == ClientSessionRequestKind.LoadGame ? request.Save : null;
        string? key = save is { } entry ? entry.CompositionKey : request.ScenarioKey, manifest = save is { } saved ? saved.ManifestSha256 : request.GeneratedManifestSha256;
        return new(save is not null, save?.Place ?? ClientSaveCatalog.PlaceOf(request.ScenarioKey, manifest is not null), () => sheets?.Find(key, manifest),
            DirectorateContent.CreateUnitCatalog()[Facts[Math.Abs(turn) % Facts.Length].Unit]);
    }

    internal FrontendPanelView Panel()
    {
        MapPreviewPicture? map = Sheet();
        return new("MAP", Place, [
            new("Unit", Unit.DisplayName),
            new("Speed", FormattableString.Invariant($"{Unit.Movement.MaximumSpeed * 3.6f:0} km/h")),
            new("Production", $"{Unit.ProductionTicks / FixedTickClock.DefaultTicksPerSecond} s"),
            new(string.Empty, Facts.First(item => item.Unit == Unit.Id).Fact)], map is null ? null : new(map, string.Empty, []));
    }
}
