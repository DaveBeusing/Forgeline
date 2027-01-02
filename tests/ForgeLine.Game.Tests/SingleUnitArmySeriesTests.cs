using System.Globalization;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using Xunit;
using static ForgeLine.Game.Tests.OpponentForceMixTests;

namespace ForgeLine.Game.Tests;

/// <summary>
/// Whole matches of a scripted player with only one kind of unit against an opponent, for the numbers in the documentation. They run only on demand.
/// The script gets new units for the same material that the opponent has spent on its own, and its units never run out of fuel or ammunition.
/// So it does better than a player could, and a kind of unit that does not win here does not win alone anywhere.
/// </summary>
public sealed class SingleUnitArmySeriesTests
{
    private const int DecisionTicks = 100;
    private const float HomeMeters = 450, NearMeters = 60;

    /// <summary>
    /// <c>FORGELINE_SINGLE_UNIT</c> names the unit and the seeds, such as <c>light_tank:0-39</c>. The result goes to <c>FORGELINE_SINGLE_UNIT_OUTPUT</c>.
    /// </summary>
    [Fact]
    public void AnArmyOfOneKindOfUnitMeetsAnOpponent()
    {
        if (Environment.GetEnvironmentVariable("FORGELINE_SINGLE_UNIT") is not { Length: > 0 } wanted) { Assert.Skip("Set FORGELINE_SINGLE_UNIT to a unit and seeds, for example light_tank:0-39."); return; }
        string output = Environment.GetEnvironmentVariable("FORGELINE_SINGLE_UNIT_OUTPUT")!;
        ulong limit = ulong.Parse(Environment.GetEnvironmentVariable("FORGELINE_SINGLE_UNIT_TICKS") ?? "120000", CultureInfo.InvariantCulture);
        var level = Enum.Parse<OpponentDifficultyId>(Environment.GetEnvironmentVariable("FORGELINE_SINGLE_UNIT_LEVEL") ?? "Standard", true);
        string[] parts = wanted.Split(':');
        int[] ends = [.. parts[1].Split('-').Select(int.Parse)];
        for (int seed = ends[0]; seed <= ends[^1]; seed++) File.AppendAllText(output, Play(parts[0], seed, limit, level) + Environment.NewLine);
    }

    /// <summary>A short match, so that the script above keeps working.</summary>
    [Fact]
    public void TheScriptBuildsAnArmyAndAttacks() =>
        Assert.Matches("winner=.* made=[1-9]", Play("rifle_squad", 1, 14_000, OpponentDifficultyId.Standard));

    private static string Play(string name, int seed, ulong limit, OpponentDifficultyId level)
    {
        // The sides change every four matches, so that every commander plays on both.
        bool east = seed / 4 % 2 == 1;
        PlayerId me = new(east ? 1UL : 2UL), opponent = new(east ? 2UL : 1UL);
        MatchRuntimeSettings settings = CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, (ulong)seed);
        settings = settings with { Scenario = OpponentDifficultyProfiles.Apply(settings.Scenario, new Dictionary<ulong, OpponentDifficultyId> { [opponent.Value] = level }) };
        var configurations = new Dictionary<ulong, SkirmishOpponentConfiguration>(settings.Scenario.OpponentConfigurations);
        configurations[opponent.Value] = OpponentCommanders.Lead(configurations[opponent.Value], (OpponentCommanderId)(1 + seed % 4));
        settings = settings with { Scenario = settings.Scenario with { OpponentConfigurations = configurations }, Participants = CentralDivideScenario.CreateDefaultParticipants(!east, east) };
        using MatchRuntime match = MatchRuntime.Create(settings, TestContext.Current.CancellationToken);
        var script = new Script(match, match.Services.UnitDefinitions.Definitions.Single(unit => unit.Key.EndsWith("." + name, StringComparison.Ordinal)), me, opponent, seed);
        while (!match.GetMatchState().IsTerminal && match.Simulation.CurrentTick.Value < limit)
        {
            match.Simulation.RunTicks(DecisionTicks, TestContext.Current.CancellationToken);
            script.Decide();
        }

