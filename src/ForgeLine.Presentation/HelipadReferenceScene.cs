using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>A Helipad and a Field Helipad next to each other, built like in a match.</summary>
internal static class HelipadReferenceScene
{
    private const float SpacingMeters = 34;
    private const int LongestRing = 30;
    private static readonly Vector3 PowerPlantOffset = new(-40, 0, 45);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        entities.AddComponent(entities.CreateEntity(), new TechnologyCapabilityUnlock(VisualReferenceScene.OwnSide, TechnologyCapabilityIds.RotorFlight, TechnologyIds.RotorFlight, match.Simulation.CurrentTick));
        session.Run(2);
        Vector3 place = FindPlace();
        session.Build(BuildingIds.PowerPlant, session.Ground(place + PowerPlantOffset));
        session.Build(BuildingIds.Helipad, place);
        session.Build(BuildingIds.FieldHelipad, session.Ground(place + Vector3.UnitX * SpacingMeters));
        UnitDefinition engineer = match.Services.UnitDefinitions[UnitIds.CombatEngineer];
        match.UnitFactory.Create(engineer, session.Ground(place + new Vector3(SpacingMeters * .5f, 0, 6)) + Vector3.UnitY * engineer.Movement.HeightOffset, VisualReferenceScene.OwnSide);
        session.Run(200);

        PresentationSnapshot snapshot = session.Capture();
        Vector3 target = session.Ground(place + Vector3.UnitX * SpacingMeters * .5f);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.Helipads, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.Helipads, target, snapshot, default, fingerprint);

        Vector3 FindPlace()
        {
            Vector3 home = entities.GetComponent<WorldTransform>(match.GetBase(VisualReferenceScene.OwnSide).CommandCore).Position;
            for (int ring = 5; ring < LongestRing; ring++)
            for (int step = 0; step < 16; step++)
            {
                (float x, float z) = MathF.SinCos(step * MathF.Tau / 16);
                Vector3 first = session.Ground(home + new Vector3(x, 0, z) * (ring * 12));
                if (Fits(BuildingIds.PowerPlant, session.Ground(first + PowerPlantOffset)) && Fits(BuildingIds.Helipad, first) && Fits(BuildingIds.FieldHelipad, session.Ground(first + Vector3.UnitX * SpacingMeters))) return first;
            }

            throw new InvalidOperationException("The base has no room for two pads.");
        }

        bool Fits(BuildingId building, Vector3 position) =>
            match.Services.BuildingPlacement.Evaluate(entities, VisualReferenceScene.OwnSide, building, position, BuildingOrientation.North).IsValid;
    }
}
