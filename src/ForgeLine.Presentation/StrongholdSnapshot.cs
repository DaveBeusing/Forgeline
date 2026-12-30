using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>A building that infantry can enter.</summary>
public sealed record StrongholdView(GarrisonPlace Place, Stronghold Building);

/// <summary>Squads that the player knows in a building.</summary>
/// <param name="IsContested">The squads fight each other inside.</param>
public readonly record struct StrongholdOccupants(StrongholdView View, int Own, int Enemies, bool IsContested = false);

/// <summary>A squad as the rules of a fight inside a building see it.</summary>
/// <param name="Place">The building that it is in. Invalid outside.</param>
public readonly record struct StrongholdFighter(CloseCombatant Squad, GarrisonPlace Place, bool Own);

/// <summary>What the player can expect of an assault.</summary>
/// <param name="Chance">Share of the assaults that succeed against the enemies that the player knows.</param>
/// <param name="MayBeMore">The building has room for squads that the player has not identified.</param>
public readonly record struct AssaultOutlook(double Chance, bool MayBeMore);

/// <summary>
/// All buildings that the infantry of the player can enter, and who is inside as far as the player knows it. Enemies only
/// count while they are identified.
/// </summary>
public sealed record StrongholdSnapshot(IReadOnlyList<StrongholdView> Places, IReadOnlyList<StrongholdOccupants> Occupied)
{
    // Before Empty, which needs it.
    private static readonly Dictionary<EntityId, StrongholdFighter> NoFighters = [];
    public static StrongholdSnapshot Empty { get; } = new([], []);

    /// <summary>The own infantry and the known enemies in buildings. Empty while no enemy is known in a building.</summary>
    public IReadOnlyDictionary<EntityId, StrongholdFighter> Fighters { get; init; } = NoFighters;
    private static readonly Vector4 OwnColor = new(.45f, .92f, .68f, .95f), EnemyColor = new(1, .42f, .32f, .95f), FullColor = new(.95f, .8f, .4f, .95f);

    public StrongholdOccupants OccupantsOf(StrongholdView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        foreach (StrongholdOccupants item in Occupied) if (item.View.Place == view.Place) return item;
        return new(view, 0, 0);
    }

    /// <summary>What an assault of these units on the building promises, or nothing if no enemy is known there.</summary>
    public AssaultOutlook? ExpectAssault(StrongholdView view, IEnumerable<EntityId> units)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(units);
        CloseCombatant[] defenders = [.. Fighters.Where(item => !item.Value.Own && item.Value.Place == view.Place).OrderBy(item => item.Key.Index).Select(item => item.Value.Squad)];
        if (defenders.Length == 0) return null;
        CloseCombatant[] attackers = [.. units.Where(Fighters.ContainsKey).Select(unit => Fighters[unit]).Where(fighter => fighter.Own).Select(fighter => fighter.Squad)
            .OrderByDescending(squad => squad.Health * squad.Readiness)];
        if (attackers.Length == 0) return null;
        return new(CloseCombatRules.Estimate(attackers, defenders, view.Building.Capacity), defenders.Length < view.Building.Capacity);
    }

    /// <summary>The first building under the pointer that is not behind a hill.</summary>
    public StrongholdView? Pick(RtsCamera camera, Vector2 cursor, int width, int height, Vector3? ground)
    {
        ArgumentNullException.ThrowIfNull(camera);
        CameraRay ray = camera.ScreenPointToWorldRay(cursor, width, height);
        const float reach = 4_000;
        // The ground plane is only an estimate, so a building may begin a little behind it.
        float nearest = ground is { } place ? (Vector3.Distance(ray.Origin, place) + 15) / reach : 1;
        StrongholdView? found = null;
        Vector3 end = ray.Origin + ray.Direction * reach;
        foreach (StrongholdView view in Places)
            if (view.Building.Walls.TryEnter(ray.Origin, end, out float entry) && entry < nearest) (nearest, found) = (entry, view);
        return found;
    }

    /// <summary>A badge with the places above every building with known squads, and the outline of the one that a click would enter.</summary>
    public void Draw(DebugDraw draw, StrongholdView? hovered, AssaultOutlook? outlook = null)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (StrongholdOccupants item in Occupied)
            if (item.View.Place != hovered?.Place) draw.Label(Roof(item.View), Caption(item, false), item.Enemies > 0 ? EnemyColor : OwnColor);
        if (hovered is null) return;
        StrongholdOccupants inside = OccupantsOf(hovered);
        Vector4 color = outlook is { Chance: >= Favourable } ? OwnColor : outlook is { Chance: > Risky } ? FullColor : inside.Enemies > 0 ? EnemyColor : inside.Own >= hovered.Building.Capacity ? FullColor : OwnColor;
        draw.Label(Roof(hovered), Caption(inside, true, outlook), color);
        SolidBox walls = hovered.Building.Walls;
        Vector2 across = walls.Across * (walls.Half.X + .3f), ahead = walls.Ahead * (walls.Half.Y + .3f);
        Span<Vector3> corners = [At(across + ahead), At(across - ahead), At(-across - ahead), At(ahead - across)];
        for (int i = 0; i < 4; i++)
        {
            draw.Line(corners[i], corners[(i + 1) % 4], color);
            draw.Line(corners[i], corners[i] with { Y = walls.Bottom + SettlementCatalog.FoundationMillimeters * .001f }, color);
        }

        Vector3 At(Vector2 way) => new(walls.Middle.X + way.X, walls.Top + .3f, walls.Middle.Y + way.Y);
    }

    private const double Favourable = .65, Risky = .35;

    internal static string Caption(in StrongholdOccupants item, bool offers, AssaultOutlook? outlook = null)
    {
        int capacity = item.View.Building.Capacity;
        if (item.IsContested) return "FIGHT INSIDE";
        if (outlook is { } expected && item.Enemies > 0)
            return string.Create(CultureInfo.InvariantCulture, $"ASSAULT {(expected.Chance >= Favourable ? "FAVOURABLE" : expected.Chance > Risky ? "EVEN" : "RISKY")} {expected.Chance * 100:0} %{(expected.MayBeMore ? ", MAY BE MORE" : "")}");
        if (item.Enemies > 0) return string.Create(CultureInfo.InvariantCulture, $"ENEMY SQUADS {item.Enemies}");
        if (!offers) return string.Create(CultureInfo.InvariantCulture, $"SQUADS {item.Own}/{capacity}");
        return item.Own >= capacity ? string.Create(CultureInfo.InvariantCulture, $"FULL {item.Own}/{capacity}")
            : string.Create(CultureInfo.InvariantCulture, $"ENTER {item.Own}/{capacity}");
    }

    private static Vector3 Roof(StrongholdView view) => new(view.Building.Walls.Middle.X, view.Building.Walls.Top + 2.5f, view.Building.Walls.Middle.Y);
}

