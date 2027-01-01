using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <param name="IdleTicks">How long extractors of each side stood still on a deposit that was not empty, by the reason. Two waiting extractors count twice.</param>
public sealed record DepositRecord(string Key, string Resource, bool Contested, double TotalQuantity, double RemainingQuantity, double FullRatePerSecond,
    ulong? FirstExtractedTick, ulong? HalfEmptyTick, ulong? EmptyTick, ulong ExtractorTicks, ulong WorkingTicks, IReadOnlyList<DepositIdleTime> IdleTicks);

public sealed record DepositIdleTime(ulong Player, string Reason, ulong Ticks);

/// <summary>What a side got, spent and held of one resource since the sample before.</summary>
/// <param name="Income">Extracted or produced in a plant.</param>
/// <param name="Consumption">Everything that left the stock: used, paid, handed to units or lost. Material that came back, for example from a demolished building, lowers it.</param>
/// <param name="Stock">In all finished buildings and trucks of the side.</param>
public sealed record ResourceFlowSample(ulong Tick, ulong Player, string Resource, double Income, double Consumption, double Stock);

/// <summary>The first time that a plant of a side waited for a raw resource of which the side had less than one batch anywhere.</summary>
public sealed record ResourceShortage(ulong Player, string Resource, ulong? FirstTick, ulong TotalTicks);

/// <summary>Offline diagnostics of the deposits of one match. Never a source for a player.</summary>
public sealed record DepositHistory(ulong StartedAtTick, ulong EndTick, IReadOnlyList<DepositRecord> Deposits,
    IReadOnlyList<ResourceFlowSample> Flow, IReadOnlyList<ResourceShortage> Shortages);

/// <summary>Watches completed ticks. It only reads, so a match with it stays the same as without it.</summary>
public sealed class DepositHistoryObserver
{
    /// <summary>One minute of the match.</summary>
    public const ulong SampleTicks = 60 * ForgeLine.Simulation.FixedTickClock.DefaultTicksPerSecond;
    /// <summary>A shorter gap is only a truck that is late.</summary>
    public const ulong LeastShortageTicks = SampleTicks;
    private const ulong ShortageCheckTicks = ForgeLine.Simulation.FixedTickClock.DefaultTicksPerSecond;

    private readonly MatchRuntime _match;
    private readonly Dictionary<EntityId, Deposit> _deposits = [];
    private readonly List<EntityId> _order = [];
    private readonly Dictionary<FactionId, ulong> _players = [];
    private readonly Dictionary<(ulong Player, ResourceId Resource), Flow> _flows = [];
    private readonly Dictionary<EntityId, double> _outputs = [];
    private readonly Dictionary<EntityId, RecipeId> _recipes = [];
    private readonly (ResourceId Input, double Batch, ProductionCapability Plant)[] _raw;
    private readonly HashSet<InventoryId> _counted = [];
    private readonly HashSet<(ulong Player, ResourceId Resource)> _waiting = [];
    private readonly List<ResourceFlowSample> _samples = [];
    private readonly ulong _started;
    private ulong _last;

    public DepositHistoryObserver(MatchRuntime match)
    {
        _match = match ?? throw new ArgumentNullException(nameof(match));
        _started = _last = match.Simulation.CurrentTick.Value;
        EntityRegistry entities = match.Simulation.Entities;
        for (int i = 0; i < match.BattlefieldRuntime.ResourceEntities.Count; i++)
        {
            EntityId entity = match.BattlefieldRuntime.ResourceEntities[i];
            BattlefieldResourceDepositDefinition place = match.Battlefield.Resources[i];
            ResourceDeposit state = entities.GetComponent<ResourceDeposit>(entity);
            _order.Add(entity);
            _deposits.Add(entity, new(place.Key, place.Contested, state.RemainingQuantity));
        }
        foreach (var participant in match.MatchConfiguration.Participants)
        {
            _players.Add(participant.Faction, participant.Player.Value);
            foreach (ResourceDefinition resource in match.Services.Resources.Definitions) _flows.Add((participant.Player.Value, resource.Id), new());
        }
        _raw = [.. match.Services.ProductionRecipes.Definitions.SelectMany(recipe => recipe.Inputs
            .Where(input => match.Services.Resources[input.ResourceId].IsExtractable)
            .Select(input => (input.ResourceId, input.Quantity, recipe.RequiredCapability)))];
        ObservePlants(false);
        CountStock();
        foreach (Flow flow in _flows.Values) flow.Before = flow.Stock;
    }

