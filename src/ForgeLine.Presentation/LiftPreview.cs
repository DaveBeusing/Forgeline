using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The place under the pointer while the player chooses where helicopters go.</summary>
public readonly record struct LiftPreviewRequest(LiftTask Task, Vector3 Goal);

/// <summary>Where each selected transport helicopter would land or hover for the order that the player is choosing.</summary>
public sealed record LiftPreview(LiftTask Task, Vector3 Goal, IReadOnlyList<LiftChoice> Choices)
{
    private const float LiftMeters = 0.5f;
    private static readonly Vector4 Free = new(.45f, .92f, .68f, .95f), Danger = new(.98f, .62f, .25f, .95f), Missing = new(.95f, .35f, .3f, .95f);

    internal static LiftTask? TaskOf(TacticalTargetingMode mode) => mode switch
    {
        TacticalTargetingMode.Land => LiftTask.Land,
        TacticalTargetingMode.Rope => LiftTask.Rope,
        TacticalTargetingMode.PickUp => LiftTask.PickUp,
        TacticalTargetingMode.Deliver => LiftTask.Deliver,
        _ => null
    };

    /// <summary>The place to look at for a pointer, or nothing while the player chooses something else.</summary>
    public static LiftPreviewRequest? For(in TacticalTargetingView view) =>
        view.HasPointerTarget && TaskOf(view.Mode) is { } task ? new(task, view.PointerWorldTarget) : null;

    /// <summary>A circle for every place, a line to it from the pointer, and words where something speaks against it.</summary>
    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        Vector3 up = Vector3.UnitY * LiftMeters;
        bool missing = false, danger = false;
        foreach (LiftChoice choice in Choices)
        {
            if (choice.Place is not { } place) { missing = true; continue; }
            Vector4 color = choice.IsDangerous ? Danger : Free;
            danger |= choice.IsDangerous;
            draw.Circle(place + up, choice.Room, color, 40);
            draw.Circle(place + up, choice.Room * .3f, color, 20);
            if (Vector3.Distance(place, Goal) > choice.Room) draw.Line(Goal + up, place + up, color with { W = .5f });
            if (choice.HoverHeight is not { } height) continue;
            Vector3 above = place with { Y = height };
            draw.Circle(above, choice.Room * .5f, color, 28);
            draw.Line(above, place + up, color);
        }

        if (missing) draw.Circle(Goal + up, AirLiftRules.SearchMeters, Missing, 72);
        if (missing || danger) draw.Label(Goal + Vector3.UnitY * 3, HudText.Get(missing ? "NO PLACE FOR ALL HERE" : "UNDER ENEMY FIRE"), missing ? Missing : Danger);
    }
}

/// <summary>What the player reads about the orders of transport helicopters.</summary>
internal static class LiftText
{
    internal static string StageOf(EntityRegistry entities, EntityId unit) => !entities.TryGetComponent(unit, out LiftOrder order) ? string.Empty : order.Stage switch
    {
        LiftStage.Gathering when order.Task == LiftTask.Deliver => "FETCHES A LOAD",
        LiftStage.Boarding when order.Task == LiftTask.Deliver => "HOOKS UP THE LOAD",
        LiftStage.Unloading when order.Task == LiftTask.Deliver => "SETS DOWN THE LOAD",
        LiftStage.Gathering => "FETCHES SQUADS",
        LiftStage.Boarding => "SQUADS GET IN",
        LiftStage.Flying => "ON ITS WAY",
        LiftStage.Descending => "GOES DOWN",
        _ => "SQUADS GET OUT"
    };

    /// <summary>Why it turned around, until it is home again or gets another order.</summary>
    internal static string ReasonOf(EntityRegistry entities, EntityId unit) =>
        entities.TryGetComponent(unit, out AirRoute route) && route.Waits != LiftBreak.None ? WhyItWaits(route.Waits) :
        !entities.TryGetComponent(unit, out AirLifter lifter) ? string.Empty : lifter.Last switch
    {
        LiftBreak.EnemyFire => "TURNED BACK UNDER FIRE",
        LiftBreak.NoPlace => "NO PLACE TO LAND",
        LiftBreak.Fuel => "NOT ENOUGH FUEL",
        LiftBreak.Nobody => "NOBODY TO CARRY",
        LiftBreak.NoStock => "NOTHING IN STOCK",
        LiftBreak.AirDefence => "ROUTE ENDED BY AIR DEFENCE",
        _ => string.Empty
    };

    private static string WhyItWaits(LiftBreak reason) => reason == LiftBreak.NoStock ? "ROUTE WAITS FOR STOCK" : "ROUTE WAITS UNTIL THE PLACE IS SAFE";
}
