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

/// <summary>
/// A recon team watches an enemy battery with its drone. A second drone comes back damaged.
/// The scene shows the link, the seen ground and the remaining time as a player with the first team selected sees them.
/// </summary>
internal static class ReconDroneReferenceScene
{
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        EntityId team = Unit(UnitIds.ReconTeam, VisualReferenceScene.OwnSide, -34, -22), other = Unit(UnitIds.ReconTeam, VisualReferenceScene.OwnSide, -40, -8);
        foreach (float x in (ReadOnlySpan<float>)[18, 32])
            Unit(UnitIds.MobileArtillery, VisualReferenceScene.OtherSide, x, 20);
        Unit(UnitIds.CargoTruck, VisualReferenceScene.OtherSide, 26, 30);
        session.Interaction.SetSelection([team]);
        session.Run(1);
        Send(team, session.Ground(Target + new Vector3(8, 0, 4)));
        Send(other, session.Ground(Target + new Vector3(60, 0, -10)));
        session.Run(220);
        EntityId hurt = entities.GetComponent<DroneLauncher>(other).Active;
        double full = entities.GetComponent<HealthState>(hurt).Maximum;
        entities.SetComponent(hurt, new HealthState(full * .5, full));
        match.Simulation.SubmitCommand(new MoveEntitiesCommand(VisualReferenceScene.OwnSide, [hurt], default, match.Simulation.CurrentTick, shape: new MoveShape { Drone = DroneOrderKind.Return }),
            match.Simulation.CurrentTick.Next());
        session.Run(60);

        PresentationSnapshot snapshot = session.Capture();
        var world = new RenderWorld();
        var buffer = new PresentationSnapshotBuffer();
        buffer.Publish(snapshot);
        world.Update(buffer);
        var draw = new DebugDraw { Enabled = true };
        AirGroundMarks.Draw(draw, world, 1, match.Terrain, VisualReferenceScene.OwnSide, new());
        snapshot.Marks.Draw(draw);
        DroneOverlay.Draw(draw, snapshot.SelectedSight!.Drones, world, 1, match.Terrain);
        // Between the ground and the drones, so that both are in the picture.
        Vector3 target = session.Ground(Target) + Vector3.UnitY * 28;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.ReconDrone, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.ReconDrone, target, snapshot, default, fingerprint) { Overlay = new(draw, default, StrategicOverlayMode.None) };

        EntityId Unit(UnitId unit, PlayerId owner, float x, float z)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            return match.UnitFactory.Create(definition, session.Ground(Target + new Vector3(x, 0, z)) + Vector3.UnitY * definition.Movement.HeightOffset, owner);
        }

        void Send(EntityId from, Vector3 place) => match.Simulation.SubmitCommand(new MoveEntitiesCommand(VisualReferenceScene.OwnSide, [from], place, match.Simulation.CurrentTick,
            shape: new MoveShape { Drone = DroneOrderKind.Watch }), match.Simulation.CurrentTick.Next());
    }
}
