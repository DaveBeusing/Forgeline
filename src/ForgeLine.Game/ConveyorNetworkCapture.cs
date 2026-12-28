using System.Collections;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;

namespace ForgeLine.Game;

/// <summary>
/// The belts and building ports of one player. Repeated updates only do the work that a change asks for: sockets are
/// matched again when a piece or a building changed, and rows that stayed the same are shared with the lists that
/// were handed out before. Handed out lists never change.
/// </summary>
public sealed class ConveyorNetworkCapture(PlayerId owner)
{
    private const float SocketToleranceSquared = .0004f;
    private readonly List<PieceLayout> _pieces = [], _nextPieces = [];
    private readonly List<BuildingLayout> _buildings = [], _nextBuildings = [];
    private readonly Dictionary<EntityId, int> _rowOf = [];
    private readonly Dictionary<(int X, int Y, int Z, int DX, int DZ), (Vector3 Position, bool Cap)> _inputs = [];
    private readonly Dictionary<(int X, int Y, int Z, int DX, int DZ), Vector3> _outputs = [];
    private ConveyorLinkStatus[] _links = [];
    private Rows _rows = Rows.Empty;
    private EntityRegistry? _registry;
    private readonly ConveyorCargoReader _reader = new(owner);
    private readonly ConveyorCargoChanges _changes = new();
    private readonly Dictionary<InventoryId, IReadOnlyList<InventoryResourceQuantity>> _cargo = [];

    public PlayerId Owner { get; } = owner;

    public IReadOnlyList<ConveyorOwnedPiece> Pieces => _rows;

    public IReadOnlyList<ConveyorBuildingPort> Ports { get; private set; } = Array.Empty<ConveyorBuildingPort>();

    public bool TryGetStatus(EntityId entity, out ConveyorLinkStatus status)
    {
        bool found = _rowOf.TryGetValue(entity, out int row);
        status = found ? _rows[row].Status : default;
        return found;
    }

    public void Update(EntityRegistry entities, InventoryStore? inventories = null)
    {
        ArgumentNullException.ThrowIfNull(entities);
        _changes.Clear();
        _reader.Read(entities, inventories, _changes);
        Update(entities, _changes);
    }

