using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;

namespace ForgeLine.Presentation;

/// <summary>Two patrols that meet: a missile on its way, a chase with the gun, or who controls the airspace over the sectors.</summary>
internal static class FighterReferenceScene
{
    private const int LongestWaitTicks = 3_000;
    private const float HighMeters = 190, MissileMeters = 35, ChaseMeters = 95;
    private static readonly Vector3 Target = new(312, 0, 1224), North = new(900, 0, 760), Junction = new(1080, 0, 1536);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.FighterMissile or VisualReferenceSceneKind.FighterChase or VisualReferenceSceneKind.FighterAirspace;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        bool map = kind == VisualReferenceSceneKind.FighterAirspace;
        EntityId own = Fly(new(0, 0, -520), 0, VisualReferenceScene.OwnSide), wing = Fly(new(45, 0, -560), 0, VisualReferenceScene.OwnSide);
        bool chase = kind == VisualReferenceSceneKind.FighterChase;
        EntityId enemy = Fly(new(0, 0, map ? 900 : chase ? -430 : 420), chase ? 0 : MathF.PI, VisualReferenceScene.OtherSide);
        EntityId other = enemy;
        Watch(Target);
        if (map)
        {
            // Air defence of both sides around the junction, and of the enemy alone further north.
            foreach (Vector3 post in new[] { North, North + new Vector3(50, 0, 0), Junction }) Stand(post, VisualReferenceScene.OtherSide);
            Stand(Junction - new Vector3(120, 0, 0), VisualReferenceScene.OwnSide);
            Watch(North);
            Watch(Junction);
        }

        session.Interaction.SetSelection([own]);
        if (map) session.Interaction.SetStrategicOverlay(StrategicOverlayMode.Front);
        session.Run(4);
        Patrol(VisualReferenceScene.OwnSide, [own, wing], map ? new(-60, 0, 250) : default);
        Patrol(VisualReferenceScene.OtherSide, [enemy], new(0, 0, map || chase ? 900 : 0));
        if (map) session.Run(160);
        else for (int tick = 0; tick < LongestWaitTicks && !Shows(); tick++) session.Run(1);

        PresentationSnapshot snapshot = session.Capture();
        // The picture shows the fighter and what it fires at or what it fired.
        Vector3 target = map ? session.Ground((North + Junction) / 2) : (Place(own) + Place(other)) / 2;
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        var scene = new VisualReferenceScene(kind, target, snapshot, default, fingerprint);
        return map ? scene with { Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.Front) } : scene;

        Vector3 Place(EntityId unit) => entities.IsAlive(unit) ? entities.GetComponent<WorldTransform>(unit).Position : session.Ground(Target);

        bool Shows() => chase
            ? entities.TryGetComponent(own, out AirFighter fighter) && fighter is { Step: AirCombatStep.Gun, FiresGun: true, Rounds: < 190 } && entities.IsAlive(enemy) && Vector3.Distance(Place(own), Place(enemy)) < ChaseMeters && Follows()
            : HasFired();

        // It sits behind the other one and does not meet it head-on.
        bool Follows() => Vector3.Dot(Vector3.Normalize(entities.GetComponent<AirMovementState>(own).Velocity), Vector3.Normalize(entities.GetComponent<AirMovementState>(enemy).Velocity)) > 0.6f;

        bool HasFired()
        {
            foreach (EntityId missile in entities.Query<SeekingMissile, ProjectileState>())
                if (entities.GetComponent<ProjectileState>(missile).Source == own && Vector3.Distance(Place(own), Place(missile)) > MissileMeters)
                {
                    other = missile;
                    return true;
                }

            return false;
        }

        EntityId Fly(Vector3 offset, float heading, PlayerId side)
        {
            Vector3 place = session.Ground(Target + offset) + Vector3.UnitY * HighMeters, ahead = new(MathF.Sin(heading), 0, MathF.Cos(heading));
            EntityId made = match.UnitFactory.Create(match.Services.UnitDefinitions[UnitIds.Fighter], place, side);
            entities.SetComponent(made, entities.GetComponent<WorldTransform>(made) with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, heading) });
            entities.SetComponent(made, AirMovementState.At(place) with { HeadingRadians = heading, Height = FlightHeight.High, Velocity = ahead * 100 });
            foreach ((InventoryId stock, ResourceId resource) in new[] { (entities.GetComponent<UnitFuelState>(made).InventoryId, ResourceIds.Fuel), (entities.GetComponent<AmmunitionState>(made).InventoryId, ResourceIds.Ammunition) })
                match.Inventories.Add(stock, resource, match.Inventories.GetAddableQuantity(stock, resource, 1000));
            return made;
        }

        void Stand(Vector3 place, PlayerId side)
        {
            UnitDefinition flak = match.Services.UnitDefinitions[UnitIds.FlakTank];
            match.UnitFactory.Create(flak, session.Ground(place) + Vector3.UnitY * flak.Movement.HeightOffset, side);
        }

        void Patrol(PlayerId side, EntityId[] units, Vector3 offset)
        {
            var now = match.Simulation.CurrentTick;
            match.Simulation.SubmitCommand(new MoveEntitiesCommand(side, units, session.Ground(Target + offset), now, shape: new MoveShape { Flight = FlightOrderKind.Patrol }), now.Next());
        }

        // The own side sees everything in the air around the place.
        void Watch(Vector3 around)
        {
            EntityId eyes = entities.CreateEntity();
            entities.AddComponent(eyes, new WorldTransform(session.Ground(around) + Vector3.UnitY * 60, Quaternion.Identity, Vector3.One));
            entities.AddComponent(eyes, new VisualSensorState(new((uint)VisualReferenceScene.OwnSide.Value), 1_600));
        }
    }
}
