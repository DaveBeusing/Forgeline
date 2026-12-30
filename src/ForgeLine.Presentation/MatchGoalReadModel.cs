using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using System.Numerics;

namespace ForgeLine.Presentation;

/// <summary>What the player knows about the enemy command core, which has to be destroyed to win.</summary>
/// <param name="Found">It was identified at least once and is still on the map of the own side.</param>
/// <param name="Health">Share from 0 to 1 while it is in sight.</param>
public readonly record struct MatchGoalReadModel(bool Found, double? Health)
{
    internal static MatchGoalReadModel Capture(EntityRegistry entities, PresentationExtractionContext extraction, FactionIntelligenceSnapshot? intelligence)
    {
        if (intelligence is null) return default;
        bool found = false;
        double? health = null;
        for (int i = 0; i < intelligence.Contacts.Count; i++)
        {
            var contact = intelligence.Contacts[i];
            if (!contact.IsIdentified || !BattlefieldContactIdentity.TryGetBuilding(contact.IdentityKey, out BuildingId building) ||
                building != BuildingIds.CommandCore) continue;
            found = true;
            if (!contact.IsCurrent) continue;
            foreach (var participant in extraction.Scenario.MatchConfiguration.Participants)
            {
                if (participant.Player == extraction.Player) continue;
                EntityId core = extraction.Scenario.GetBase(participant.Player).CommandCore;
                if (entities.TryGetComponent(core, out WorldTransform place) &&
                    Vector3.DistanceSquared(place.Position, contact.LastKnownPosition) < 1 &&
                    entities.TryGetComponent(core, out HealthState state))
                    health = Math.Min(health ?? 1, state.Maximum > 0 ? Math.Clamp(state.Current / state.Maximum, 0, 1) : 0);
            }
        }
        return new(found, health);
    }
}
