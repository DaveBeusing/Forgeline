using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Intelligence;

/// <summary>An enemy at which an observer of the side points.</summary>
public readonly record struct TargetMark(FactionId Faction, EntityId Target, Vector3 Position);

public sealed class FactionIntelligenceStore
{
    private readonly IntelligenceGridSettings _settings;
    private readonly Dictionary<FactionId, FactionState> _factions =
        new();
    private readonly List<TargetMark> _marks = [];

    public FactionIntelligenceStore(
        IntelligenceGridSettings? settings = null)
    {
        _settings =
            settings ??
            new IntelligenceGridSettings();
        _settings.Validate();
    }

    public IntelligenceGridSettings Settings =>
        _settings;

    public SimulationTick CurrentTick { get; private set; }

    public void BeginTick(SimulationTick tick)
    {
        CurrentTick = tick;
        _marks.Clear();

        foreach (FactionState state in _factions.Values)
        {
            state.Visible.Clear();
        }
    }

    public VisibilityCellCoordinate WorldToCell(
        Vector3 position)
    {
        ValidatePosition(position);

        return new VisibilityCellCoordinate(
            checked(
                (int)MathF.Floor(
                    position.X /
                    _settings.CellSizeMeters)),
            checked(
                (int)MathF.Floor(
                    position.Z /
                    _settings.CellSizeMeters)));
    }

    public Vector3 CellCenter(
        VisibilityCellCoordinate cell,
        float y = 0.0f)
    {
        if (!float.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(y));
        }

        float half =
            _settings.CellSizeMeters * 0.5f;

