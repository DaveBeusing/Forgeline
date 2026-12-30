using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public readonly record struct RtsFogPresentation(
    IntelligenceState IntelligenceState,
    RtsFogPattern Pattern,
    float Opacity)
{
    public static RtsFogPresentation Resolve(
        IntelligenceState state) =>
        state switch
        {
            IntelligenceState.Visible =>
                new RtsFogPresentation(
                    state,
                    RtsFogPattern.Clear,
                    0.0f),
            IntelligenceState.Explored =>
                new RtsFogPresentation(
                    state,
                    RtsFogPattern.Hatch,
                    0.52f),
            IntelligenceState.Unexplored =>
                new RtsFogPresentation(
                    state,
                    RtsFogPattern.Solid,
                    0.90f),
            _ =>
                new RtsFogPresentation(
                    state,
                    RtsFogPattern.Hatch,
                    0.58f)
        };
}

public readonly record struct RtsFogCell(
    VisibilityCellCoordinate Cell,
    RtsFogPresentation Presentation);

public readonly record struct RtsMinimapSymbol(
    RtsMinimapSymbolKind Kind,
    RtsUiIcon Icon,
    Vector3 WorldPosition,
    EntityId Entity,
    bool IsCurrent,
    bool IsSelected,
    bool IsActiveGroup = false,
    bool IsAir = false)
{
    /// <summary>Lines of trenches and walls stay readable as small marks instead of a row of building icons.</summary>
    public bool IsFieldWork { get; init; }
    public MapSide Side { get; init; }
    /// <summary>Type as far as the player's side knows it.</summary>
    public RtsUiIcon Type { get; init; }

    /// <summary>An own observer points at this enemy.</summary>
    public bool IsMarked { get; init; }
}

public sealed class RtsMinimapModel
{
    private readonly RtsFogCell[] _fogCells;
    private readonly RtsMinimapSymbol[] _symbols;

    public RtsMinimapModel(
        in AxisAlignedBounds worldBounds,
        float intelligenceCellSizeMeters,
        IReadOnlyList<RtsFogCell> fogCells,
        IReadOnlyList<RtsMinimapSymbol> symbols)
    {
        if (!float.IsFinite(intelligenceCellSizeMeters) ||
            intelligenceCellSizeMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intelligenceCellSizeMeters));
        }

        WorldBounds = worldBounds;
        IntelligenceCellSizeMeters =
            intelligenceCellSizeMeters;
        _fogCells =
            fogCells?.ToArray() ??
            throw new ArgumentNullException(nameof(fogCells));
        _symbols =
            symbols?.ToArray() ??
            throw new ArgumentNullException(nameof(symbols));
    }

    public AxisAlignedBounds WorldBounds { get; }

    public float IntelligenceCellSizeMeters { get; }

    public IReadOnlyList<RtsFogCell> FogCells =>
        _fogCells;

    public IReadOnlyList<RtsMinimapSymbol> Symbols =>
        _symbols;
}

public static class RtsMinimapModelBuilder
{
    public static RtsMinimapModel Build(
        PresentationSnapshot snapshot,
        in AxisAlignedBounds worldBounds,
        PlayerId localPlayer,
        IReadOnlyCollection<EntityId>? selectedEntities = null,
        IReadOnlyCollection<EntityId>? activeGroupEntities = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!localPlayer.IsSpecified)
        {
            throw new ArgumentException(
                "Minimap mapping requires a local player.",
                nameof(localPlayer));
        }

