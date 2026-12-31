using System.Globalization;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>An own pad and what happens on it.</summary>
/// <param name="Waiting">Helicopters of the player that wait for a free pad, no matter for which.</param>
public readonly record struct HelipadView(EntityId Pad, HelicopterStep Step, HelicopterWait Wait, int Waiting);

/// <summary>Texts about helicopters and the places where they land.</summary>
public static class HelipadText
{
    internal static HelipadView[] Capture(EntityRegistry entities, PlayerId player)
    {
        if (entities.GetComponentCount<Helipad>() == 0) return [];
        int waiting = 0;
        foreach (EntityId unit in entities.Query<Helicopter, ControllableEntity>())
            if (entities.GetComponent<ControllableEntity>(unit).Owner == player && entities.GetComponent<Helicopter>(unit) is { WantsService: true, Wait: HelicopterWait.Pad }) waiting++;
        List<HelipadView>? views = null;
        foreach (EntityId building in entities.Query<Helipad>(QueryIterationOrder.StableByEntityIndex))
        {
            Helipad pad = entities.GetComponent<Helipad>(building);
            if (pad.Owner != player) continue;
            Helicopter guest = entities.IsAlive(pad.Occupant) && entities.TryGetComponent(pad.Occupant, out Helicopter state) ? state : default;
            (views ??= []).Add(new(building, guest.Step, guest.Wait, waiting));
        }

        return views?.ToArray() ?? [];
    }

    /// <summary>What the player reads about a pad.</summary>
    public static string Describe(in HelipadView pad)
    {
        string place = pad.Step switch
        {
            HelicopterStep.Inbound => "RESERVED / HELICOPTER INBOUND",
            HelicopterStep.Landing => "HELICOPTER LANDING",
            HelicopterStep.Service => Needs(pad.Wait) is { Length: > 0 } need ? $"HELICOPTER IN SERVICE / {need}" : "HELICOPTER IN SERVICE",
            HelicopterStep.Ready => "HELICOPTER READY",
            _ => "PAD FREE"
        };
        return pad.Waiting == 0 ? place : string.Create(CultureInfo.InvariantCulture, $"{place} / {pad.Waiting} WAITING FOR A PAD");
    }

    /// <summary>One short text for a selected helicopter, or nothing while it follows its orders.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out Helicopter state)) return string.Empty;
        string text = state.Step switch
        {
            HelicopterStep.Queued => "WAITS FOR A PAD",
            HelicopterStep.Inbound => "TO THE PAD",
            HelicopterStep.Landing => "LANDING",
            HelicopterStep.Service => "IN SERVICE",
            HelicopterStep.Ready => "READY",
            HelicopterStep.Parking => "LANDS IN THE FIELD",
            HelicopterStep.Parked => "PARKED",
            HelicopterStep.Lifting => LiftText.StageOf(entities, unit),
            _ => string.Empty
        };
        // A route that waits or has just ended says why, also on the ground.
        if (text.Length == 0 || state.Step is HelicopterStep.Ready or HelicopterStep.Parked && LiftText.ReasonOf(entities, unit).Length > 0) text = LiftText.ReasonOf(entities, unit);
        string need = Needs(state.Wait);
        string all = need.Length == 0 ? text : text.Length == 0 ? need : $"{text} / {need}", gunship = GunshipText.StatusOf(entities, unit);
        return gunship.Length == 0 ? all : all.Length == 0 ? gunship : $"{all} / {gunship}";
    }

    private static string Needs(HelicopterWait wait) => wait switch
    {
        HelicopterWait.Pad => "PADS TAKEN",
        HelicopterWait.NoPad => "NO HELIPAD",
        HelicopterWait.Fuel => "NO TAKE-OFF WITHOUT FUEL",
        HelicopterWait.Power => "PAD WITHOUT POWER",
        HelicopterWait.Ammunition => "PAD WITHOUT AMMUNITION",
        _ => string.Empty
    };
}
