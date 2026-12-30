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

/// <summary>A jamming vehicle works between trucks. An enemy drone and an own one have lost their link and come down.</summary>
internal static class JammingReferenceScene
{
    private const int LongestWaitTicks = 600;
    private const float PictureHeightMeters = 14;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        EntityId jammer = Unit(UnitIds.JammingVehicle, VisualReferenceScene.OwnSide, 0, 0);
        Unit(UnitIds.CargoTruck, VisualReferenceScene.OwnSide, -14, 10);
        Unit(UnitIds.SupplyTruck, VisualReferenceScene.OwnSide, 14, 12);
        EntityId own = Unit(UnitIds.ReconTeam, VisualReferenceScene.OwnSide, -24, -16), enemy = Unit(UnitIds.ReconTeam, VisualReferenceScene.OtherSide, 150, 90);
        entities.SetComponent(own, new FirePolicyState(FirePolicy.HoldFire));
        entities.SetComponent(enemy, new FirePolicyState(FirePolicy.HoldFire));
        session.Interaction.SetSelection([jammer]);
        session.Run(1);
        Send(own, VisualReferenceScene.OwnSide, session.Ground(Target + new Vector3(-18, 0, 26)));
        Send(enemy, VisualReferenceScene.OtherSide, session.Ground(Target + new Vector3(20, 0, 24)));
        session.Run(260);
        match.Simulation.SubmitCommand(new SwitchJammerCommand(VisualReferenceScene.OwnSide, [jammer], on: true, match.Simulation.CurrentTick), match.Simulation.CurrentTick.Next());
        session.Run(60);
        // Both drones go down. The picture is taken shortly before the first one lands.
        for (int tick = 0; tick < LongestWaitTicks && !AreLow(); tick++) session.Run(1);

        PresentationSnapshot snapshot = session.Capture();
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(snapshot);
        world.Update(buffer);
        var draw = new DebugDraw { Enabled = true };
        AirGroundMarks.Draw(draw, world, 1, match.Terrain, VisualReferenceScene.OwnSide, new());
        snapshot.Jamming.Draw(draw, world, 1, match.Terrain);
        Vector3 target = session.Ground(Target) + Vector3.UnitY * 12;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.Jamming, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.Jamming, target, snapshot, default, fingerprint) { Overlay = new(draw, default, StrategicOverlayMode.None) };

        bool AreLow()
        {
            foreach (EntityId drone in entities.Query<DroneLink, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            {
                Vector3 place = entities.GetComponent<WorldTransform>(drone).Position;
                if (place.Y - session.Ground(place).Y < PictureHeightMeters) return true;
            }

            return false;
        }

        EntityId Unit(UnitId unit, PlayerId owner, float x, float z)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            return match.UnitFactory.Create(definition, session.Ground(Target + new Vector3(x, 0, z)) + Vector3.UnitY * definition.Movement.HeightOffset, owner);
        }

        void Send(EntityId from, PlayerId owner, Vector3 place) => match.Simulation.SubmitCommand(new MoveEntitiesCommand(owner, [from], place, match.Simulation.CurrentTick,
            shape: new MoveShape { Drone = DroneOrderKind.Watch }), match.Simulation.CurrentTick.Next());
    }
}
