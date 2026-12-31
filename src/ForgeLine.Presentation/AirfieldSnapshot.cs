using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own airfield and what happens on it.</summary>
/// <param name="Taken">Stands that are in use or kept for somebody.</param>
/// <param name="Ready">Aircraft that can start.</param>
/// <param name="Waiting">Aircraft of the player that no airfield can take now.</param>
/// <param name="Runway">What the aircraft on the runway does.</param>
/// <param name="Need">What the aircraft on the stands wait for.</param>
public readonly record struct AirfieldView(EntityId Field, int Taken, int Ready, int Waiting, int Craters, AircraftStep Runway, AircraftWait Need)
{
    public bool IsOpen => Craters < AirfieldRules.ClosingCraters;
}

/// <summary>Help for the player who looks for a place for an airfield.</summary>
/// <param name="Reversed">Aircraft would land and start against the direction of the building.</param>
/// <param name="Sites">Places that are free now.</param>
public sealed record AirfieldPlacementHelp(bool Reversed, IReadOnlyList<BuildingPlacementResult> Sites);

/// <summary>Texts about aircraft and their airfields.</summary>
public static class AirfieldText
{
    internal static AirfieldView[] Capture(EntityRegistry entities, PlayerId player)
    {
        if (entities.GetComponentCount<Airfield>() == 0) return [];
        int waiting = 0;
        foreach (EntityId unit in entities.Query<Aircraft, ControllableEntity>())
            if (entities.GetComponent<ControllableEntity>(unit).Owner == player && entities.GetComponent<Aircraft>(unit) is { Step: AircraftStep.Queued, Field.IsValid: false }) waiting++;
        List<AirfieldView>? views = null;
        foreach (EntityId building in entities.Query<Airfield>(QueryIterationOrder.StableByEntityIndex))
        {
            Airfield field = entities.GetComponent<Airfield>(building);
            if (field.Owner != player) continue;
            (int taken, int ready) = (0, 0);
            AircraftWait need = AircraftWait.None;
            for (int stand = 0; stand < AirfieldGeometry.Stands; stand++)
            {
                if (!TryGet(field.Stand(stand), out Aircraft guest)) continue;
                taken++;
                if (guest.Step == AircraftStep.Ready) ready++;
                if (guest.Step is AircraftStep.Service or AircraftStep.Ready && guest.Wait is AircraftWait.Fuel or AircraftWait.Power or AircraftWait.Ammunition && need == AircraftWait.None) need = guest.Wait;
            }

            (views ??= []).Add(new(building, taken, ready, waiting, field.Craters, TryGet(field.Runway, out Aircraft moving) ? moving.Step : AircraftStep.Free, need));
        }

        return views?.ToArray() ?? [];

        bool TryGet(EntityId unit, out Aircraft state)
        {
            state = default;
            return entities.IsAlive(unit) && entities.TryGetComponent(unit, out state);
        }
    }

    /// <summary>What the player reads about an airfield. The runway comes first, because without it nothing else matters.</summary>
    public static string Describe(in AirfieldView field)
    {
        string text = !field.IsOpen ? string.Create(CultureInfo.InvariantCulture, $"RUNWAY CLOSED / {field.Craters} HOLES")
            : field.Runway switch
            {
                AircraftStep.Landing => "AIRCRAFT LANDING",
                AircraftStep.TaxiOut or AircraftStep.TakeOff => "AIRCRAFT STARTS",
                _ => "RUNWAY FREE"
            } + (field.Craters > 0 ? " / 1 HOLE" : string.Empty);
        text += field.Taken == 0 ? " / ALL STANDS FREE" : string.Create(CultureInfo.InvariantCulture, $" / {field.Taken} OF {AirfieldGeometry.Stands} STANDS TAKEN");
        if (field.Ready > 0) text += string.Create(CultureInfo.InvariantCulture, $" / {field.Ready} READY TO START");
        if (Needs(field.Need) is { Length: > 0 } need) text += " / " + need;
        return field.Waiting == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text} / {field.Waiting} WAITING FOR A STAND");
    }

    /// <summary>One short text for a selected aircraft, or nothing while it follows its orders.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out Aircraft state)) return string.Empty;
        string text = state.Step switch
        {
            AircraftStep.Queued => "CIRCLES AT THE AIRFIELD",
            AircraftStep.Landing => "LANDING",
            AircraftStep.TaxiIn => "ROLLS TO ITS STAND",
            AircraftStep.Service => "IN SERVICE",
            AircraftStep.Ready => "READY",
            AircraftStep.TaxiOut => "ROLLS TO THE RUNWAY",
            AircraftStep.TakeOff => "STARTS",
            AircraftStep.Leaving => "LEAVES THE MAP FOR SERVICE",
            AircraftStep.Away => "SERVED OUTSIDE THE MAP",
            _ => string.Empty
        };
        string need = Needs(state.Wait);
        return need.Length == 0 ? text : text.Length == 0 ? need : $"{text} / {need}";
    }

    private static string Needs(AircraftWait wait) => wait switch
    {
        AircraftWait.Stand => "STANDS TAKEN",
        AircraftWait.NoField => "NO AIRFIELD",
        AircraftWait.Runway => "RUNWAY DAMAGED",
        AircraftWait.Turn => "WAITS FOR THE RUNWAY",
        AircraftWait.Fuel => "NO START WITHOUT FUEL",
        AircraftWait.Power => "AIRFIELD WITHOUT POWER",
        AircraftWait.Ammunition => "AIRFIELD WITHOUT AMMUNITION",
        _ => string.Empty
    };
}

