using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>An airfield with two holes in its runway, or the plan of one with the places that suit it.</summary>
internal static class AirfieldReferenceScene
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.Airfield or VisualReferenceSceneKind.AirfieldPlan;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(VisualReferenceScene.OwnSide, TechnologyCapabilityIds.JetPower, TechnologyIds.JetPower, match.Simulation.CurrentTick));
        session.Run(2);
        BuildingPlacementResult site = AirfieldSites.Find(match.Services.BuildingPlacement, entities, VisualReferenceScene.OwnSide, 1)[0];
        ReferenceOverlay? overlay = null;
        if (kind == VisualReferenceSceneKind.Airfield)
        {
            EntityId field = session.Build(BuildingIds.Airfield, site.GroundPosition, site.Orientation);
            Crater(new(AirfieldGeometry.RunwayX + 4, 34), 0);
            Crater(new(AirfieldGeometry.RunwayX - 5, -6), .6);
            session.Run(2);

            void Crater(Vector2 place, double filled)
            {
                entities.AddComponent(entities.CreateEntity(), new RunwayCrater(field, place, filled, match.Simulation.CurrentTick));
                Airfield state = entities.GetComponent<Airfield>(field);
                entities.SetComponent(field, state with { Craters = state.Craters + 1, LastHit = match.Simulation.CurrentTick });
            }
        }
        else
        {
            session.Interaction.RequestPlacementPreview(VisualReferenceScene.OwnSide, BuildingIds.Airfield, site.GroundPosition, site.Orientation);
            session.Run(1);
        }

        PresentationSnapshot snapshot = session.Capture();
        if (snapshot.PlacementPreview is { Airfield: { } help } plan)
        {
            var draw = new DebugDraw { Enabled = true };
            BuildingConstructionDebugVisualization.DrawPreview(draw, plan.Preview, ForgeLineUiPalette.Ready, ForgeLineUiPalette.Critical);
            AirfieldPlacementView.Draw(draw, plan.Preview, help, ForgeLineUiPalette.Ready);
            overlay = new(draw, PlacementContextFeedback.Resolve(BuildingIds.Airfield, PlacementPreviewFreshness.Current, plan.Preview, snapshot), StrategicOverlayMode.None);
        }

        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target = site.GroundPosition, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        return new(kind, site.GroundPosition, snapshot, default, fingerprint) { Overlay = overlay };
    }
}
