using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;

namespace ForgeLine.Presentation;

/// <summary>An airfield with two holes in its runway and engineers next to it, the plan of one with the places that suit it, or the plan of an air strike from it.</summary>
internal static class AirfieldReferenceScene
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.Airfield or VisualReferenceSceneKind.AirfieldPlan or VisualReferenceSceneKind.FlightPlan;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(VisualReferenceScene.OwnSide, TechnologyCapabilityIds.JetPower, TechnologyIds.JetPower, match.Simulation.CurrentTick));
        session.Run(2);
        BuildingPlacementResult site = AirfieldSites.Find(match.Services.BuildingPlacement, entities, VisualReferenceScene.OwnSide, 1)[0];
        ReferenceOverlay? overlay = null;
        Vector3 middle = site.GroundPosition;
        if (kind == VisualReferenceSceneKind.Airfield)
        {
            EntityId field = session.Build(BuildingIds.Airfield, site.GroundPosition, site.Orientation);
            session.Build(BuildingIds.PowerPlant, FindPowerPlant());
            UnitDefinition engineer = match.Services.UnitDefinitions[UnitIds.CombatEngineer];
            Vector3 helper = AirfieldGeometry.ToWorld(entities.GetComponent<WorldTransform>(field), false, new(AirfieldGeometry.RunwayX - 22, -4), 0);
            match.UnitFactory.Create(engineer, session.Ground(helper) + Vector3.UnitY * engineer.Movement.HeightOffset, VisualReferenceScene.OwnSide);
            Crater(new(AirfieldGeometry.RunwayX + 4, 34), 0);
            Crater(new(AirfieldGeometry.RunwayX - 5, -6), .6);
            session.Run(40);

            Vector3 FindPowerPlant()
            {
                for (int step = 0; step < 32; step++)
                {
                    (float x, float z) = MathF.SinCos(step * MathF.Tau / 32);
                    Vector3 place = session.Ground(site.GroundPosition + new Vector3(x, 0, z) * 150);
                    if (match.Services.BuildingPlacement.Evaluate(entities, VisualReferenceScene.OwnSide, BuildingIds.PowerPlant, place, BuildingOrientation.North).IsValid) return place;
                }

                throw new InvalidOperationException("The base has no room for a power plant.");
            }

            void Crater(Vector2 place, double filled)
            {
                entities.AddComponent(entities.CreateEntity(), new RunwayCrater(field, place, filled, match.Simulation.CurrentTick));
                Airfield state = entities.GetComponent<Airfield>(field);
                entities.SetComponent(field, state with { Craters = state.Craters + 1, LastHit = match.Simulation.CurrentTick });
            }
        }
        else if (kind == VisualReferenceSceneKind.FlightPlan)
        {
            overlay = Strike(session, session.Build(BuildingIds.Airfield, site.GroundPosition, site.Orientation), site.GroundPosition, out middle);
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

        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target = middle, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        return new(kind, middle, snapshot, default, fingerprint) { Overlay = overlay };
    }

    /// <summary>Three aircraft on their stands and the pointer on a target behind known air defence.</summary>
    private static ReferenceOverlay Strike(ConveyorReferenceScene.Session session, EntityId field, Vector3 home, out Vector3 middle)
    {
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        UnitDefinition basis = match.Services.UnitDefinitions[UnitIds.ScoutVehicle];
        UnitDefinition aircraft = basis with { RequiredProductionCapability = UnitProductionCapability.Runway, Roles = UnitRole.Aircraft, Flight = new AirMovement(85, 45, 12, 0.6f, 24, 7, 24, 60, 140, 1), FuelCapacity = 240, FuelConsumptionPerMeter = 0, InitialFuelFraction = 1, InitialAmmunitionFraction = 1 };
        Vector3 ahead = (match.Terrain.WorldBounds.Minimum + match.Terrain.WorldBounds.Maximum) / 2 - home, side;
        ahead = Vector3.Normalize(ahead with { Y = 0 });
        side = new(ahead.Z, 0, -ahead.X);
        Vector3 goal = session.Ground(home + ahead * 520 + side * 60);
        middle = session.Ground(home + ahead * 210 - side * 110);
        var units = new EntityId[3];
        for (int stand = 0; stand < units.Length; stand++)
        {
            units[stand] = match.UnitFactory.Create(aircraft, session.Ground(home) + Vector3.UnitY * 60, VisualReferenceScene.OwnSide);
            entities.RemoveComponent<VisualIdentity>(units[stand]);
            entities.SetComponent(units[stand], new Aircraft(AircraftStep.Ready, AircraftWait.None, field, stand, match.Simulation.CurrentTick, 0, 0, false, false));
        }

        entities.SetComponent(field, entities.GetComponent<Airfield>(field) with { Stand0 = units[0], Stand1 = units[1], Stand2 = units[2] });
        UnitDefinition gun = match.Services.UnitDefinitions[UnitIds.AirDefenceTeam];
        EntityId defence = match.UnitFactory.Create(gun, session.Ground(goal - ahead * 90 - side * 60) + Vector3.UnitY * gun.Movement.HeightOffset, new PlayerId(2));
        match.Intelligence.Observe(new FactionId(1), defence, entities.GetComponent<IntelligenceSignature>(defence), entities.GetComponent<WorldTransform>(defence).Position, IntelligenceState.Identified, match.Simulation.CurrentTick);
        session.Run(1);
        FlightPreview plan = FlightPreview.Capture(entities, match.Services.AirFlights, units, new(FlightOrderKind.Strike, default, goal, null));
        var draw = new DebugDraw { Enabled = true };
        plan.Draw(draw);
        return new(draw, default, StrategicOverlayMode.None);
    }
}
