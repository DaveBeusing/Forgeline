using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>
/// Transport helicopters with their squads, led by the same orders as in a match: on the ground while the squads get out,
/// above the ground while they come down on ropes, and the places that they would take before the player clicks.
/// </summary>
internal static class AirLiftReferenceScene
{
    private const int LongestWaitTicks = 3_000, SquadsEach = 4;
    private static readonly Vector3 Target = new(312, 0, 1224), Start = new(-90, 0, -60);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) =>
        kind is VisualReferenceSceneKind.HelicopterLanding or VisualReferenceSceneKind.HelicopterRopes or VisualReferenceSceneKind.HelicopterPlaces;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        bool shows = kind == VisualReferenceSceneKind.HelicopterPlaces;
        LiftTask task = kind == VisualReferenceSceneKind.HelicopterRopes ? LiftTask.Rope : LiftTask.Land;
        var units = new List<EntityId>();
        var helicopters = new List<EntityId>();
        for (int index = 0; index < (shows ? 3 : 2); index++)
        {
            Vector3 place = shows ? new((index - 1) * 26, 0, -14) : Start + new Vector3(index * 30, 0, 0);
            helicopters.Add(Unit(UnitIds.TransportHelicopter, place));
            if (shows) continue;
            for (int squad = 0; squad < SquadsEach; squad++) units.Add(Unit(squad == 3 ? UnitIds.MachineGunTeam : UnitIds.RifleSquad, place + new Vector3(squad * 5 - 8, 0, -14)));
        }

        units.AddRange(helicopters);
        session.Interaction.SetSelection([.. helicopters]);
        session.Run(2);
        Vector3 goal = session.Ground(Target);
        DebugDraw? draw = null;
        if (shows)
        {
            session.Interaction.SetLiftPreview(new(task, session.Ground(Target + new Vector3(0, 0, 22))));
            session.Run(1);
            session.Capture().Lift!.Draw(draw = new DebugDraw { Enabled = true });
        }
        else
        {
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(VisualReferenceScene.OwnSide, [.. units], goal, match.Simulation.CurrentTick,
                shape: new MoveShape { Transport = AirLiftRules.OrderOf(task) }), match.Simulation.CurrentTick.Next());
            // The picture shows the middle of the work: some squads are out and the next one is on its way.
            for (int tick = 0; tick < LongestWaitTicks && Riding() > SquadsEach * helicopters.Count - 3; tick++) session.Run(1);
            session.Run(task == LiftTask.Rope ? 22ul : 30ul);
        }

        PresentationSnapshot snapshot = session.Capture();
        Vector3 middle = Vector3.Zero;
        foreach (EntityId unit in helicopters) middle += entities.GetComponent<WorldTransform>(unit).Position / helicopters.Count;
        Vector3 target = shows ? session.Ground(Target + new Vector3(0, 0, 22)) : session.Ground(middle) + Vector3.UnitY * (task == LiftTask.Rope ? 12 : 1);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint) { Overlay = draw is null ? null : new(draw, default, StrategicOverlayMode.None) };

        int Riding()
        {
            int riding = entities.GetComponentCount<Passenger>();
            // Before they have all got in, nobody can get out.
            return entities.GetComponentCount<UnloadOrder>() == 0 ? int.MaxValue : riding;
        }

        EntityId Unit(UnitId unit, Vector3 offset)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            return match.UnitFactory.Create(definition, session.Ground(Target + offset) + Vector3.UnitY * definition.Movement.HeightOffset, VisualReferenceScene.OwnSide);
        }
    }
}
