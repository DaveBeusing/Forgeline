using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal enum OverviewSymbolKind : byte { Unit, Convoy, Building, AirUnit, EnemyUnit, EnemyBuilding, EnemyAirUnit, Contact, AirContact }

/// <summary>One symbol for a group of nearby objects of the same side and kind.</summary>
internal readonly record struct OverviewSymbol(
    OverviewSymbolKind Kind,
    RtsUiIcon Icon,
    Vector3 World,
    Vector2 Screen,
    bool OnScreen,
    int Count,
    EntityId Representative,
    float Health,
    BattlefieldSupplyStatus Supply,
    bool Current)
{
    internal bool Enemy => Kind >= OverviewSymbolKind.EnemyUnit;
    /// <summary>A contact without a known type may be anything.</summary>
    internal MapSide Side => !Enemy ? MapSide.Own : IsContact && !MapSymbolCatalog.IsType(Icon) ? MapSide.Unknown : MapSide.Enemy;
    /// <summary>Lowest values of the own members, or <see cref="Unknown"/>.</summary>
    internal float Readiness { get; init; } = Unknown;
    internal float Ammunition { get; init; } = Unknown;
    /// <summary>The order that all members share.</summary>
    internal RtsUiIcon Order { get; init; }
    /// <summary>Latest report of a contact.</summary>
    internal SimulationTick LastSeen { get; init; }
    internal bool IsContact => Kind >= OverviewSymbolKind.Contact;
    internal bool IsAir => Kind is OverviewSymbolKind.AirUnit or OverviewSymbolKind.EnemyAirUnit or OverviewSymbolKind.AirContact;
    internal const float Unknown = 2;
}

/// <summary>
/// Groups the authorized display snapshot into symbols for the whole-map overview. Groups are the
/// cells of a world grid whose cell size doubles with the distance. They therefore do not depend
/// on panning, and zooming in only ever splits a group. Input and rendering each keep an instance;
/// equal input gives equal symbols. All storage is reused.
/// </summary>
internal sealed class OverviewSymbols
{
    internal const int MaximumSymbols = 512;
    internal const float SizePixels = 28;
    private const float SpacingPixels = 44;
    private const float SmallestCellMeters = 16;
    private const int KindShift = 56;
    private const int SeparationPasses = 4;
    private const int TableSize = MaximumSymbols * 4;
    private const int RoleCount = RtsUiIcon.SymbolFieldHelipad - RtsUiIcon.SymbolUnidentified + 1;

    private struct Cluster
    {
        internal ulong Key;
        internal OverviewSymbolKind Kind;
        internal Vector3 Sum, FirstPosition;
        internal int Count, First, Last;
        internal float Health, Readiness, Ammunition;
        internal RtsUiIcon Order;
        internal SimulationTick LastSeen;
        internal BattlefieldSupplyStatus Supply;
        internal bool Current;
    }

    private readonly Cluster[] _groups = new Cluster[MaximumSymbols];
    private readonly OverviewSymbol[] _symbols = new OverviewSymbol[MaximumSymbols];
    private readonly int[] _table = new int[TableSize];
    private readonly int[] _roles = new int[MaximumSymbols * RoleCount];
    private int[] _next = [];
    private PresentationSnapshot? _snapshot;
    private RtsCameraState _camera;
    private PlayerId _player;
    private int _width, _height;
    private float _scale;
    private HudRect _map;
    private AxisAlignedBounds _bounds;

    internal ReadOnlySpan<OverviewSymbol> Symbols => _symbols.AsSpan(0, Count);
    internal int Count { get; private set; }
    internal float CellMeters { get; private set; }

    internal void Clear() { Count = 0; _snapshot = null; }

    internal void Update(PresentationSnapshot snapshot, RtsCamera camera, PlayerId player, int width, int height, float scale)
    {
        RtsCameraState state = camera.CaptureState();
        if (ReferenceEquals(snapshot, _snapshot) && state == _camera && player == _player &&
            width == _width && height == _height && scale == _scale) return;
        Clear();
        if (!player.IsSpecified || width <= 0 || height <= 0 || !float.IsFinite(scale) || scale <= 0) return;
        _camera = state;
        float metersPerPixel = 2 * camera.Distance * MathF.Tan(camera.Settings.VerticalFieldOfViewRadians * .5f) / height;
        Group(snapshot, camera, player, width, height, scale, metersPerPixel);
    }

    /// <summary>The same groups on a flat map.</summary>
    internal void Update(PresentationSnapshot snapshot, PlayerId player, HudRect map, in AxisAlignedBounds bounds, float scale)
    {
        if (ReferenceEquals(snapshot, _snapshot) && map == _map && player == _player && scale == _scale) return;
        Clear();
        if (!player.IsSpecified || map.IsEmpty) return;
        (_map, _bounds) = (map, bounds);
        Group(snapshot, null, player, (int)map.Width, (int)map.Height, scale, (bounds.Maximum.X - bounds.Minimum.X) / map.Width);
    }