        MatchState state = match.GetMatchState();
        string winner = !state.IsTerminal ? "none" : state.Winner == me ? "script" : "opponent";
        return string.Create(CultureInfo.InvariantCulture, $"{name} {seed} winner={winner} tick={match.Simulation.CurrentTick.Value} {script.Report()}");
    }

    private sealed class Script
    {
        private readonly MatchRuntime _match;
        private readonly UnitDefinition _kind;
        private readonly PlayerId _me, _opponent;
        private readonly Vector3 _home, _foe;
        private readonly Random _random;
        private readonly Dictionary<EntityId, double> _spent = [];
        private readonly HashSet<EntityId> _first = [];
        private readonly List<EntityId> _army = [], _sites = [];
        private readonly List<(Vector3 Place, ulong Until)> _visited = [];
        private readonly double _price;
        private readonly float _lateral;
        private readonly UnitDefinition _full;
        private double _preparation, _wave;
        private bool _attacks;
        private int _made, _waves;
        private Vector3 _target;

        internal Script(MatchRuntime match, UnitDefinition kind, PlayerId me, PlayerId opponent, int seed)
        {
            (_match, _kind, _me, _opponent, _random) = (match, kind, me, opponent, new Random(seed * 7919));
            (_home, _foe) = (Home(match, me), Home(match, opponent));
            _price = Price(kind);
            // Every match begins its attacks with another strength and from another side, otherwise matches with the same commander would be the same.
            _wave = 900 + _random.NextDouble() * 700;
            _lateral = (float)(_random.NextDouble() * 2 - 1) * 160;
            _full = kind with { InitialFuelFraction = 1, InitialAmmunitionFraction = 1 };
            foreach (EntityId unit in Entities.Query<UnitIdentity, ControllableEntity>()) _first.Add(unit);
            foreach (TechnologyDefinition technology in Needed(kind))
            {
                _preparation += technology.Costs.Sum(static cost => cost.Quantity);
                Entities.AddComponent(Entities.CreateEntity(), new CompletedTechnology(me, technology.Id, SimulationTick.Zero));
                foreach (TechnologyCapabilityId capability in technology.Unlocks) Entities.AddComponent(Entities.CreateEntity(), new TechnologyCapabilityUnlock(me, capability, technology.Id, SimulationTick.Zero));
            }
            BuildingId building = kind.RequiredProductionCapability switch
            {
                UnitProductionCapability.Air => BuildingIds.Helipad,
                UnitProductionCapability.Runway => BuildingIds.Airfield,
                _ => default
            };
            if (building == default) return;
            for (int i = 0; i < 2; i++) Build(match.Services.BuildingDefinitions[building]);
        }

        private EntityRegistry Entities => _match.Simulation.Entities;
        private SimulationTick Now => _match.Simulation.CurrentTick;

        internal string Report() => string.Create(CultureInfo.InvariantCulture, $"made={_made} left={_army.Count} waves={_waves} spent={_spent.Values.Sum():0}");

        internal void Decide()
        {
            foreach (EntityId unit in Entities.Query<UnitIdentity, ControllableEntity>(QueryIterationOrder.StableByEntityIndex))
                if (Entities.GetComponent<ControllableEntity>(unit).Owner == _opponent && !_first.Contains(unit)) _spent.TryAdd(unit, Price(_match.Services.UnitDefinitions[Entities.GetComponent<UnitIdentity>(unit).UnitId]));
            _army.RemoveAll(unit => !Entities.IsAlive(unit) || Entities.TryGetComponent(unit, out HealthState health) && health.IsDepleted);
            bool ready = _sites.Count == 0 || Entities.GetComponentCount<Helipad>() + Entities.GetComponentCount<Airfield>() > 0;
            while (ready && _spent.Values.Sum() >= _preparation + (_made + 1) * _price && _army.Count < 60) Recruit();
            if (Now.Value % 400 == 0) Supply();
            if (_army.Count == 0) { _attacks = false; return; }

            IntelligenceContact[] known = [.. _match.Intelligence.CaptureContacts(new((uint)_me.Value)).Where(contact => !contact.IsAir && contact.IsIdentified && !SkirmishOpponentSystem.IsIgnoredIdentity(contact.IdentityKey))];
            Vector3 middle = _army.Aggregate(Vector3.Zero, (sum, unit) => sum + Place(unit)) / _army.Count;
            IntelligenceContact[] near = [.. known.Where(contact => contact.IsCurrent && Flat(contact.LastKnownPosition, _home) < HomeMeters).OrderBy(contact => Flat(contact.LastKnownPosition, _home))];
            if (near.Length > 0) { Order(near[0].LastKnownPosition, near); return; }
            if (!_attacks)
            {
                if (_army.Count * _price < _wave) return;
                (_attacks, _wave) = (true, Math.Min(_wave + 400, 4_000));
                _waves++;
            }

            // What is in sight comes first, then the nearest known place where nobody has looked lately, then the base.
            _visited.RemoveAll(item => item.Until < Now.Value);
            IntelligenceContact[] seen = [.. known.Where(static contact => contact.IsCurrent).OrderBy(contact => Flat(contact.LastKnownPosition, middle))];
            foreach (IntelligenceContact contact in known) if (!contact.IsCurrent && Flat(contact.LastKnownPosition, middle) < NearMeters) _visited.Add((contact.LastKnownPosition, Now.Value + 6_000));
            _target = seen.Length > 0 && Flat(seen[0].LastKnownPosition, middle) < 500 ? seen[0].LastKnownPosition :
                known.Where(contact => !_visited.Exists(item => Flat(item.Place, contact.LastKnownPosition) < NearMeters)).OrderBy(contact => Flat(contact.LastKnownPosition, middle)).Select(static contact => (Vector3?)contact.LastKnownPosition).FirstOrDefault() ?? _foe;
            Order(_target, seen);
        }

        private void Order(Vector3 target, IntelligenceContact[] seen)
        {
            if (_kind.RequiredProductionCapability == UnitProductionCapability.Runway) { Fly(target); return; }
            if (_kind.ArtilleryWeaponId != default) { Shell(target, seen); return; }
            // An order every five seconds would stop the units again and again, so only those without one or with another target get it.
            EntityId[] free = [.. _army.Where(unit => !Entities.TryGetComponent(unit, out CombatOrderState order) || order.Kind != CombatOrderKind.AttackMove || !order.HasDestination || Flat(order.Destination, target) > NearMeters * 2)];
            if (free.Length > 0) Submit(new AttackMoveCommand(_me, free, target, Now));
        }

        private void Shell(Vector3 target, IntelligenceContact[] seen)
        {
            ArtilleryWeaponDefinition gun = _match.Services.ArtilleryWeapons.GetRequired(_kind.ArtilleryWeaponId);
            var drive = new List<EntityId>();
            foreach (EntityId unit in _army)
            {
                Vector3 place = Place(unit);
                if (Entities.TryGetComponent(unit, out FireMissionState mission) && mission.Status is not (FireMissionStatus.Complete or FireMissionStatus.Cancelled)) continue;
                // It also shells the places of buildings that it has seen before.
                Vector3? aim = seen.Select(static contact => (Vector3?)contact.LastKnownPosition).Append(Flat(_target, _foe) < 1 && _attacks ? _foe : null)
                    .FirstOrDefault(spot => spot is { } known && Flat(known, place) < gun.MaximumRangeMeters * .95f && Flat(known, place) > gun.MinimumRangeMeters);
                if (aim is { } hit) Submit(new FireMissionCommand(_me, [unit], hit, 4, Now));
                else drive.Add(unit);
            }

            EntityId[] free = [.. drive.Where(unit => !Entities.TryGetComponent(unit, out MovementOrder order) || Flat(order.WorldTarget, target) > NearMeters * 2)];
            if (free.Length > 0) Submit(new MoveEntitiesCommand(_me, free, target, Now));
        }

        private void Fly(Vector3 target)
        {
            EntityId[] free = [.. _army.Where(unit => Entities.TryGetComponent(unit, out Aircraft aircraft) && aircraft.Step == AircraftStep.Ready && !Entities.HasComponent<FlightMember>(unit))];
            if (free.Length > 0) Submit(new MoveEntitiesCommand(_me, free, target, Now, shape: new MoveShape { Flight = FlightOrderKind.Strike }));
        }

        private void Recruit()
        {
            Vector3 place = _home + new Vector3((_made % 6 - 2.5f) * 12 + _lateral, 0, _home.X > _foe.X ? 40 : -40);
            _army.Add(_match.UnitFactory.Create(_full, place with { Y = _match.Terrain.TrySampleHeight(place.X, place.Z, out float height) ? height : place.Y }, _me));
            _made++;
        }

        private void Supply()
        {
            foreach (EntityId unit in _army)
            {
                if (Entities.TryGetComponent(unit, out UnitFuelState fuel)) Fill(fuel.InventoryId, ResourceIds.Fuel, _kind.FuelCapacity);
                if (Entities.TryGetComponent(unit, out AmmunitionState ammunition) && _kind.Flight is null) Fill(ammunition.InventoryId, ResourceIds.Ammunition, _kind.AmmunitionCapacity);
            }

            foreach (EntityId pad in Entities.Query<Helipad>(QueryIterationOrder.StableByEntityIndex)) Stock(Entities.GetComponent<Helipad>(pad).InventoryId);
            foreach (EntityId field in Entities.Query<Airfield>(QueryIterationOrder.StableByEntityIndex)) Stock(Entities.GetComponent<Airfield>(field).InventoryId);

            void Stock(InventoryId inventory)
            {
                foreach (ResourceId resource in new[] { ResourceIds.Fuel, ResourceIds.Ammunition }) Fill(inventory, resource, 400);
            }
        }

        private void Fill(InventoryId inventory, ResourceId resource, double capacity)
        {
            double missing = capacity - _match.Inventories.GetQuantity(inventory, resource);
            if (missing > 0) _match.Inventories.Add(inventory, resource, missing);
        }

        private void Build(BuildingDefinition building)
        {
            InventoryId store = Entities.GetComponent<InventoryStorage>(_match.GetBase(_me).CommandCore).InventoryId;
            foreach (BuildingResourceCost cost in building.Costs) { _match.Inventories.Add(store, cost.ResourceId, cost.Quantity); _preparation += cost.Quantity; }
            for (int distance = 60; distance < 420; distance += 20)
                for (int step = 0; step < 16; step++)
                {
                    Vector3 place = ConstructionGrid.Snap(_home + new Vector3(MathF.Cos(step * MathF.PI / 8), 0, MathF.Sin(step * MathF.PI / 8)) * distance, building, BuildingOrientation.North);
                    if (!_match.Services.BuildingPlacement.Evaluate(Entities, _me, building.Id, place, BuildingOrientation.North).IsValid) continue;
                    Submit(new BuildCommand(_me, building.Id, place, BuildingOrientation.North, _match.GetBase(_me).CommandCore, Now, playerGrid: true));
                    _match.Simulation.RunTicks(1, TestContext.Current.CancellationToken);
                    if (!_match.Services.BuildingCommands.TryGetLastResult(_me, out var result) || !result.Accepted) continue;
                    // It goes up without engineers.
                    if (Entities.HasComponent<SiteCrew>(result.CreatedSite)) Entities.RemoveComponent<SiteCrew>(result.CreatedSite);
                    _sites.Add(result.CreatedSite);
                    return;
                }
        }

        private List<TechnologyDefinition> Needed(UnitDefinition kind)
        {
            var wanted = new List<TechnologyDefinition>();
            void Add(TechnologyDefinition technology)
            {
                if (wanted.Contains(technology)) return;
                foreach (TechnologyId before in technology.Prerequisites) Add(_match.Services.TechnologyDefinitions[before]);
                wanted.Add(technology);
            }
            if (kind.RequiredTechnologyCapability != TechnologyCapabilityId.None)
                Add(_match.Services.TechnologyDefinitions.Definitions.First(technology => technology.Unlocks.Contains(kind.RequiredTechnologyCapability)));
            return wanted;
        }

        private Vector3 Place(EntityId unit) => Entities.GetComponent<WorldTransform>(unit).Position;
        private void Submit(ISimulationCommand command) => _match.Simulation.SubmitCommand(command, Now.Next());
        private static double Price(UnitDefinition unit) => unit.Costs.Sum(static cost => cost.Quantity);
        private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z));
    }
}