/// <summary>Collects the buildings for the snapshot. The list of houses stays the same until one of them collapses.</summary>
internal sealed class StrongholdCapture
{
    private int[]? _collapsed;
    private StrongholdView[] _houses = [];
    private List<StrongholdView> _own = [];
    private StrongholdSnapshot _last = StrongholdSnapshot.Empty;

    internal StrongholdSnapshot Capture(EntityRegistry entities, GarrisonSystem garrisons, PlayerId player, int[] collapsed, Func<EntityId, bool> isVisible)
    {
        bool changed = !ReferenceEquals(_collapsed, collapsed);
        if (changed)
        {
            _collapsed = collapsed;
            _houses = [.. garrisons.Houses.Where(house => !collapsed.Contains(house)).Order()
                .Select(house => garrisons.TryDescribe(entities, GarrisonPlace.OfHouse(house), out Stronghold home) ? new StrongholdView(GarrisonPlace.OfHouse(house), home) : null)
                .OfType<StrongholdView>()];
        }
        var own = new List<StrongholdView>();
        foreach (EntityId entity in entities.Query<CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
            if (entities.TryGetComponent(entity, out ControllableEntity control) && control.Owner == player &&
                garrisons.TryDescribe(entities, GarrisonPlace.OfBuilding(entity), out Stronghold home)) own.Add(new(GarrisonPlace.OfBuilding(entity), home));
        if (!own.SequenceEqual(_own)) (_own, changed) = (own, true);
        IReadOnlyList<StrongholdView> places = changed ? [.. _houses, .. _own] : _last.Places;

        List<StrongholdOccupants>? occupied = null;
        foreach (EntityId squad in entities.Query<Garrison>(QueryIterationOrder.StableByEntityIndex))
        {
            GarrisonPlace place = entities.GetComponent<Garrison>(squad).Place;
            bool mine = entities.TryGetComponent(squad, out ControllableEntity control) && control.Owner == player;
            if (!mine && !isVisible(squad)) continue;
            occupied ??= [];
            int index = occupied.FindIndex(item => item.View.Place == place);
            if (index < 0)
            {
                if (places.FirstOrDefault(item => item.Place == place) is not { } view)
                {
                    // An enemy sits in his own building, which this player cannot enter.
                    if (!garrisons.TryDescribe(entities, place, out Stronghold home)) continue;
                    view = new(place, home);
                }
                index = occupied.Count;
                occupied.Add(new(view, 0, 0));
            }
            StrongholdOccupants known = occupied[index] with { IsContested = entities.HasComponent<CloseCombat>(squad) };
            occupied[index] = mine ? known with { Own = known.Own + 1 } : known with { Enemies = known.Enemies + 1 };
        }
        IReadOnlyDictionary<EntityId, StrongholdFighter> fighters = StrongholdSnapshot.Empty.Fighters;
        if (occupied?.Exists(static item => item.Enemies > 0) == true)
        {
            var found = new Dictionary<EntityId, StrongholdFighter>();
            foreach (EntityId unit in entities.Query<ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
            {
                bool mine = entities.GetComponent<ControllableEntity>(unit).Owner == player, inside = entities.TryGetComponent(unit, out Garrison garrison);
                if (GarrisonRules.CanEnter(entities, unit) && (mine || inside && isVisible(unit))) found.Add(unit, new(GarrisonSystem.DescribeFighter(entities, unit), garrison.Place, mine));
            }
            fighters = found;
        }
        if (!changed && fighters.Count == 0 && _last.Fighters.Count == 0 && (occupied?.Count ?? 0) == _last.Occupied.Count && (occupied is null || occupied.SequenceEqual(_last.Occupied))) return _last;
        return _last = new(places, occupied is null ? [] : occupied) { Fighters = fighters };
    }
}