    private void Group(PresentationSnapshot snapshot, RtsCamera? camera, PlayerId player, int width, int height, float scale, float metersPerPixel)
    {
        _snapshot = snapshot; _player = player; _width = width; _height = height; _scale = scale;
        if (_next.Length < snapshot.InstanceCount) _next = new int[Math.Max(snapshot.InstanceCount, _next.Length * 2)];
        float cell = SmallestCellMeters;
        while (cell < SpacingPixels * scale * metersPerPixel) cell *= 2;
        int groups;
        // A crowded map gets larger groups instead of missing symbols.
        while ((groups = Collect(snapshot, player, cell)) < 0) cell *= 2;
        CellMeters = cell;
        for (int i = 0; i < groups; i++) _symbols[i] = Resolve(snapshot, camera, i, cell);
        Count = groups;
        Separate();
    }

    // Groups of different kinds can meet at a cell border. Contacts keep their exact position.
    private void Separate()
    {
        // Beside a symbol stands its number, and above it the mark for the size.
        float sizeX = (SizePixels + 14) * _scale, sizeY = (SizePixels + 6) * _scale;
        for (int pass = 0; pass < SeparationPasses; pass++)
        {
            bool moved = false;
            for (int i = 0; i < Count; i++)
            {
                if (!_symbols[i].OnScreen) continue;
                for (int j = i + 1; j < Count; j++)
                {
                    Vector2 offset = _symbols[j].Screen - _symbols[i].Screen;
                    float overlapX = sizeX - MathF.Abs(offset.X), overlapY = sizeY - MathF.Abs(offset.Y);
                    if (overlapX <= 0 || overlapY <= 0 || !_symbols[j].OnScreen) continue;
                    bool pinnedI = _symbols[i].IsContact, pinnedJ = _symbols[j].IsContact;
                    if (pinnedI && pinnedJ) continue;
                    Vector2 push = overlapX < overlapY ? new(offset.X < 0 ? -overlapX : overlapX, 0) : new(0, offset.Y < 0 ? -overlapY : overlapY);
                    float shareI = pinnedI ? 0 : pinnedJ ? 1 : .5f;
                    _symbols[i] = _symbols[i] with { Screen = _symbols[i].Screen - push * shareI };
                    _symbols[j] = _symbols[j] with { Screen = _symbols[j].Screen + push * (1 - shareI) };
                    moved = true;
                }
            }
            if (!moved) return;
        }
    }

    /// <summary>The symbol under a screen point, or -1.</summary>
    internal int Pick(Vector2 point)
    {
        int best = -1;
        float reach = SizePixels * .6f * _scale, nearest = float.PositiveInfinity;
        for (int i = 0; i < Count; i++)
        {
            ref readonly OverviewSymbol symbol = ref _symbols[i];
            Vector2 offset = Vector2.Abs(point - symbol.Screen);
            if (!symbol.OnScreen || offset.X > reach || offset.Y > reach) continue;
            float distance = offset.LengthSquared();
            if (distance < nearest) { nearest = distance; best = i; }
        }
        return best;
    }

    /// <summary>Appends the members that the filter allows. Contacts and enemies never have any for an own filter.</summary>
    internal void AddMembers(int symbol, in SelectionFilter filter, List<EntityId> members)
    {
        if (_snapshot is null || _symbols[symbol].IsContact) return;
        for (int i = _groups[symbol].First; i >= 0; i = _next[i])
        {
            ref readonly InstanceCore instance = ref _snapshot.GetCore(i);
            if (instance.Entity.IsValid && filter.Allows(instance.Selectable)) members.Add(instance.Entity);
        }
    }

    internal bool Contains(int symbol, EntityId entity)
    {
        if (_snapshot is null || _symbols[symbol].IsContact) return false;
        for (int i = _groups[symbol].First; i >= 0; i = _next[i])
            if (_snapshot.GetCore(i).Entity == entity) return true;
        return false;
    }

    internal bool ContainsAny(int symbol, HashSet<EntityId> entities)
    {
        if (_snapshot is null || entities.Count == 0 || _symbols[symbol].IsContact) return false;
        for (int i = _groups[symbol].First; i >= 0; i = _next[i])
            if (entities.Contains(_snapshot.GetCore(i).Entity)) return true;
        return false;
    }

