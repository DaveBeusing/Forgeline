using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Two ground-attack aircraft over a convoy: bombs on their way down, rockets in flight, or one of them shot down.</summary>
internal static class GroundAttackReferenceScene
{
    private const int LongestWaitTicks = 1_600;
    private const float StartMeters = 640;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.GroundAttackBombs or VisualReferenceSceneKind.GroundAttackRockets or VisualReferenceSceneKind.GroundAttackWreck;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        AircraftLoad load = kind == VisualReferenceSceneKind.GroundAttackRockets ? AircraftLoad.Rockets : AircraftLoad.Bombs;
        EntityId[] aircraft = [Aircraft(new(0, 0, -StartMeters)), Aircraft(new(46, 0, -StartMeters - 40))];
        foreach ((UnitId unit, Vector3 offset) in new[] { (UnitIds.MainBattleTank, new Vector3(-6, 0, -14)), (UnitIds.CargoTruck, new Vector3(5, 0, 8)), (UnitIds.MainBattleTank, new Vector3(-3, 0, 30)) })
            Create(unit, session.Ground(Target + offset), VisualReferenceScene.OtherSide);
        Create(UnitIds.ReconTeam, session.Ground(Target + new Vector3(-60, 0, -90)), VisualReferenceScene.OwnSide);
        session.Interaction.SetSelection(aircraft);
        session.Run(4);
        if (kind == VisualReferenceSceneKind.GroundAttackWreck)
        {
            entities.SetComponent(aircraft[0], entities.GetComponent<HealthState>(aircraft[0]).ApplyDamage(new DamagePayload(10_000), out _));
            session.Run(200);
        }
        else
        {
            var now = match.Simulation.CurrentTick;
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(VisualReferenceScene.OwnSide, aircraft, session.Ground(Target), now, shape: new MoveShape(0) { Flight = FlightOrderKind.AttackRun }), now.Next());
            for (int tick = 0; tick < LongestWaitTicks && !Shows(); tick++) session.Run(1);
            // The bombs have left the wings and are on their way down.
            if (load == AircraftLoad.Bombs) session.Run(18);
        }

        PresentationSnapshot snapshot = session.Capture();
        Vector3 place = entities.IsAlive(aircraft[0]) ? entities.GetComponent<WorldTransform>(aircraft[0]).Position : session.Ground(Target);
        Vector3 target = kind switch
        {
            VisualReferenceSceneKind.GroundAttackBombs => place + new Vector3(0, -8, 6),
            VisualReferenceSceneKind.GroundAttackRockets => place + new Vector3(0, -6, 26),
            _ => place
        };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint);

        // All bombs have left, or the third rocket.
        bool Shows() => entities.GetComponent<AircraftPayload>(aircraft[0]) is { Loaded: true } payload && payload.Left <= (load == AircraftLoad.Rockets ? 5 : 0);

        EntityId Aircraft(Vector3 offset)
        {
            Vector3 place = session.Ground(Target + offset) + Vector3.UnitY * 50;
            EntityId made = Create(UnitIds.GroundAttackAircraft, place, VisualReferenceScene.OwnSide);
            entities.SetComponent(made, AirMovementState.At(place));
            entities.SetComponent(made, default(AircraftPayload) with { Wanted = load });
            return made;
        }

        EntityId Create(UnitId unit, Vector3 place, PlayerId side)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            EntityId made = match.UnitFactory.Create(definition, definition.Flight is null ? place + Vector3.UnitY * definition.Movement.HeightOffset : place, side);
            foreach ((InventoryId stock, ResourceId resource) in new[] { (entities.GetComponent<UnitFuelState>(made).InventoryId, ResourceIds.Fuel), (entities.GetComponent<AmmunitionState>(made).InventoryId, ResourceIds.Ammunition) })
                if (match.Inventories.Contains(stock)) match.Inventories.Add(stock, resource, match.Inventories.GetAddableQuantity(stock, resource, 1000));
            return made;
        }
    }
}
