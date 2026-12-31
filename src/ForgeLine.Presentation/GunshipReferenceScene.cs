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

/// <summary>Two gunships in a real fight against tanks: a missile leaves the wing, and rockets in a run.</summary>
internal static class GunshipReferenceScene
{
    private const int LongestWaitTicks = 1_600;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static bool Contains(VisualReferenceSceneKind kind) => kind is VisualReferenceSceneKind.GunshipHover or VisualReferenceSceneKind.GunshipRun;

    internal static VisualReferenceScene Create(VisualReferenceSceneKind kind, RuntimeAssetCatalog? assets)
    {
        using var session = new ConveyorReferenceScene.Session(assets);
        MatchRuntime match = session.Match;
        EntityRegistry entities = match.Simulation.Entities;
        bool run = kind == VisualReferenceSceneKind.GunshipRun;
        float distance = run ? 240 : 95;
        EntityId[] gunships = [Unit(UnitIds.Gunship, new(-16, 0, -distance), VisualReferenceScene.OwnSide), Unit(UnitIds.Gunship, new(20, 0, -distance - 12), VisualReferenceScene.OwnSide)];
        EntityId[] tanks = [Unit(UnitIds.MainBattleTank, new(-14, 0, 10), VisualReferenceScene.OtherSide), Unit(UnitIds.InfantryFightingVehicle, new(12, 0, 24), VisualReferenceScene.OtherSide),
            Unit(UnitIds.MainBattleTank, new(34, 0, 4), VisualReferenceScene.OtherSide)];
        Unit(UnitIds.ReconTeam, new(-20, 0, -120), VisualReferenceScene.OwnSide);
        session.Interaction.SetSelection(gunships);
        session.Run(4);
        Order();

        bool Shows() => run
            ? entities.GetComponent<Gunship>(gunships[0]).Step == GunshipStep.Run && Flying(DirectorateContent.WeaponIds.Rockets) >= 3
            : Flying(DirectorateContent.WeaponIds.AirMissile) >= 1;
        for (int tick = 0; tick < LongestWaitTicks && !Shows(); tick++) session.Run(1);
        if (!run) session.Run(2);

        PresentationSnapshot snapshot = session.Capture();
        Vector3 place = entities.GetComponent<WorldTransform>(gunships[0]).Position;
        Vector3 target = Vector3.Lerp(place, session.Ground(Target), run ? .12f : .28f);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { kind, version = 1, target, instances = snapshot.Instances.ToArray() }, JsonOptions)));
        return new(kind, target, snapshot, default, fingerprint);

        void Order()
        {
            var now = match.Simulation.CurrentTick;
            match.Simulation.SubmitCommand(new SetGunshipCommand(VisualReferenceScene.OwnSide, gunships, run ? GunshipWeapon.Rockets : GunshipWeapon.Missiles, run ? GunshipAttack.Run : GunshipAttack.Hover, now), now.Next());
            match.Simulation.SubmitCommand(PlayerTacticalActionCommand.Attack(VisualReferenceScene.OwnSide, gunships, tanks[0], now, match.Intelligence, match.Services.Weapons, match.Services.ArtilleryWeapons), now.Next());
        }

        int Flying(WeaponId weapon)
        {
            int count = 0;
            foreach (EntityId entity in entities.Query<ProjectileState>()) if (entities.GetComponent<ProjectileState>(entity).Weapon == weapon) count++;
            return count;
        }

        EntityId Unit(UnitId unit, Vector3 offset, PlayerId side)
        {
            UnitDefinition definition = match.Services.UnitDefinitions[unit];
            EntityId made = match.UnitFactory.Create(definition, session.Ground(Target + offset) + Vector3.UnitY * definition.Movement.HeightOffset, side);
            foreach ((InventoryId stock, ResourceId resource) in new[] { (entities.GetComponent<UnitFuelState>(made).InventoryId, ResourceIds.Fuel), (entities.GetComponent<AmmunitionState>(made).InventoryId, ResourceIds.Ammunition) })
                if (match.Inventories.Contains(stock)) match.Inventories.Add(stock, resource, match.Inventories.GetAddableQuantity(stock, resource, 1000));
            return made;
        }
    }
}
