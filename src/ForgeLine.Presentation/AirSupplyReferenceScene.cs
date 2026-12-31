using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Transport helicopters that carry loads from the real stock of the base: on their way, and at a supply point with a platoon around it.</summary>
internal static class AirSupplyReferenceScene
{
    private const int LongestWaitTicks = 4_000;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.HelicopterLoad or VisualReferenceSceneKind.HelicopterCrates;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        bool shows = kind == VisualReferenceSceneKind.HelicopterCrates;
        CargoLoad[] loads = shows ? [CargoLoad.Ammunition, CargoLoad.Materials, CargoLoad.Replacements] : [CargoLoad.Ammunition, CargoLoad.Materials];
        EntityId[] helicopters = [.. loads.Select((_, index) => Unit(UnitIds.TransportHelicopter, new(-70 + index * 30, 0, -70)))];
        if (shows)
        {
            Unit(UnitIds.MainBattleTank, new(-17, 0, 12)); Unit(UnitIds.MainBattleTank, new(16, 0, 17));
            Unit(UnitIds.InfantryFightingVehicle, new(1, 0, 24)); Unit(UnitIds.RifleSquad, new(-9, 0, 19)); Unit(UnitIds.RifleSquad, new(12, 0, -13));
        }

        session.Interaction.SetSelection(helicopters);
        session.Run(2);
        Vector3 goal = session.Ground(Target);
        for (int index = 0; index < loads.Length; index++)
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(VisualReferenceScene.OwnSide, [helicopters[index]], goal, match.Simulation.CurrentTick,
                shape: new MoveShape { Transport = TransportOrder.Deliver, Load = loads[index] }), match.Simulation.CurrentTick.Next());

        // The picture shows a load in the middle of its way, or the last one just before it stands on the ground.
        for (int tick = 0; tick < LongestWaitTicks && !(shows ? IsSettingDownTheLast() : IsOnTheWay(helicopters[0])); tick++) session.Run(1);

        PresentationSnapshot snapshot = session.Capture();
        DebugDraw? draw = null;
        Vector3 target;
        if (shows)
        {
            snapshot.Crates.Draw(draw = new DebugDraw { Enabled = true });
            target = snapshot.Crates.Crates.Count > 0 ? session.Ground(snapshot.Crates.Crates[0].Position) + Vector3.UnitY * 5 : goal;
        }
        else target = entities.GetComponent<WorldTransform>(helicopters[0]).Position - Vector3.UnitY * 6;

        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint) { Overlay = draw is null ? null : new(draw, default, StrategicOverlayMode.None) };

        bool IsOnTheWay(EntityId unit) => entities.HasComponent<SlungLoad>(unit) && entities.GetComponent<AirMovementState>(unit).Velocity.Length() > AirSupplyRules.LoadedSpeed - 2 &&
            Vector3.Distance(entities.GetComponent<WorldTransform>(unit).Position, goal) < 260;

        bool IsSettingDownTheLast()
        {
            double lies = 0;
            foreach (EntityId crate in entities.Query<SupplyCrate>()) lies += match.Inventories.GetTotalQuantity(entities.GetComponent<SupplyCrate>(crate).InventoryId);
            if (lies < AirSupplyRules.LoadQuantity * (loads.Length - 1.5)) return false;
            foreach (EntityId unit in entities.Query<LiftOrder>()) if (entities.GetComponent<LiftOrder>(unit).Stage == LiftStage.Unloading) return true;
            return false;
        }

        EntityId Unit(UnitId unit, Vector3 offset)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            return match.UnitFactory.Create(definition, session.Ground(Target + offset) + Vector3.UnitY * definition.Movement.HeightOffset, VisualReferenceScene.OwnSide);
        }
    }
}
