using ForgeLine.Combat;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Consumes authoritative heavy-weapon impacts once; ordinary bullets never damage civil buildings.</summary>
public sealed class SettlementBuildingDamageSystem(SettlementBuildingState buildings, CombatRuntime combat,
    WeaponCatalog weapons, ArtilleryWeaponCatalog artillery) : ISimulationSystem
{
    private SimulationTick? _lastTick;
    public SimulationPhase Phase => SimulationPhase.DamageResolution;
    public int ChangedBuildingsThisTick { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_lastTick == context.Tick) return;
        _lastTick = context.Tick;
        buildings.BeginDamageTick(context.Tick);
        ChangedBuildingsThisTick = 0;
        foreach (CombatEvent item in combat.Events)
        {
            if (item.Tick != context.Tick || item.Type != CombatEventType.Impact) continue;
            if (artillery.TryGet(item.Weapon, out var shell))
                ChangedBuildingsThisTick += buildings.ApplyBlast(item.Position, shell!.AreaRadiusMeters,
                    shell.Damage.Amount, shell.MinimumDamageFraction);
            else if (weapons.TryGet(item.Weapon, out var weapon) && weapon!.DeliveryModel == WeaponDeliveryModel.PhysicalProjectile)
                ChangedBuildingsThisTick += buildings.ApplyBlast(item.Position, 6, weapon.Damage.Amount);
        }
        buildings.FlushGeometry();
    }
}

/// <summary>All civil collapses of the completed tick share one topology publication.</summary>
internal sealed class SettlementNavigationCommitSystem(StrategicInfrastructureSystem infrastructure) : ISimulationSystem
{
    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;
    public void Execute(SimulationContext context) => infrastructure.RefreshSettlementNavigation(context);
}