        var selected =
            selectedEntities is null
                ? []
                : new HashSet<EntityId>(
                    selectedEntities);
        var activeGroup =
            activeGroupEntities is null
                ? []
                : new HashSet<EntityId>(
                    activeGroupEntities);
        var symbols =
            new List<RtsMinimapSymbol>(
                snapshot.InstanceCount + 16);
        var fogCells = new List<RtsFogCell>();
        Populate(snapshot, selected, activeGroup, symbols, fogCells, localPlayer);
        return new RtsMinimapModel(worldBounds,
            snapshot.Intelligence?.CellSizeMeters ?? IntelligenceGridSettings.DefaultCellSizeMeters,
            fogCells, symbols);
    }

    internal static void Populate(PresentationSnapshot snapshot, HashSet<EntityId> selected,
        HashSet<EntityId> activeGroup, List<RtsMinimapSymbol> symbols, List<RtsFogCell> fogCells, PlayerId localPlayer)
    {
        symbols.Clear();
        fogCells.Clear();

        for (int index = 0;
             index < snapshot.InstanceCount;
             index++)
        {
            ref readonly InstanceCore instance =
                ref snapshot.GetCore(index);

            if ((instance.Visibility &
                 RenderVisibilityMask.World) == 0 ||
                instance.VfxFeature.IsSpecified)
            {
                continue;
            }

            if (instance.UnitFeature.IsSpecified)
            {
                PlayerId owner =
                    instance.Selectable.Owner;
                // A fallen soldier is not a unit.
                if (!owner.IsSpecified || instance.Motion?.IsDying == true)
                {
                    continue;
                }

                bool friendly =
                    owner == localPlayer;
                RtsMinimapSymbolKind kind =
                    friendly
                        ? RtsMinimapSymbolKind.FriendlyUnit
                        : RtsMinimapSymbolKind.VisibleEnemy;
                bool isSelected =
                    selected.Contains(
                        instance.Entity);
                bool isActiveGroup =
                    friendly &&
                    activeGroup.Contains(
                        instance.Entity);

                symbols.Add(
                    new RtsMinimapSymbol(
                        kind,
                        RtsUiIconCatalog.ResolveMinimap(
                            kind),
                        instance.Transform.Position,
                        instance.Entity,
                        true,
                        isSelected,
                        IsAir: instance.UnitFeature.IsAirborne)
                    { Side = friendly ? MapSide.Own : MapSide.Enemy, Type = MapSymbolCatalog.Unit(instance.UnitFeature.Unit) });

                if (isSelected ||
                    isActiveGroup)
                {
                    symbols.Add(
                        new RtsMinimapSymbol(
                            RtsMinimapSymbolKind.SelectedGroup,
                            RtsUiIcon.MinimapSelectedGroup,
                            instance.Transform.Position,
                            instance.Entity,
                            true,
                            isSelected,
                            isActiveGroup));
                }

                continue;
            }

            if (instance.BuildingFeature.IsCollapsing) continue;
            if (instance.BuildingFeature.IsSpecified)
            {
                PlayerId owner =
                    instance.Selectable.Owner;
                BuildingId building =
                    instance.BuildingFeature.Building;
                RtsMinimapSymbolKind kind =
                    building == BuildingIds.CommandCore
                        ? RtsMinimapSymbolKind.CommandStructure
                        : building is var depot &&
                          (depot == BuildingIds.SupplyDepot ||
                           depot == BuildingIds.StorageDepot)
                            ? RtsMinimapSymbolKind.Depot
                            : RtsMinimapSymbolKind.Building;
                bool isSelected =
                    selected.Contains(
                        instance.Entity);

                symbols.Add(
                    new RtsMinimapSymbol(
                        kind,
                        RtsUiIconCatalog.ResolveMinimap(
                            kind),
                        instance.Transform.Position,
                        instance.Entity,
                        true,
                        isSelected)
                    { Side = owner == localPlayer ? MapSide.Own : owner.IsSpecified ? MapSide.Enemy : MapSide.Neutral, Type = MapSymbolCatalog.Building(building),
                        IsFieldWork = MapSymbolCatalog.IsFieldWork(building) });

                if (building == BuildingIds.CommandCore)
                {
                    symbols.Add(
                        new RtsMinimapSymbol(
                            RtsMinimapSymbolKind.Objective,
                            RtsUiIcon.MinimapObjective,
                            instance.Transform.Position,
                            instance.Entity,
                            true,
                            isSelected));

                    if (owner == localPlayer &&
                        snapshot.PlayerExperience is
                            PlayerExperienceSnapshot experience &&
                        (experience.Alerts &
                         (PlayerAlertState.CommandCoreDamaged |
                          PlayerAlertState.CommandCoreDestroyed)) != 0)
                    {
                        symbols.Add(
                            new RtsMinimapSymbol(
                                RtsMinimapSymbolKind.AttackNotification,
                                RtsUiIcon.MinimapAttackNotification,
                                instance.Transform.Position,
                                instance.Entity,
                                true,
                                isSelected));
                    }
                }

                if (isSelected)
                {
                    symbols.Add(
                        new RtsMinimapSymbol(
                            RtsMinimapSymbolKind.SelectedGroup,
                            RtsUiIcon.MinimapSelectedGroup,
                            instance.Transform.Position,
                            instance.Entity,
                            true,
                            true));
                }

                continue;
            }

            if (instance.WorldFeature.IsSpecified &&
                instance.WorldFeature.Kind ==
                    WorldPresentationKind.ResourceDeposit)
            {
                symbols.Add(
                    new RtsMinimapSymbol(
                        RtsMinimapSymbolKind.Resource,
                        RtsUiIconCatalog.ResolveWorldResource(
                            instance.WorldFeature.Visual),
                        instance.Transform.Position,
                        instance.Entity,
                        true,
                        false));
            }
        }

        foreach (TargetMarkView mark in snapshot.Marks.Targets)
        {
            int index = symbols.FindIndex(symbol => symbol.Entity == mark.Target);
            if (index >= 0) symbols[index] = symbols[index] with { IsMarked = true };
        }

        FactionIntelligenceSnapshot? intelligence =
            snapshot.Intelligence;
        if (intelligence is not null)
        {
            for (int index = 0; index < intelligence.Cells.Count; index++)
            {
                var cell = intelligence.Cells[index];
                fogCells.Add(new RtsFogCell(cell.Cell, RtsFogPresentation.Resolve(cell.State)));
            }
            for (int index = 0;
                 index < intelligence.Contacts.Count;
                 index++)
            {
                IntelligenceContact contact =
                    intelligence.Contacts[index];

                if (contact.State != IntelligenceState.Detected &&
                    contact.IsCurrent || AirGroundMarks.IsOld(contact, intelligence))
                {
                    continue;
                }

                RtsUiIcon type = MapSymbolCatalog.Report(contact.IdentityKey);
                symbols.Add(
                    new RtsMinimapSymbol(
                        RtsMinimapSymbolKind.DetectedContact,
                        RtsUiIcon.MinimapDetectedContact,
                        contact.LastKnownPosition,
                        EntityId.Invalid,
                        contact.IsCurrent,
                        false,
                        IsAir: contact.IsAir)
                    { Side = MapSymbolCatalog.IsType(type) ? MapSide.Enemy : MapSide.Unknown, Type = type });
            }
        }
    }

    public static Vector2 NormalizeWorldPosition(
        Vector3 position,
        in AxisAlignedBounds worldBounds)
    {
        float width =
            worldBounds.Maximum.X -
            worldBounds.Minimum.X;
        float depth =
            worldBounds.Maximum.Z -
            worldBounds.Minimum.Z;

        if (!float.IsFinite(width) ||
            !float.IsFinite(depth) ||
            width <= 0.0f ||
            depth <= 0.0f)
        {
            return Vector2.Zero;
        }

        return new Vector2(
            Math.Clamp(
                (position.X -
                 worldBounds.Minimum.X) /
                width,
                0.0f,
                1.0f),
            Math.Clamp(
                (position.Z -
                 worldBounds.Minimum.Z) /
                depth,
                0.0f,
                1.0f));
    }
}

