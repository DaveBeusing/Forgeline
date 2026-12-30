using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

/// <summary>Lets flying units fly low or high. Orders and queues continue.</summary>
public sealed class SetFlightHeightCommand : ISimulationCommand
{
    private readonly EntityId[] _units;

    public SetFlightHeightCommand(PlayerId issuer, ReadOnlySpan<EntityId> units, FlightHeight height, SimulationTick submittedAtTick)
    {
        TacticalCommandUtilities.ValidateIssuerAndUnits(issuer, units);
        if (!Enum.IsDefined(height)) throw new ArgumentOutOfRangeException(nameof(height));
        Issuer = issuer;
        Height = height;
        SubmittedAtTick = submittedAtTick;
        _units = units.ToArray();
    }

    public PlayerId Issuer { get; }

    public ReadOnlySpan<EntityId> Units => _units;

    public FlightHeight Height { get; }

    public SimulationTick SubmittedAtTick { get; }

    public SimulationTick ExecutedAtTick { get; private set; } = SimulationTick.Zero;

    public int AcceptedTargetCount { get; private set; }

    public int RejectedTargetCount { get; private set; }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutedAtTick = context.Tick;
        AcceptedTargetCount = RejectedTargetCount = 0;
        foreach (EntityId unit in _units)
        {
            if (!context.Entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != Issuer ||
                !control.IsControllable || !context.Entities.TryGetComponent(unit, out AirMovementState state))
            {
                RejectedTargetCount++;
                continue;
            }

            context.Entities.SetComponent(unit, state with { Height = Height });
            AcceptedTargetCount++;
        }
    }
}
