using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

public sealed partial class PresentationExtractor
{
    private NavigationDiagnosticSnapshot? CaptureNavigationDiagnostics(SimulationContext context)
    {
        if (_extraction is null) return null;
        var visible = new List<EntityId>();
        EntityRegistry entities = context.Entities;
        foreach (EntityId entity in entities.Query<VisualIdentity>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!OwnedEntityVisibility.IsDrawn(entities, entity, _extraction.Player) ||
                entities.TryGetComponent(entity, out ControllableEntity control) && control.Category == ControllableEntityCategory.None ||
                ResolveUnitPresentationState(entities, entity, default).IsWreck) continue;
            if (visible.Count == 4096) return null;
            visible.Add(entity);
        }
        return _extraction.Scenario.Services.GroundMovement.CaptureNavigationDiagnostics(_extraction.Scenario, context,
            _extraction.Player, visible.ToArray());
    }
}