internal readonly record struct RtsMinimapFrame(AxisAlignedBounds WorldBounds, float IntelligenceCellSizeMeters,
    IReadOnlyList<RtsFogCell> FogCells, IReadOnlyList<RtsMinimapSymbol> Symbols);

/// <summary>Render-owner scratch; frame lists are borrowed until the next update and must not be published.</summary>
internal sealed class RtsMinimapScratch
{
    private readonly HashSet<EntityId> _selected = [];
    private readonly HashSet<EntityId> _activeGroup = [];
    private readonly List<RtsMinimapSymbol> _symbols = [];
    private readonly List<RtsFogCell> _fogCells = [];

    public RtsMinimapFrame Update(PresentationSnapshot snapshot, in AxisAlignedBounds bounds,
        PlayerId player, IReadOnlyCollection<EntityId> selected, IReadOnlyCollection<EntityId> activeGroup)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!player.IsSpecified) throw new ArgumentException("Minimap mapping requires a local player.", nameof(player));
        FillSet(_selected, selected);
        FillSet(_activeGroup, activeGroup);
        RtsMinimapModelBuilder.Populate(snapshot, _selected, _activeGroup, _symbols, _fogCells, player);
        return new RtsMinimapFrame(bounds,
            snapshot.Intelligence?.CellSizeMeters ?? IntelligenceGridSettings.DefaultCellSizeMeters, _fogCells, _symbols);
    }

    private static void FillSet(HashSet<EntityId> target, IReadOnlyCollection<EntityId> source)
    {
        target.Clear();
        if (source is IReadOnlyList<EntityId> indexed)
        {
            for (int index = 0; index < indexed.Count; index++) target.Add(indexed[index]);
        }
        else if (source is HashSet<EntityId> set)
        {
            foreach (EntityId entity in set) target.Add(entity);
        }
        else
        {
            foreach (EntityId entity in source) target.Add(entity);
        }
    }
}