    /// <summary>Does the same with cargo that was read earlier. It does not touch the live inventories.</summary>
    public void Update(EntityRegistry entities, ConveyorCargoChanges cargo)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(cargo);
        bool restart = !ReferenceEquals(entities.Origin, _registry);
        _registry = entities.Origin;
        if (cargo.Restarted) _cargo.Clear();
        foreach (var (buffer, resources) in cargo.Items) _cargo[buffer] = resources;
        ScanPieces(entities);
        ScanBuildings(entities);
        bool piecesChanged = Replace(_pieces, _nextPieces);
        bool buildingsChanged = Replace(_buildings, _nextBuildings);
        bool layoutChanged = restart || piecesChanged || buildingsChanged;
        if (layoutChanged)
        {
            Ports = ConveyorConstructionService.CapturePorts(entities, Owner);
            ResolveLinks();
            _rowOf.Clear();
            for (int i = 0; i < _pieces.Count; i++) _rowOf.Add(_pieces[i].Entity, i);
        }
        UpdateRows(entities);
    }

    private void ScanPieces(EntityRegistry entities)
    {
        _nextPieces.Clear();
        foreach (EntityId entity in entities.Query<ConveyorPiece>(QueryIterationOrder.StableByEntityIndex))
            if (entities.TryGetComponent(entity, out ConveyorPiece piece) && piece.Owner == Owner)
                _nextPieces.Add(new(entity, piece.Placement, piece.Attachment,
                    entities.TryGetComponent(entity, out HealthState state) && state.IsDepleted));
    }

    // Everything that decides about the ports of a building.
    private void ScanBuildings(EntityRegistry entities)
    {
        _nextBuildings.Clear();
        foreach (EntityId entity in entities.Query<CompletedBuilding, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!entities.TryGetComponent(entity, out CompletedBuilding building) || building.Owner != Owner ||
                entities.TryGetComponent(entity, out HealthState state) && state.IsDepleted ||
                !entities.TryGetComponent(entity, out WorldTransform transform)) continue;
            _nextBuildings.Add(new(entity, building.BuildingId, transform,
                entities.TryGetComponent(entity, out ResourceExtractor extractor) ? extractor.ResourceId : default));
        }
    }

    private static bool Replace<T>(List<T> current, List<T> next)
    {
        if (System.Runtime.InteropServices.CollectionsMarshal.AsSpan(current).SequenceEqual(
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(next))) return false;
        current.Clear();
        current.AddRange(next);
        return true;
    }

    private void ResolveLinks()
    {
        _inputs.Clear();
        _outputs.Clear();
        foreach (PieceLayout piece in _pieces)
        {
            if (piece.Depleted) continue;
            foreach (ConveyorSocket socket in piece.Placement.Sockets)
                if (socket.Input) _inputs[Key(socket.Position, socket.Facing)] = (socket.Position, piece.Placement.Module == ConveyorModule.Endcap);
                else _outputs[Key(socket.Position, socket.Facing)] = socket.Position;
        }
        foreach (ConveyorBuildingPort port in Ports)
            if (port.Input) _inputs[Key(port.Position, port.Facing)] = (port.Position, false);
            else _outputs[Key(port.Position, port.Facing)] = port.Position;

        _links = new ConveyorLinkStatus[_pieces.Count];
        for (int i = 0; i < _links.Length; i++) _links[i] = ResolveLink(_pieces[i].Placement);
    }

    private ConveyorLinkStatus ResolveLink(ConveyorPlacement placement)
    {
        if (placement.IsSupport || placement.Module == ConveyorModule.Endcap) return ConveyorLinkStatus.Structural;
        bool missing = false, capped = false;
        foreach (ConveyorSocket socket in placement.Sockets)
        {
            var key = Key(socket.Position, -socket.Facing);
            bool found = false;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        var adjacent = (key.X + x, key.Y + y, key.Z + z, key.DX, key.DZ);
                        if (socket.Input)
                            found |= _outputs.TryGetValue(adjacent, out Vector3 point) &&
                                Vector3.DistanceSquared(point, socket.Position) < SocketToleranceSquared;
                        else if (_inputs.TryGetValue(adjacent, out var terminal) &&
                            Vector3.DistanceSquared(terminal.Position, socket.Position) < SocketToleranceSquared)
                        {
                            found = true;
                            capped |= terminal.Cap;
                        }
                    }
            missing |= !found;
        }
        return capped ? ConveyorLinkStatus.Blocked : missing ? ConveyorLinkStatus.Disconnected : ConveyorLinkStatus.NoInput;
    }

    private void UpdateRows(EntityRegistry entities)
    {
        var next = new Rows.Builder(_rows, _pieces.Count);
        for (int i = 0; i < _pieces.Count; i++)
        {
            EntityId entity = _pieces[i].Entity;
            entities.TryGetComponent(entity, out ConveyorPiece piece);
            ConveyorLinkStatus status = _links[i];
            if (piece.BufferedQuantity > 0 && status is ConveyorLinkStatus.Disconnected or ConveyorLinkStatus.Blocked)
                status = ConveyorLinkStatus.Congested;
            if (entities.TryGetComponent(entity, out HealthState state) && state.Fraction < .7)
                status = state.IsDepleted ? ConveyorLinkStatus.Destroyed :
                    state.Fraction < .25 ? ConveyorLinkStatus.Critical : ConveyorLinkStatus.Damaged;
            bool flowing = entities.TryGetComponent(entity, out ConveyorFlowState flow);
            if (flowing) status = flow.Status;
            IReadOnlyList<InventoryResourceQuantity>? cargo = flowing ? _cargo.GetValueOrDefault(flow.Buffer) : null;
            next.Add(new(entity, piece, status, flowing ? flow : null, cargo,
                entities.TryGetComponent(entity, out ConveyorRoutingState routing) ? routing : null));
        }
        _rows = next.Finish();
    }

    private static (int X, int Y, int Z, int DX, int DZ) Key(Vector3 point, Vector3 facing) =>
        ((int)MathF.Round(point.X * 50), (int)MathF.Round(point.Y * 50), (int)MathF.Round(point.Z * 50),
         (int)MathF.Round(facing.X), (int)MathF.Round(facing.Z));

    private readonly record struct PieceLayout(EntityId Entity, ConveyorPlacement Placement, EntityId Attachment, bool Depleted);

    private readonly record struct BuildingLayout(EntityId Entity, BuildingId Building, WorldTransform Transform, ResourceId Resource);

    // Pages keep a tick in which one belt moves cargo from copying the rows of the whole network.
    private sealed class Rows(ConveyorOwnedPiece[][] pages, int count) : IReadOnlyList<ConveyorOwnedPiece>
    {
        private const int PageSize = 64;
        internal static readonly Rows Empty = new([], 0);
        private readonly ConveyorOwnedPiece[][] _pages = pages;

        public int Count { get; } = count;

        public ConveyorOwnedPiece this[int index] => (uint)index < (uint)Count
            ? _pages[index / PageSize][index % PageSize] : throw new ArgumentOutOfRangeException(nameof(index));

        public IEnumerator<ConveyorOwnedPiece> GetEnumerator()
        {
            foreach (ConveyorOwnedPiece[] page in _pages)
                foreach (ConveyorOwnedPiece row in page) yield return row;
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        internal struct Builder(Rows previous, int count)
        {
            private readonly Rows _previous = previous;
            private ConveyorOwnedPiece[][]? _next;
            private int _added;

            internal void Add(in ConveyorOwnedPiece row)
            {
                int page = _added / PageSize, slot = _added % PageSize;
                _added++;
                if (_next is null)
                {
                    if (_previous.Count == count && _previous._pages[page][slot] == row) return;
                    _next = new ConveyorOwnedPiece[(count + PageSize - 1) / PageSize][];
                    // Pages of the same length start as shared pages and are copied on their first difference.
                    for (int i = 0; i < _next.Length; i++)
                    {
                        int length = Math.Min(PageSize, count - i * PageSize);
                        _next[i] = i < _previous._pages.Length && _previous._pages[i].Length == length
                            ? _previous._pages[i] : new ConveyorOwnedPiece[length];
                    }
                }
                ConveyorOwnedPiece[] target = _next[page];
                if (target[slot] == row) return;
                if (page < _previous._pages.Length && ReferenceEquals(target, _previous._pages[page]))
                    _next[page] = target = [.. target];
                target[slot] = row;
            }

            internal readonly Rows Finish() => _next is not null ? new(_next, count) : count == _previous.Count ? _previous : new([], 0);
        }
    }
}
