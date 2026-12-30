using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>An attack drone dives onto an enemy tank while its team kneels. An enemy drone comes for an own truck, which the display warns of.</summary>
internal static class StrikeDroneReferenceScene
{
    private const int LongestWaitTicks = 600;
    private const float DiveHeightMeters = 20;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        EntityId team = Unit(UnitIds.DroneTeam, VisualReferenceScene.OwnSide, -52, -34);
        EntityId tank = Unit(UnitIds.MainBattleTank, VisualReferenceScene.OtherSide, 8, 2);
        EntityId truck = Unit(UnitIds.CargoTruck, VisualReferenceScene.OwnSide, -14, 16);
        Unit(UnitIds.DroneTeam, VisualReferenceScene.OtherSide, 60, 70);
        // The tank has used its smoke before and only drives by.
        entities.RemoveComponent<SmokeLauncher>(tank);
        entities.SetComponent(tank, new FirePolicyState(FirePolicy.HoldFire));
        session.Interaction.SetSelection([team]);
        for (int tick = 0; tick < LongestWaitTicks && !Dives(); tick++) session.Run(1);

        PresentationSnapshot snapshot = session.Capture();
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(snapshot);
        world.Update(buffer);
        var draw = new DebugDraw { Enabled = true };
        AirGroundMarks.Draw(draw, world, 1, match.Terrain, VisualReferenceScene.OwnSide, new());
        snapshot.Strikes.Draw(draw, world, 1);
        Vector3 target = session.Ground(Target);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.StrikeDrone, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.StrikeDrone, target, snapshot, default, fingerprint) { Overlay = new(draw, default, StrategicOverlayMode.None) };

        // The own drone is close above the tank and the enemy one has been noticed.
        bool Dives()
        {
            bool low = false, warned = false;
            foreach (EntityId drone in entities.Query<StrikeDrone>(QueryIterationOrder.StableByEntityIndex))
            {
                StrikeDrone strike = entities.GetComponent<StrikeDrone>(drone);
                if (strike.Target == tank && strike.Phase == StrikePhase.Dive)
                    low |= entities.GetComponent<WorldTransform>(drone).Position.Y - entities.GetComponent<WorldTransform>(tank).Position.Y < DiveHeightMeters;
                warned |= strike.Target == truck && strike.Warned;
            }

            return low && warned;
        }

        EntityId Unit(UnitId unit, PlayerId owner, float x, float z)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            return match.UnitFactory.Create(definition, session.Ground(Target + new Vector3(x, 0, z)) + Vector3.UnitY * definition.Movement.HeightOffset, owner);
        }
    }
}