    /// <summary>Call it once after every tick. A second call in the same tick does nothing.</summary>
    public void Observe()
    {
        ulong tick = _match.Simulation.CurrentTick.Value;
        if (tick <= _last) return;
        ulong passed = tick - _last;
        _last = tick;
        ObserveDeposits(tick, passed);
        ObservePlants(true);
        if (tick % ShortageCheckTicks == 0) ObserveShortages(tick);
        if (tick % SampleTicks == 0) Sample(tick);
    }

    public DepositHistory Capture()
    {
        EntityRegistry entities = _match.Simulation.Entities;
        return new(_started, _last, [.. _order.Select(entity =>
            {
                Deposit deposit = _deposits[entity];
                ResourceDeposit state = entities.GetComponent<ResourceDeposit>(entity);
                return new DepositRecord(deposit.Key, Name(state.ResourceId), deposit.Contested, state.TotalQuantity, state.RemainingQuantity,
                    state.BaseExtractionRatePerSecond * state.Richness, deposit.First, deposit.Half, deposit.Empty, deposit.Extractors, deposit.Working,
                    [.. deposit.Idle.OrderBy(static item => item.Key.Player).ThenBy(static item => item.Key.Reason)
                        .Select(static item => new DepositIdleTime(item.Key.Player, item.Key.Reason.ToString(), item.Value))]);
            })], [.. _samples],
            [.. _flows.Where(item => _raw.Any(raw => raw.Input == item.Key.Resource)).OrderBy(static item => item.Key.Player).ThenBy(static item => item.Key.Resource.Value)
                .Select(item => new ResourceShortage(item.Key.Player, Name(item.Key.Resource), item.Value.FirstShortage, item.Value.ShortageTicks))]);
    }

    private void ObserveDeposits(ulong tick, ulong passed)
    {
        EntityRegistry entities = _match.Simulation.Entities;
        foreach (EntityId entity in entities.Query<ResourceExtractor>(QueryIterationOrder.StableByEntityIndex))
        {
            ResourceExtractor extractor = entities.GetComponent<ResourceExtractor>(entity);
            if (!_deposits.TryGetValue(extractor.Deposit, out Deposit? deposit)) continue;
            deposit.Owner = _players.GetValueOrDefault(extractor.Owner);
            if (deposit.Empty is not null) continue;
            deposit.Extractors += passed;
            if (extractor.State is ResourceExtractorState.Extracting or ResourceExtractorState.PowerConstrained or ResourceExtractorState.OutputConstrained or ResourceExtractorState.DepositDepleted) deposit.Working += passed;
            else deposit.Idle[(deposit.Owner, extractor.State)] = deposit.Idle.GetValueOrDefault((deposit.Owner, extractor.State)) + passed;
        }
        foreach (EntityId entity in _order)
        {
            Deposit deposit = _deposits[entity];
            if (deposit.Empty is not null) continue;
            ResourceDeposit state = entities.GetComponent<ResourceDeposit>(entity);
            double taken = deposit.Remaining - state.RemainingQuantity;
            if (taken <= 0) continue;
            deposit.Remaining = state.RemainingQuantity;
            deposit.First ??= tick;
            if (state.RemainingQuantity <= state.TotalQuantity / 2) deposit.Half ??= tick;
            if (state.IsDepleted) deposit.Empty = tick;
            if (_flows.TryGetValue((deposit.Owner, state.ResourceId), out Flow? flow)) flow.Income += taken;
        }
    }

    private void ObservePlants(bool count)
    {
        EntityRegistry entities = _match.Simulation.Entities;
        foreach (EntityId entity in entities.Query<ProductionFacility>(QueryIterationOrder.StableByEntityIndex))
        {
            ProductionFacility plant = entities.GetComponent<ProductionFacility>(entity);
            // The recipe may already be cleared in the tick that finishes a batch.
            if (plant.ActiveRecipe.IsSpecified) _recipes[entity] = plant.ActiveRecipe;
            double made = plant.TotalOutputQuantity - _outputs.GetValueOrDefault(entity);
            if (made <= 0) continue;
            _outputs[entity] = plant.TotalOutputQuantity;
            if (!count || !entities.TryGetComponent(entity, out CompletedBuilding building) || !_recipes.TryGetValue(entity, out RecipeId id)) continue;
            IReadOnlyList<ProductionIngredient> outputs = _match.Services.ProductionRecipes[id].Outputs;
            double batch = outputs.Sum(static output => output.Quantity);
            foreach (ProductionIngredient output in outputs)
                if (_flows.TryGetValue((building.Owner.Value, output.ResourceId), out Flow? flow)) flow.Income += made * output.Quantity / batch;
        }
    }