/// <summary>Holes in the runways that the player can see. They lie on the deck, and a hole gets smaller while it is filled.</summary>
internal sealed class RunwayCraterMarks
{
    // The picture changes in this many steps, so it is not made again in every tick.
    private const int FillingSteps = 8;
    private const float RadiusMeters = 4.2f, LiftMeters = .04f;
    private readonly List<GroundMark> _found = [];
    private GroundMarkChunk[] _chunks = [];
    private GroundMarkSnapshot? _ground, _together;

    internal GroundMarkSnapshot With(GroundMarkSnapshot ground, EntityRegistry entities, Func<EntityId, bool> isVisible)
    {
        _found.Clear();
        if (entities.GetComponentCount<RunwayCrater>() > 0)
            foreach (EntityId crater in entities.Query<RunwayCrater>(QueryIterationOrder.StableByEntityIndex))
            {
                RunwayCrater hole = entities.GetComponent<RunwayCrater>(crater);
                if (!entities.IsAlive(hole.Field) || !entities.HasComponent<Airfield>(hole.Field) || !isVisible(hole.Field)) continue;
                Vector3 place = AirfieldGeometry.ToWorld(entities.GetComponent<WorldTransform>(hole.Field), false, hole.Place, AirfieldRules.DeckOf(entities, hole.Field) + LiftMeters);
                float open = 1 - MathF.Floor((float)hole.Filled * FillingSteps) / FillingSteps;
                _found.Add(new(GroundMarkKind.Crater, place, Vector3.UnitY, RadiusMeters * (.55f + .45f * open), .35f + .6f * open) { Variant = (byte)(crater.Index % GroundMark.CraterVariants) });
            }

        if (_found.Count == 0) { (_chunks, _ground, _together) = ([], null, null); return ground; }
        bool same = _chunks.Length == 1 && _chunks[0].Marks.SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_found));
        if (same && ReferenceEquals(ground, _ground)) return _together!;
        if (!same) _chunks = [new(GroundMarkChunk.OnBuildings, GroundMarkChunk.OnBuildings, [.. _found])];
        _ground = ground;
        return _together = ground with { Chunks = [.. ground.Chunks, .. _chunks], Count = ground.Count + _found.Count };
    }
}

/// <summary>Lines that show the player how an airfield would lie and where there is room for one.</summary>
public static class AirfieldPlacementView
{
    private const float DashMeters = 9, ArrowMeters = 9, LineHeight = .4f;

    public static void Draw(DebugDraw draw, in BuildingPlacementPreview preview, AirfieldPlacementHelp help, Vector4 color)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(help);
        var field = new WorldTransform(preview.GroundPosition, BuildingFootprint.GetRotation(preview.Orientation), Vector3.One);
        float height = preview.GroundPosition.Y + LineHeight;
        const float half = AirfieldGeometry.RunwayMeters * .5f, side = AirfieldGeometry.RunwayWidthMeters * .5f;
        Box(new(AirfieldGeometry.RunwayX - side, -half), new(AirfieldGeometry.RunwayX + side, half));
        for (float z = -half + DashMeters; z < half - DashMeters; z += DashMeters * 2) Line(new(AirfieldGeometry.RunwayX, z), new(AirfieldGeometry.RunwayX, z + DashMeters));
        for (int stand = 0; stand < AirfieldGeometry.Stands; stand++)
        {
            Vector2 middle = new(AirfieldGeometry.StandX, AirfieldGeometry.StandZ(stand));
            Box(middle - new Vector2(10), middle + new Vector2(10));
        }

        // Three arrows on the runway point the way that everybody flies.
        for (int arrow = -1; arrow <= 1; arrow++)
        {
            Vector2 tip = new(AirfieldGeometry.RunwayX, arrow * half * .6f + ArrowMeters);
            Line(tip, tip + new Vector2(-ArrowMeters, -ArrowMeters));
            Line(tip, tip + new Vector2(ArrowMeters, -ArrowMeters));
        }

        draw.Label(At(new(AirfieldGeometry.RunwayX, -half - 6)), HudText.Get("Placement.Landing"), ForgeLineUiPalette.TextPrimary);

        // Places next to the pointer would only hide the plan.
        foreach (BuildingPlacementResult site in help.Sites)
        {
            Vector3 apart = site.GroundPosition - preview.GroundPosition;
            if (new Vector2(apart.X, apart.Z).Length() < AirfieldGeometry.WidthMeters) continue;
            AxisAlignedBounds bounds = site.Bounds;
            float ground = site.GroundPosition.Y + LineHeight;
            Vector3 one = new(bounds.Minimum.X, ground, bounds.Minimum.Z), two = new(bounds.Maximum.X, ground, bounds.Minimum.Z), three = new(bounds.Maximum.X, ground, bounds.Maximum.Z), four = new(bounds.Minimum.X, ground, bounds.Maximum.Z);
            draw.Line(one, two, ForgeLineUiPalette.Ready);
            draw.Line(two, three, ForgeLineUiPalette.Ready);
            draw.Line(three, four, ForgeLineUiPalette.Ready);
            draw.Line(four, one, ForgeLineUiPalette.Ready);
            draw.Label((one + three) / 2, HudText.Get("Placement.Suitable"), ForgeLineUiPalette.Ready);
        }

        Vector3 At(Vector2 place) => AirfieldGeometry.ToWorld(field, help.Reversed, place, height);

        void Line(Vector2 from, Vector2 to) => draw.Line(At(from), At(to), color);

        void Box(Vector2 low, Vector2 high)
        {
            Line(low, new(high.X, low.Y));
            Line(new(high.X, low.Y), high);
            Line(high, new(low.X, high.Y));
            Line(new(low.X, high.Y), low);
        }
    }
}