    private int Collect(PresentationSnapshot snapshot, PlayerId player, float cell)
    {
        Array.Fill(_table, -1);
        int count = 0;
        var units = snapshot.CombatGroups is { } operational && operational.SessionId == snapshot.SessionId &&
            operational.Tick == snapshot.Tick ? operational : null;
        RenderInstanceList instances = snapshot.Instances;
        for (int i = 0; i < instances.Length; i++)
        {
            ref readonly InstanceCore instance = ref instances.Core(i);
            if (!TryClassify(instance, player, out OverviewSymbolKind kind, out RtsUiIcon icon)) continue;
            int index = Find(kind, instance.Transform.Position, cell, ref count);
            if (index < 0) return -1;
            ref Cluster group = ref _groups[index];
            _next[i] = -1;
            if (group.First < 0) group.First = i; else _next[group.Last] = i;
            group.Last = i;
            group.Count++; group.Sum += instance.Transform.Position;
            _roles[index * RoleCount + (icon - RtsUiIcon.SymbolUnidentified)]++;
            if (kind >= OverviewSymbolKind.EnemyUnit || units is null || !units.TryGet(instance.Entity, out var unit)) continue;
            if (unit.HasHealth) group.Health = MathF.Min(group.Health, (float)unit.HealthFraction);
            if (unit.HasSupply && unit.SupplyStatus > group.Supply) group.Supply = unit.SupplyStatus;
            if (unit.HasSupply) group.Ammunition = MathF.Min(group.Ammunition, (float)unit.AmmunitionFraction);
            if (unit.HasReadiness) group.Readiness = MathF.Min(group.Readiness, (float)unit.Readiness);
            RtsUiIcon order = Order(unit);
            group.Order = group.Count == 1 || group.Order == order ? order : RtsUiIcon.None;
        }

        if (snapshot.Intelligence is not { } intelligence) return count;
        for (int i = 0; i < intelligence.Contacts.Count; i++)
        {
            // The same rule as the minimap: a currently identified object has its own instance.
            IntelligenceContact contact = intelligence.Contacts[i];
            if (contact.State != IntelligenceState.Detected && contact.IsCurrent || AirGroundMarks.IsOld(contact, intelligence)) continue;
            int index = Find(contact.IsAir ? OverviewSymbolKind.AirContact : OverviewSymbolKind.Contact, contact.LastKnownPosition, cell, ref count);
            if (index < 0) return -1;
            ref Cluster group = ref _groups[index];
            group.Count++; group.Current |= contact.IsCurrent;
            if (contact.LastSeenTick.Value > group.LastSeen.Value) group.LastSeen = contact.LastSeenTick;
            _roles[index * RoleCount + (MapSymbolCatalog.Report(contact.IdentityKey) - RtsUiIcon.SymbolUnidentified)]++;
        }
        return count;
    }

    private static RtsUiIcon Order(in CombatGroupMemberReadModel unit) =>
        unit.HasOrder && (!unit.HasOrderStatus || unit.OrderStatus < CombatOrderStatus.Complete) ? unit.Order switch
        {
            CombatOrderKind.Attack or CombatOrderKind.SuppressArea => RtsUiIcon.CommandAttack,
            CombatOrderKind.AttackMove => RtsUiIcon.CommandAttackMove,
            CombatOrderKind.Stop => RtsUiIcon.CommandStop,
            CombatOrderKind.HoldPosition => RtsUiIcon.CommandHold,
            _ => RtsUiIcon.CommandMove
        } : unit.HasMovementIntent ? RtsUiIcon.CommandMove : RtsUiIcon.None;

    private static bool TryClassify(in InstanceCore instance, PlayerId player, out OverviewSymbolKind kind, out RtsUiIcon icon)
    {
        kind = default; icon = default;
        if ((instance.Visibility & RenderVisibilityMask.World) == 0 || instance.VfxFeature.IsSpecified ||
            !instance.Selectable.Owner.IsSpecified || !float.IsFinite(instance.Transform.Position.LengthSquared())) return false;
        bool enemy = instance.Selectable.Owner != player;
        if (instance.UnitFeature.IsSpecified)
        {
            if (instance.UnitFeature.IsWreck || instance.Motion?.IsDying == true) return false;
            icon = MapSymbolCatalog.Unit(instance.UnitFeature.Unit);
            kind = instance.UnitFeature.IsAirborne ? enemy ? OverviewSymbolKind.EnemyAirUnit : OverviewSymbolKind.AirUnit :
                enemy ? OverviewSymbolKind.EnemyUnit :
                icon is RtsUiIcon.SymbolCargo or RtsUiIcon.SymbolSupply ? OverviewSymbolKind.Convoy : OverviewSymbolKind.Unit;
            return true;
        }

        if (!instance.BuildingFeature.IsSpecified || instance.BuildingFeature.IsDestroyed) return false;
        icon = MapSymbolCatalog.Building(instance.BuildingFeature.Building);
        kind = enemy ? OverviewSymbolKind.EnemyBuilding : OverviewSymbolKind.Building;
        // Conveyor pieces have no type of their own, and lines of trenches and walls would fill the map.
        return icon is not (RtsUiIcon.SymbolUnidentified or RtsUiIcon.SymbolFortification);
    }