        return new Vector3(
            cell.X * _settings.CellSizeMeters + half,
            y,
            cell.Z * _settings.CellSizeMeters + half);
    }

    public int MarkVisibleCircle(
        FactionId faction,
        Vector3 center,
        float radiusMeters)
    {
        RequireFaction(faction);
        ValidatePosition(center);

        if (!float.IsFinite(radiusMeters) ||
            radiusMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radiusMeters));
        }

        FactionState state =
            GetOrCreate(faction);

        float cellSize =
            _settings.CellSizeMeters;
        int minimumX =
            checked(
                (int)MathF.Floor(
                    (center.X - radiusMeters) /
                    cellSize));
        int maximumX =
            checked(
                (int)MathF.Floor(
                    (center.X + radiusMeters) /
                    cellSize));
        int minimumZ =
            checked(
                (int)MathF.Floor(
                    (center.Z - radiusMeters) /
                    cellSize));
        int maximumZ =
            checked(
                (int)MathF.Floor(
                    (center.Z + radiusMeters) /
                    cellSize));
        float radiusSquared =
            radiusMeters * radiusMeters;
        int added = 0;

        for (int z = minimumZ;
             z <= maximumZ;
             z++)
        {
            // The circle covers one unbroken stretch of each row, so only its two ends need a closer look. They are
            // calculated first and then checked, because the calculation can be off by one cell.
            float away = Math.Max(Math.Max(z * cellSize - center.Z, center.Z - (z + 1) * cellSize), 0.0f);
            float half = MathF.Sqrt(Math.Max(radiusSquared - away * away, 0.0f));
            int first = Math.Clamp((int)MathF.Floor((center.X - half) / cellSize) - 1, minimumX, maximumX);
            while (first <= maximumX && !CircleIntersectsCell(center, radiusSquared, new(first, z)))
            {
                first++;
            }

            if (first > maximumX)
            {
                continue;
            }

            int last = Math.Clamp((int)MathF.Floor((center.X + half) / cellSize) + 1, first, maximumX);
            while (!CircleIntersectsCell(center, radiusSquared, new(last, z)))
            {
                last--;
            }

            added += state.Visible.AddRow(z, first, last);
            state.Explored.AddRow(z, first, last);
        }

        return added;
    }

    /// <summary>Marks every cell that the sector reaches. The direction is level and has the length 1.</summary>
    public void MarkVisibleSector(FactionId faction, Vector3 center, float radiusMeters, Vector2 ahead, float arcCosine)
    {
        RequireFaction(faction);
        ValidatePosition(center);
        if (!float.IsFinite(radiusMeters) || radiusMeters <= 0.0f) throw new ArgumentOutOfRangeException(nameof(radiusMeters));

        FactionState state = GetOrCreate(faction);
        float size = _settings.CellSizeMeters;
        VisibilityCellCoordinate first = WorldToCell(center - new Vector3(radiusMeters, 0.0f, radiusMeters));
        VisibilityCellCoordinate last = WorldToCell(center + new Vector3(radiusMeters, 0.0f, radiusMeters));
        for (int z = first.Z; z <= last.Z; z++)
        {
            for (int x = first.X; x <= last.X; x++)
            {
                // The middle and the corners stand for the cell.
                if (!Reaches(0.5f, 0.5f) && !Reaches(0.0f, 0.0f) && !Reaches(1.0f, 0.0f) && !Reaches(0.0f, 1.0f) && !Reaches(1.0f, 1.0f)) continue;
                state.Visible.AddRow(z, x, x);
                state.Explored.AddRow(z, x, x);

                bool Reaches(float right, float up)
                {
                    var way = new Vector2((x + right) * size - center.X, (z + up) * size - center.Z);
                    float distance = way.Length();
                    return distance <= radiusMeters && Vector2.Dot(way, ahead) >= distance * arcCosine;
                }
            }
        }
    }

    /// <summary>An observer of this side points at the target. Marks last for the current tick.</summary>
    public void Mark(FactionId faction, EntityId target, Vector3 position)
    {
        RequireFaction(faction);
        ValidatePosition(position);
        _marks.Add(new(faction, target, position));
    }

    public IReadOnlyList<TargetMark> Marks => _marks;

    /// <summary>Whether an observer of this side marks a target close to the place.</summary>
    public bool IsMarked(FactionId faction, Vector3 place, float radiusMeters)
    {
        foreach (TargetMark mark in _marks)
        {
            if (mark.Faction == faction && new Vector2(mark.Position.X - place.X, mark.Position.Z - place.Z).LengthSquared() <= radiusMeters * radiusMeters) return true;
        }

        return false;
    }

    public void Observe(
        FactionId observingFaction,
        EntityId entity,
        in IntelligenceSignature signature,
        Vector3 position,
        IntelligenceState state,
        SimulationTick tick,
        bool isAir = false)
    {
        RequireFaction(observingFaction);

        if (!entity.IsValid)
        {
            throw new ArgumentException(
                "Observed contacts require a valid entity.",
                nameof(entity));
        }

        if (state is not
            IntelligenceState.Detected and not
            IntelligenceState.Identified)
        {
            throw new ArgumentOutOfRangeException(
                nameof(state));
        }

        ValidatePosition(position);

        FactionState faction =
            GetOrCreate(observingFaction);
        IntelligenceContactKey key =
            IntelligenceContactKey.FromEntity(entity);
        uint identityKey =
            state == IntelligenceState.Identified
                ? signature.IdentityKey
                : 0;

        if (faction.Contacts.TryGetValue(
                entity,
                out ContactRecord existing) &&
            existing.LastSeenTick == tick &&
            existing.State == IntelligenceState.Identified)
        {
            return;
        }

        faction.Contacts[entity] =
            new ContactRecord(
                key,
                state == IntelligenceState.Detected ? CoarsePosition(position) : position,
                state,
                tick,
                identityKey,
                isAir,
                IsHeard: false);
    }

    /// <summary>Cell of the rough place of a unit that is only heard.</summary>
    public const float HeardCellMeters = 128.0f;

    /// <summary>The same for a shot on the ground.</summary>
    public const float HeardShotCellMeters = 32.0f;

    /// <summary>A sound never replaces something better that is not older than this.</summary>
    public const int HeardDelayTicks = 20;

    /// <summary>Notes a unit that is heard, or a sender whose signal is located. The contact is rough and says nothing about its type.</summary>
    /// <param name="signalCellMeters">Cell of the rough place of a sender, or null for a sound.</param>
    public void Hear(FactionId observingFaction, EntityId entity, Vector3 position, SimulationTick tick, bool isAir = true, float? signalCellMeters = null)
    {
        RequireFaction(observingFaction);
        if (!entity.IsValid) throw new ArgumentException("Heard contacts require a valid entity.", nameof(entity));
        ValidatePosition(position);
        FactionState faction = GetOrCreate(observingFaction);
        if (faction.Contacts.TryGetValue(entity, out ContactRecord existing) && !existing.IsHeard &&
            tick.Value - existing.LastSeenTick.Value < HeardDelayTicks) return;
        faction.Contacts[entity] = new ContactRecord(IntelligenceContactKey.FromEntity(entity),
            CoarsePosition(position, signalCellMeters ?? (isAir ? HeardCellMeters : HeardShotCellMeters)), IntelligenceState.Detected, tick, 0, IsAir: isAir, IsHeard: true,
            IsSignal: signalCellMeters is not null);
    }

    private Vector3 CoarsePosition(Vector3 position) => CoarsePosition(position, _settings.CellSizeMeters);

    private static Vector3 CoarsePosition(Vector3 position, float spacing)
    {
        return new Vector3(MathF.Round(position.X / spacing) * spacing, 0,
            MathF.Round(position.Z / spacing) * spacing);
    }

    public IntelligenceState GetTerrainState(
        FactionId faction,
        VisibilityCellCoordinate cell)
    {
        RequireFaction(faction);

        if (!_factions.TryGetValue(
                faction,
                out FactionState? state))
        {
            return IntelligenceState.Unexplored;
        }

        if (state.Visible.Contains(cell))
        {
            return IntelligenceState.Visible;
        }

        return state.Explored.Contains(cell)
            ? IntelligenceState.Explored
            : IntelligenceState.Unexplored;
    }

    public bool IsEntityCurrentlyDetected(
        FactionId faction,
        EntityId entity)
    {
        return TryGetRecord(
                faction,
                entity,
                out ContactRecord record) &&
            record.LastSeenTick == CurrentTick;
    }

    public bool IsEntityCurrentlyIdentified(
        FactionId faction,
        EntityId entity)
    {
        return TryGetRecord(
                faction,
                entity,
                out ContactRecord record) &&
            record.LastSeenTick == CurrentTick &&
            record.State == IntelligenceState.Identified;
    }

    /// <summary>Where a faction identified an entity last, even if it cannot see it any more.</summary>
    public bool TryGetLastIdentifiedPosition(FactionId faction, EntityId entity, out Vector3 position) =>
        TryGetLastIdentifiedPosition(faction, entity, out position, out _);

    public bool TryGetLastIdentifiedPosition(FactionId faction, EntityId entity, out Vector3 position, out SimulationTick seen)
    {
        bool known = TryGetRecord(faction, entity, out ContactRecord record) && record.State == IntelligenceState.Identified;
        (position, seen) = known ? (record.LastKnownPosition, record.LastSeenTick) : default;
        return known;
    }

    public bool TryResolveCurrentlyIdentifiedEntity(
        FactionId faction,
        IntelligenceContactKey key,
        out EntityId entity)
    {
        RequireFaction(faction);

        if (_factions.TryGetValue(
                faction,
                out FactionState? state) &&
            state.Contacts.TryGetValue(
                key.ToEntity(),
                out ContactRecord record) &&
            record.LastSeenTick == CurrentTick &&
            record.State == IntelligenceState.Identified)
        {
            entity = key.ToEntity();
            return true;
        }

        entity = EntityId.Invalid;
        return false;
    }

    public bool TryGetContact(
        FactionId faction,
        IntelligenceContactKey key,
        out IntelligenceContact contact)
    {
        RequireFaction(faction);

        if (_factions.TryGetValue(
                faction,
                out FactionState? state) &&
            state.Contacts.TryGetValue(
                key.ToEntity(),
                out ContactRecord record))
        {
            contact =
                ToPublicContact(record);
            return true;
        }

        contact = default;
        return false;
    }

    public bool HasCurrentContact(FactionId faction)
    {
        RequireFaction(faction);
        if (!_factions.TryGetValue(faction, out FactionState? state)) return false;
        foreach (var contact in state.Contacts.Values)
            if (contact.LastSeenTick == CurrentTick &&
                contact.State is IntelligenceState.Detected or IntelligenceState.Identified) return true;
        return false;
    }

    public FactionIntelligenceSnapshot Capture(
        FactionId faction, Func<uint, bool>? isIdentityExcluded = null)
    {
        RequireFaction(faction);

        if (!_factions.TryGetValue(
                faction,
                out FactionState? state))
        {
            return new FactionIntelligenceSnapshot(
                faction,
                CurrentTick,
                _settings.CellSizeMeters,
                [],
                []);
        }

        var cells = new VisibilityCellSnapshot[state.Explored.Count];
        int found = 0;
        foreach (VisibilityCellCoordinate cell in state.Explored)
        {
            cells[found++] = new VisibilityCellSnapshot(
                cell,
                state.Visible.Contains(cell)
                    ? IntelligenceState.Visible
                    : IntelligenceState.Explored);
        }

        Array.Sort(cells, static (left, right) => left.Cell.CompareTo(right.Cell));

        IntelligenceContact[] contacts = CaptureContacts(faction, isIdentityExcluded);

        return new FactionIntelligenceSnapshot(
            faction,
            CurrentTick,
            _settings.CellSizeMeters,
            cells,
            contacts);
    }

    /// <summary>The contacts of a full capture without its explored area, which grows with the map.</summary>
    public IntelligenceContact[] CaptureContacts(FactionId faction, Func<uint, bool>? isIdentityExcluded = null)
    {
        RequireFaction(faction);
        return !_factions.TryGetValue(faction, out FactionState? state) ? [] :
            [.. state.Contacts.Values
                .Where(contact => isIdentityExcluded is null || !isIdentityExcluded(contact.IdentityKey))
                .OrderBy(static contact => contact.ContactKey)
                .Select(ToPublicContact)];
    }

    public FactionIntelligenceSnapshot Capture(
        FactionId faction,
        in AxisAlignedBounds worldBounds)
    {
        RequireFaction(faction);

        float cellSize =
            _settings.CellSizeMeters;
        int minimumX =
            checked(
                (int)MathF.Floor(
                    worldBounds.Minimum.X /
                    cellSize));
        int maximumX =
            checked(
                (int)MathF.Floor(
                    MathF.BitDecrement(
                        worldBounds.Maximum.X) /
                    cellSize));
        int minimumZ =
            checked(
                (int)MathF.Floor(
                    worldBounds.Minimum.Z /
                    cellSize));
        int maximumZ =
            checked(
                (int)MathF.Floor(
                    MathF.BitDecrement(
                        worldBounds.Maximum.Z) /
                    cellSize));

        int width =
            checked(maximumX - minimumX + 1);
        int height =
            checked(maximumZ - minimumZ + 1);
        _factions.TryGetValue(faction, out FactionState? state);
        var area = (minimumX, minimumZ, width, height);
        VisibilityCellSnapshot[]? known = state is not null && state.CapturedArea == area ? state.CapturedCells : null;
        IntelligenceState[] terrain = System.Buffers.ArrayPool<IntelligenceState>.Shared.Rent(checked(width * height));
        Span<IntelligenceState> states = terrain.AsSpan(0, width * height);
        // Cleared means unexplored.
        states.Clear();
        if (state is not null)
        {
            // Walking the known cells is much cheaper than asking about every cell of the map.
            Mark(states, state.Explored, IntelligenceState.Explored);
            Mark(states, state.Visible, IntelligenceState.Visible);
        }

        bool same = known is not null;
        for (int index = 0; same && index < states.Length; index++) same = known![index].State == states[index];
        VisibilityCellSnapshot[] cells = known!;
        if (!same)
        {
            cells = new VisibilityCellSnapshot[states.Length];
            for (int index = 0; index < cells.Length; index++)
                cells[index] = new(new(minimumX + index % width, minimumZ + index / width), states[index]);
            if (state is not null)
            {
                state.CapturedArea = area;
                state.CapturedCells = cells;
            }
        }
        System.Buffers.ArrayPool<IntelligenceState>.Shared.Return(terrain);

        IntelligenceContact[] contacts = state is not null ? CaptureContacts(state) : [];

        return new FactionIntelligenceSnapshot(
            faction,
            CurrentTick,
            cellSize,
            cells,
            contacts);

        void Mark(Span<IntelligenceState> target, VisibilityCellSet found, IntelligenceState value)
        {
            foreach (VisibilityCellCoordinate cell in found)
                if ((uint)(cell.X - minimumX) < (uint)width && (uint)(cell.Z - minimumZ) < (uint)height)
                    target[(cell.Z - minimumZ) * width + cell.X - minimumX] = value;
        }
    }

    private IntelligenceContact[] CaptureContacts(FactionState state)
    {
        // Contacts are never forgotten and keep their key, so the order only changes with a new one.
        if (state.ContactOrder.Length != state.Contacts.Count)
            state.ContactOrder = [.. state.Contacts.OrderBy(static pair => pair.Value.ContactKey).Select(static pair => pair.Key)];
        var contacts = new IntelligenceContact[state.ContactOrder.Length];
        for (int index = 0; index < contacts.Length; index++) contacts[index] = ToPublicContact(state.Contacts[state.ContactOrder[index]]);
        return contacts;
    }

    public int GetExploredCellCount(FactionId faction)
    {
        RequireFaction(faction);
        return _factions.TryGetValue(
                faction,
                out FactionState? state)
            ? state.Explored.Count
            : 0;
    }

    public int GetVisibleCellCount(FactionId faction)
    {
        RequireFaction(faction);
        return _factions.TryGetValue(
                faction,
                out FactionState? state)
            ? state.Visible.Count
            : 0;
    }

    public int GetContactCount(FactionId faction)
    {
        RequireFaction(faction);
        return _factions.TryGetValue(
                faction,
                out FactionState? state)
            ? state.Contacts.Count
            : 0;
    }

    private bool TryGetRecord(
        FactionId faction,
        EntityId entity,
        out ContactRecord record)
    {
        RequireFaction(faction);

        if (_factions.TryGetValue(
                faction,
                out FactionState? state) &&
            state.Contacts.TryGetValue(
                entity,
                out ContactRecord found))
        {
            record = found;
            return true;
        }

        record = default;
        return false;
    }

    private FactionState GetOrCreate(
        FactionId faction)
    {
        if (_factions.TryGetValue(
                faction,
                out FactionState? state))
        {
            return state;
        }

        state = new FactionState();
        _factions.Add(faction, state);
        return state;
    }

    private IntelligenceContact ToPublicContact(
        ContactRecord record) =>
        new(
            record.ContactKey,
            record.LastKnownPosition,
            record.State,
            record.LastSeenTick,
            record.IdentityKey,
            record.LastSeenTick == CurrentTick,
            record.IsAir,
            record.IsHeard,
            record.IsSignal);

    private bool CircleIntersectsCell(
        Vector3 center,
        float radiusSquared,
        VisibilityCellCoordinate cell)
    {
        float cellSize =
            _settings.CellSizeMeters;
        float minimumX =
            cell.X * cellSize;
        float maximumX =
            minimumX + cellSize;
        float minimumZ =
            cell.Z * cellSize;
        float maximumZ =
            minimumZ + cellSize;

        float closestX =
            Math.Clamp(
                center.X,
                minimumX,
                maximumX);
        float closestZ =
            Math.Clamp(
                center.Z,
                minimumZ,
                maximumZ);
        float deltaX =
            center.X - closestX;
        float deltaZ =
            center.Z - closestZ;

        return deltaX * deltaX +
               deltaZ * deltaZ <=
               radiusSquared;
    }

    private static void RequireFaction(
        FactionId faction)
    {
        if (!faction.IsSpecified)
        {
            throw new ArgumentException(
                "Intelligence state requires a valid faction.",
                nameof(faction));
        }
    }

    private static void ValidatePosition(
        Vector3 position)
    {
        if (!float.IsFinite(position.X) ||
            !float.IsFinite(position.Y) ||
            !float.IsFinite(position.Z))
        {
            throw new ArgumentOutOfRangeException(
                nameof(position));
        }
    }

    private sealed class FactionState
    {
        public VisibilityCellSet Explored { get; } = new();

        public VisibilityCellSet Visible { get; } = new();

        public Dictionary<EntityId, ContactRecord> Contacts { get; } =
            new();

        public EntityId[] ContactOrder { get; set; } = [];

        // The cells handed out last. Snapshots share them until something is discovered or lost from sight.
        public VisibilityCellSnapshot[]? CapturedCells { get; set; }

        public (int X, int Z, int Width, int Height) CapturedArea { get; set; }
    }

    private readonly record struct ContactRecord(
        IntelligenceContactKey ContactKey,
        Vector3 LastKnownPosition,
        IntelligenceState State,
        SimulationTick LastSeenTick,
        uint IdentityKey,
        bool IsAir,
        bool IsHeard,
        bool IsSignal = false);
}
