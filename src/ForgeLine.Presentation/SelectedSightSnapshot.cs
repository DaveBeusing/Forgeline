using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Navigation;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Copied ranges of the first selected own unit that can see or fire. Zero means that the unit lacks the ability.
/// </summary>
public sealed record SelectedSightSnapshot(SimulationSessionId Session, EntityId Entity, Vector3 Position,
    float HeightAboveGround, float VisualRangeMeters, float WeaponRangeMeters,
    float ArtilleryMinimumMeters, float ArtilleryMaximumMeters, bool SelectionHasInfantry)
{
    /// <summary>How far the unit ducks under fire.</summary>
    public float LoweredMeters { get; init; }

    public const float CoverRadiusMeters = 40;
    public const int MaximumCoverSpots = 64;

    /// <summary>The nearest places beside walls, wrecks, trees and in craters that the first selected squad can use.</summary>
    public IReadOnlyList<CoverSpot> CoverSpots { get; init; } = [];

    /// <summary>What the selected crews cover with weapons that are set up or on the way to it.</summary>
    public IReadOnlyList<WeaponArc> WeaponArcs { get; init; } = [];

    /// <summary>The drones of the selected teams, also while they are not in the air.</summary>
    public IReadOnlyList<DroneView> Drones { get; init; } = [];

    private static CoverSpot[] FindCover(MatchRuntime scenario, Vector3 position)
    {
        var grid = scenario.Services.Navigation.World.Grid;
        var foot = NavigationCapabilities.For(NavigationMovementClass.Infantry);
        var spots = new List<CoverSpot>();
        scenario.Services.Cover.FindSpots(position, CoverRadiusMeters, spots);
        return [.. spots.Where(spot => grid.IsOpenGround(spot.Position, foot))
            .OrderBy(spot => Vector3.DistanceSquared(spot.Position, position)).Take(MaximumCoverSpots)];
    }

    internal static SelectedSightSnapshot? Capture(SimulationContext context, PresentationExtractionContext extraction,
        IReadOnlyList<EntityId> selected)
    {
        EntityRegistry entities = context.Entities;
        MatchRuntime scenario = extraction.Scenario;
        SelectedSightSnapshot? result = null;
        bool infantry = false;
        Vector3 squad = default;
        foreach (EntityId id in selected)
        {
            if (!entities.IsAlive(id) || !entities.TryGetComponent(id, out ControllableEntity control) ||
                control.Owner != extraction.Player || !entities.TryGetComponent(id, out WorldTransform pose)) continue;
            if (!infantry && entities.HasComponent<UnitIdentity>(id) &&
                entities.TryGetComponent(id, out Targetable target) && target.Class == TargetClass.Infantry)
            {
                infantry = true;
                squad = pose.Position;
            }
            if (result is null)
            {
                float visual = entities.TryGetComponent(id, out VisualSensorState sensor) ? UnitExperienceRules.SensorOf(entities, id, sensor).RangeMeters : 0;
                float weapon = entities.TryGetComponent(id, out WeaponState state) &&
                    scenario.Services.Weapons.TryGet(state.WeaponId, out WeaponDefinition? direct) && direct is not null ? direct.RangeMeters : 0;
                ArtilleryWeaponDefinition? artillery = null;
                if (entities.TryGetComponent(id, out ArtilleryCapability capability))
                    scenario.Services.ArtilleryWeapons.TryGet(capability.WeaponId, out artillery);
                if (visual > 0 || weapon > 0 || artillery is not null)
                    result = new(scenario.Simulation.SessionId, id, pose.Position,
                        scenario.Terrain.TrySampleHeight(pose.Position.X, pose.Position.Z, out float ground) ? pose.Position.Y - ground : 0,
                        visual, weapon, artillery?.MinimumRangeMeters ?? 0, artillery?.MaximumRangeMeters ?? 0, false)
                    { LoweredMeters = InfantryEyes.Lowered(entities, id) };
            }
            if (result is not null && infantry) break;
        }
        return result is null ? null : result with
        {
            SelectionHasInfantry = infantry,
            CoverSpots = infantry ? FindCover(scenario, squad) : [],
            WeaponArcs = WeaponArc.Capture(context, extraction, selected),
            Drones = DroneView.Capture(context, extraction, selected)
        };
    }
}