    private int Find(OverviewSymbolKind kind, Vector3 position, float cell, ref int count)
    {
        uint x = (uint)((int)MathF.Floor(position.X / cell) + (1 << 27)), z = (uint)((int)MathF.Floor(position.Z / cell) + (1 << 27));
        ulong key = (ulong)kind << KindShift | (ulong)(x & 0xfffffff) << 28 | z & 0xfffffff;
        int slot = FindSlot(key), index = _table[slot];
        if (index >= 0) return index;
        if (count == MaximumSymbols) return -1;
        _table[slot] = count;
        _groups[count] = new() { Key = key, Kind = kind, First = -1, FirstPosition = position, Health = OverviewSymbol.Unknown, Readiness = OverviewSymbol.Unknown, Ammunition = OverviewSymbol.Unknown };
        Array.Clear(_roles, count * RoleCount, RoleCount);
        return count++;
    }

    private int FindSlot(ulong key)
    {
        int slot = (int)(unchecked(key * 0x9e3779b97f4a7c15UL) >> 53);
        while (_table[slot] >= 0 && _groups[_table[slot]].Key != key) slot = (slot + 1) % TableSize;
        return slot;
    }

    // Kinds in one cell share an anchor, so that their symbols sit side by side.
    private ref readonly Cluster Anchor(int index)
    {
        ReadOnlySpan<OverviewSymbolKind> order = _groups[index].Kind switch
        {
            >= OverviewSymbolKind.Contact => [],
            >= OverviewSymbolKind.EnemyUnit => [OverviewSymbolKind.EnemyBuilding, OverviewSymbolKind.EnemyUnit, OverviewSymbolKind.EnemyAirUnit],
            _ => [OverviewSymbolKind.Building, OverviewSymbolKind.Unit, OverviewSymbolKind.Convoy, OverviewSymbolKind.AirUnit]
        };
        ulong cell = _groups[index].Key & (1UL << KindShift) - 1;
        foreach (OverviewSymbolKind kind in order)
            if (_table[FindSlot((ulong)kind << KindShift | cell)] is >= 0 and var anchor) return ref _groups[anchor];
        return ref _groups[index];
    }

    private OverviewSymbol Resolve(PresentationSnapshot snapshot, RtsCamera? camera, int index, float cell)
    {
        ref readonly Cluster group = ref _groups[index];
        // Contacts stay exactly at a last known position.
        bool contact = group.Kind >= OverviewSymbolKind.Contact;
        ref readonly Cluster anchor = ref Anchor(index);
        Vector3 world = contact ? group.FirstPosition : anchor.Sum / anchor.Count;
        if (!contact && anchor.Count > 1)
        {
            // The inner half of the cell keeps neighbouring groups apart.
            float quarter = cell * .25f;
            float x = MathF.Floor(anchor.FirstPosition.X / cell) * cell, z = MathF.Floor(anchor.FirstPosition.Z / cell) * cell;
            world.X = Math.Clamp(world.X, x + quarter, x + 3 * quarter);
            world.Z = Math.Clamp(world.Z, z + quarter, z + 3 * quarter);
        }

        ReadOnlySpan<int> roles = _roles.AsSpan(index * RoleCount, RoleCount);
        int role = 0;
        for (int i = 1; i < RoleCount; i++) if (roles[i] > roles[role]) role = i;
        if (roles[RtsUiIcon.SymbolCommand - RtsUiIcon.SymbolUnidentified] > 0) role = RtsUiIcon.SymbolCommand - RtsUiIcon.SymbolUnidentified;
        RtsUiIcon icon = (RtsUiIcon)((int)RtsUiIcon.SymbolUnidentified + role);

        ScreenProjection? projection = camera?.WorldToScreen(world, _width, _height);
        Vector2 place = projection?.Position ?? MapGrid.OnMap(world, _map, _bounds);
        Vector2 offset = group.Kind switch
        {
            OverviewSymbolKind.Unit or OverviewSymbolKind.EnemyUnit => new(0, -.55f),
            OverviewSymbolKind.Convoy => new(1.1f, .55f),
            OverviewSymbolKind.AirUnit or OverviewSymbolKind.EnemyAirUnit => new(1.1f, -.55f),
            OverviewSymbolKind.Building or OverviewSymbolKind.EnemyBuilding => new(0, .55f),
            _ => default
        };
        return new(group.Kind, icon, world, place + offset * SizePixels * _scale, projection?.IsVisible ?? true, group.Count,
            contact ? EntityId.Invalid : snapshot.GetCore(group.First).Entity, group.Health, group.Supply, !contact || group.Current)
        { Readiness = group.Readiness, Ammunition = group.Ammunition, Order = group.Order, LastSeen = group.LastSeen };
    }
}