    private void ObserveShortages(ulong tick)
    {
        EntityRegistry entities = _match.Simulation.Entities;
        _waiting.Clear();
        foreach (EntityId entity in entities.Query<ProductionFacility>(QueryIterationOrder.StableByEntityIndex))
        {
            ProductionFacility plant = entities.GetComponent<ProductionFacility>(entity);
            if (plant.Status != ProductionStatus.NoInput || !entities.TryGetComponent(entity, out CompletedBuilding building)) continue;
            foreach (var raw in _raw)
                if ((plant.Capabilities & raw.Plant) != 0) _waiting.Add((building.Owner.Value, raw.Input));
        }
        if (_waiting.Count > 0) CountStock();
        foreach (var raw in _raw)
            foreach (ulong player in _players.Values)
            {
                Flow flow = _flows[(player, raw.Input)];
                if (!_waiting.Contains((player, raw.Input)) || flow.Stock >= raw.Batch)
                {
                    flow.ShortSince = null;
                    continue;
                }
                flow.ShortSince ??= tick;
                ulong length = tick - flow.ShortSince.Value;
                if (length < LeastShortageTicks) continue;
                flow.FirstShortage ??= flow.ShortSince;
                flow.ShortageTicks += length == LeastShortageTicks ? LeastShortageTicks : ShortageCheckTicks;
            }
    }

    private void Sample(ulong tick)
    {
        CountStock();
        foreach (((ulong player, ResourceId resource), Flow flow) in _flows.OrderBy(static item => item.Key.Player).ThenBy(static item => item.Key.Resource.Value))
        {
            _samples.Add(new(tick, player, Name(resource), flow.Income, flow.Before + flow.Income - flow.Stock, flow.Stock));
            (flow.Before, flow.Income) = (flow.Stock, 0);
        }
    }

    private void CountStock()
    {
        EntityRegistry entities = _match.Simulation.Entities;
        foreach (Flow flow in _flows.Values) flow.Stock = 0;
        _counted.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
        {
            ulong owner = entities.GetComponent<CompletedBuilding>(entity).Owner.Value;
            if (entities.TryGetComponent(entity, out InventoryStorage storage)) Count(owner, storage.InventoryId);
            if (entities.TryGetComponent(entity, out ProductionFacility plant))
            {
                Count(owner, plant.InputInventory);
                Count(owner, plant.OutputInventory);
            }
            if (entities.TryGetComponent(entity, out UnitProductionFacility factory)) Count(owner, factory.InputInventory);
        }
        foreach (EntityId entity in entities.Query<CargoTransport>(QueryIterationOrder.StableByEntityIndex))
        {
            CargoTransport truck = entities.GetComponent<CargoTransport>(entity);
            Count(truck.Owner.Value, truck.CargoInventory);
        }
    }

    private void Count(ulong owner, InventoryId inventory)
    {
        if (!inventory.IsSpecified || !_match.Inventories.Contains(inventory) || !_counted.Add(inventory)) return;
        foreach (InventoryResourceQuantity item in _match.Inventories.GetResourceQuantities(inventory))
            if (_flows.TryGetValue((owner, item.ResourceId), out Flow? flow)) flow.Stock += item.Quantity;
    }

    private string Name(ResourceId resource) => _match.Services.Resources[resource].Key;

    private sealed class Deposit(string key, bool contested, double remaining)
    {
        public readonly string Key = key;
        public readonly bool Contested = contested;
        public readonly Dictionary<(ulong Player, ResourceExtractorState Reason), ulong> Idle = [];
        public double Remaining = remaining;
        public ulong Owner, Extractors, Working;
        public ulong? First, Half, Empty;
    }

    private sealed class Flow
    {
        public double Income, Before, Stock;
        public ulong? ShortSince, FirstShortage;
        public ulong ShortageTicks;
    }
}