public readonly record struct RtsInformationLayerView(
    bool MinimapEnabled,
    StrategicOverlayMode OverlayMode,
    RtsCursorKind Cursor,
    bool HasPointer,
    Vector2 PointerPosition,
    bool IsDragSelecting,
    Vector2 DragStart,
    Vector2 DragCurrent,
    EntityId[] SelectedEntities,
    bool MinimapPointerCaptured = false,
    bool MinimapPointerWorldValid = false,
    Vector3 MinimapPointerWorldTarget = default,
    bool MinimapCameraDragging = false)
{
    public HudRect MinimapBounds { get; init; }
    public HudViewMode View { get; init; }
    public RtsCommandMarkerView MovementFeedback { get; init; }
    public RtsCommandMarkerView TacticalFeedback { get; init; }

    public static RtsInformationLayerView Empty =>
        new(
            true,
            StrategicOverlayMode.None,
            RtsCursorKind.Default,
            false,
            Vector2.Zero,
            false,
            Vector2.Zero,
            Vector2.Zero,
            []);
}

public sealed class RtsInformationLayerController
{
    private bool _minimapWanted = true;

    /// <summary>The minimap belongs to the full interface only. The player's choice is kept for the return to it.</summary>
    public bool MinimapEnabled => _minimapWanted && View == HudViewMode.Full;

    public HudViewMode View { get; private set; }

    /// <summary>Changes to this view, or back to the full interface when it is already on.</summary>
    public void ToggleView(HudViewMode view) => View = View == view ? HudViewMode.Full : view;

    public void ShowAll() => View = HudViewMode.Full;

    public StrategicOverlayMode OverlayMode { get; private set; } =
        StrategicOverlayMode.None;

    public void ToggleMinimap() =>
        _minimapWanted =
            !_minimapWanted;

    public void SetOverlay(
        StrategicOverlayMode mode)
    {
        if (!Enum.IsDefined(
                mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode));
        }

        OverlayMode =
            mode;
    }

    public void CycleOverlay()
    {
        OverlayMode =
            OverlayMode switch
            {
                StrategicOverlayMode.None =>
                    StrategicOverlayMode.Logistics,
                StrategicOverlayMode.Logistics =>
                    StrategicOverlayMode.Conveyors,
                StrategicOverlayMode.Conveyors =>
                    StrategicOverlayMode.Cargo,
                StrategicOverlayMode.Cargo =>
                    StrategicOverlayMode.FieldLogistics,
                StrategicOverlayMode.FieldLogistics =>
                    StrategicOverlayMode.Supply,
                StrategicOverlayMode.Supply =>
                    StrategicOverlayMode.Sensors,
                StrategicOverlayMode.Sensors =>
                    StrategicOverlayMode.Navigation,
                StrategicOverlayMode.Navigation =>
                    StrategicOverlayMode.Power,
                StrategicOverlayMode.Power =>
                    StrategicOverlayMode.Front,
                StrategicOverlayMode.Front =>
                    StrategicOverlayMode.All,
                _ =>
                    StrategicOverlayMode.None
            };
    }
}
