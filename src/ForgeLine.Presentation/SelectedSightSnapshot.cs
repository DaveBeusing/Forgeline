using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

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

    internal static SelectedSightSnapshot? Capture(SimulationContext context, PresentationExtractionContext extraction,
        IReadOnlyList<EntityId> selected)
    {
        EntityRegistry entities = context.Entities;
        MatchRuntime scenario = extraction.Scenario;
        SelectedSightSnapshot? result = null;
        bool infantry = false;
        foreach (EntityId id in selected)
        {
            if (!entities.IsAlive(id) || !entities.TryGetComponent(id, out ControllableEntity control) ||
                control.Owner != extraction.Player || !entities.TryGetComponent(id, out WorldTransform pose)) continue;
            infantry |= entities.HasComponent<UnitIdentity>(id) &&
                entities.TryGetComponent(id, out Targetable target) && target.Class == TargetClass.Infantry;
            if (result is null)
            {
                float visual = entities.TryGetComponent(id, out VisualSensorState sensor) ? sensor.RangeMeters : 0;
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
        return result is null ? null : result with { SelectionHasInfantry = infantry };
    }
}
