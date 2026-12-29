using System.Numerics;
using ForgeLine.Core;

namespace ForgeLine.Presentation.Squads;

/// <summary>What a squad does in a tick, as far as its soldiers have to know.</summary>
/// <param name="Position">On the ground below the middle of the squad.</param>
/// <param name="Way">Metres that the squad moved since the last tick, on the ground plan.</param>
/// <param name="Strength">Soldiers who are still standing.</param>
/// <param name="Seed">Tells one squad from another. The same squad always spreads out in the same way.</param>
internal readonly record struct SquadStep(Vector3 Position, Quaternion Rotation, Vector2 Way, double Seconds, double Step, int Strength, uint Seed, InfantryActionInput Input, double ShotAge)
{
    internal float Speed => Step > 0 ? (float)(Way.Length() / Step) : 0;
}

/// <summary>
/// Leads every soldier of a squad to his own place: in a wedge in the open, in a column on roads, and in a line along
/// walls and trenches. A soldier walks there himself, so nobody slides or jumps.
/// </summary>
internal static class SquadMovement
{
    private const float Reached = .08f, Restless = .4f, Acceleration = 9, TurnWhileMoving = 6, TurnWhileStanding = 2.5f;
    private const float LineSpacing = 1.7f, LeastSpacing = .75f, MovingSpeed = .15f;
    // Pairs that move in turns stay this long in one place.
    private const double StageSeconds = 1.8;
    private const float FarthestBehind = 2.6f;

    // Left and ahead of the squad, in the direction in which it moves or looks.
    private static readonly Vector2[] Wedge = [new(0, 1.5f), new(1.9f, -.1f), new(-1.9f, -.4f), new(.3f, -2)];
    private static readonly Vector2[] Column = [new(.8f, 2.7f), new(-.8f, .9f), new(.8f, -.9f), new(-.8f, -2.7f)];
    // Waiting soldiers watch all sides.
    private static readonly float[] Watch = [0, 1, -1, 2.6f];

    internal static SquadSoldiers Advance(SquadSoldiers? previous, Vector3 previousPosition, Quaternion previousRotation, in SquadStep squad, SquadSurroundings surroundings)
    {
        float yaw = YawOf(squad.Rotation), before = YawOf(previousRotation);
        Vector2 center = new(squad.Position.X, squad.Position.Z), old = new(previousPosition.X, previousPosition.Z);
        Span<Vector2> targets = stackalloc Vector2[SquadSoldiers.Count]; Span<float> looks = stackalloc float[SquadSoldiers.Count], ahead = stackalloc float[SquadSoldiers.Count];
        Span<Vector2> places = stackalloc Vector2[SquadSoldiers.Count];
        for (int i = 0; i < SquadSoldiers.Count; i++)
            places[i] = previous is null || !previous[i].IsPresent ? center : old + Turned(previous[i].Place, before);
        FindPlaces(squad, center, yaw, surroundings, places, previous is not null, targets, looks);

        bool moves = squad.Speed > MovingSpeed;
        var soldiers = new Soldier[SquadSoldiers.Count];
        for (int i = 0; i < soldiers.Length; i++)
        {
            if (!SquadSoldiers.Stands(i, squad.Strength, squad.Seed)) continue;
            // Nobody has seen the squad before, so everyone is already in his place.
            if (previous is null || squad.Step <= 0)
            {
                Vector2 place = previous is { } known && known[i].IsPresent ? places[i] : targets[i];
                soldiers[i] = Put(previous is { } last ? last[i] : default, squad, center, yaw, place, previous is { } same && same[i].IsPresent ? before + same[i].Turn : looks[i], default, surroundings);
                continue;
            }
            Soldier soldier = previous[i];
            float step = (float)squad.Step;
            if (!soldier.IsPresent)
            {
                // Reinforcements come from behind.
                places[i] = surroundings.KeepOutside(center + Turned(new((i & 1) == 0 ? .8f : -.8f, 1 - SquadSoldiers.MostDistance), yaw));
                soldier = new(true, default, looks[i] - before, 0, default, default);
            }
            float look = before + soldier.Turn;
            Vector2 velocity = Turned(soldier.Velocity, look), way = targets[i] - places[i];
            float distance = way.Length(), speed = velocity.Length();
            // Whoever stands, or has gone a little too far, stays there.
            bool stays = distance <= Reached || distance <= Restless && (speed <= 0 || Vector2.Dot(way, velocity) < 0);
            Vector2 wanted = moves ? squad.Way / step + way * 1.6f : !stays ? way * MathF.Min(1 / step, 2.2f) : Vector2.Zero;
            // While a squad advances under fire, one pair covers the other.
            if (moves && squad.Input.Posture == InfantryPosture.Suppressed && way.Length() < FarthestBehind &&
                ((int)(squad.Seconds / StageSeconds) + i & 1) == 0) wanted = Vector2.Zero;
            float fastest = squad.Input.Posture == InfantryPosture.Pinned ? MathF.Max(.7f, squad.Speed * 1.3f) : MathF.Max(squad.Speed * 1.35f + .8f, distance > 2 ? 3 : 1.6f);
            if (wanted.Length() > fastest) wanted *= fastest / wanted.Length();
            Vector2 change = wanted - velocity;
            if (change.Length() > Acceleration * step) change *= Acceleration * step / change.Length();
            velocity += change;
            if (!moves && stays && velocity.Length() < .5f) velocity = Vector2.Zero;
            Vector2 next = places[i] + velocity * step, apart = next - center;
            if (apart.Length() > SquadSoldiers.MostDistance) next = center + apart * (SquadSoldiers.MostDistance / apart.Length());
            next = surroundings.KeepOutside(next);
            velocity = (next - places[i]) / step;
            speed = velocity.Length();
            // Soldiers look where they go, unless there is somebody to look at.
            bool fights = squad.Input.Aiming || squad.Input.Posture is InfantryPosture.Suppressed or InfantryPosture.Pinned;
            float wish = speed > .4f && !(fights && speed < InfantryGaits.RunSpeed) ? MathF.Atan2(velocity.X, velocity.Y) : looks[i];
            float turn = Math.Clamp(MathF.IEEERemainder(wish - look, MathF.Tau), -(speed > .4f ? TurnWhileMoving : TurnWhileStanding) * step, (speed > .4f ? TurnWhileMoving : TurnWhileStanding) * step);
            // A small difference is not worth a step.
            if (speed <= .4f && MathF.Abs(MathF.IEEERemainder(wish - look, MathF.Tau)) < .12f && !InfantryGaits.IsTurn(soldier.Pose.Action)) turn = 0;
            look += turn;
            float forward = velocity.X * MathF.Sin(look) + velocity.Y * MathF.Cos(look), side = velocity.X * MathF.Cos(look) - velocity.Y * MathF.Sin(look);
            var motion = new InfantryMotion(speed, Math.Atan2(side, forward), turn / step, (speed - soldier.Velocity.Length()) / step);
            soldiers[i] = Put(soldier, squad, center, yaw, next, look, motion, surroundings);
        }
        return new(soldiers);
    }

    /// <summary>The soldiers of a squad that was just destroyed fall where they stood.</summary>
    internal static SquadSoldiers Fall(SquadSoldiers standing, InfantryAnimationPose pose)
    {
        var soldiers = new Soldier[SquadSoldiers.Count];
        for (int i = 0; i < soldiers.Length; i++) soldiers[i] = standing[i] with { Pose = pose };
        return new(soldiers);
    }

    /// <summary>Only one soldier, who falls or lies on the ground.</summary>
    internal static SquadSoldiers Alone(SquadSoldiers standing, int soldier, InfantryAnimationPose pose)
    {
        var soldiers = new Soldier[SquadSoldiers.Count];
        soldiers[soldier] = standing[soldier] with { Pose = pose };
        return new(soldiers);
    }

    private static Soldier Put(in Soldier previous, in SquadStep squad, Vector2 center, float yaw, Vector2 place, float look, in InfantryMotion motion, SquadSurroundings surroundings)
    {
        InfantryAnimationPose pose = InfantryAnimationState.Advance(previous.Pose, squad.Input, squad.Step, motion, squad.ShotAge);
        return new(true, Turned(place - center, -yaw), MathF.IEEERemainder(look - yaw, MathF.Tau), surroundings.RiseAt(place, squad.Position), pose, Velocity(motion));
    }

    private static Vector2 Velocity(in InfantryMotion motion) => new((float)(Math.Sin(motion.Heading) * motion.Speed), (float)(Math.Cos(motion.Heading) * motion.Speed));

    private static void FindPlaces(in SquadStep squad, Vector2 center, float yaw, SquadSurroundings surroundings, ReadOnlySpan<Vector2> places, bool known, Span<Vector2> targets, Span<float> looks)
    {
        bool moves = squad.Speed > MovingSpeed;
        if (!moves && surroundings.TryFindCover(center, out CoverLine line))
        {
            AlongCover(squad, center, line, places, known, targets);
            looks.Fill(yaw);
        }
        else
        {
            // Streets lead through towns, where a squad is always in cover.
            bool column = moves && squad.Input.Posture is (InfantryPosture.Standing or InfantryPosture.Cover) && !squad.Input.Aiming && surroundings.TryFindRoad(center, out Vector2 road) &&
                MathF.Abs(Vector2.Dot(road, squad.Way)) > .8f * squad.Way.Length();
            float heading = moves ? MathF.Atan2(squad.Way.X, squad.Way.Y) : yaw;
            bool alert = squad.Input.Aiming || squad.Input.Posture is not InfantryPosture.Standing;
            for (int i = 0; i < targets.Length; i++)
            {
                uint own = squad.Seed * 0x9E3779B9u + (uint)i * 0x85EBCA77u; own ^= own >> 15;
                Vector2 loose = column ? default : new Vector2((own & 255) / 255f - .5f, (own >> 8 & 255) / 255f - .5f) * .7f;
                targets[i] = center + Turned((column ? Column[i] : Wedge[i]) + loose, heading);
                looks[i] = moves ? heading : alert ? yaw : yaw + Watch[i] + loose.X;
            }
        }
        for (int i = 0; i < targets.Length; i++) targets[i] = surroundings.KeepOutside(targets[i]);
    }

    private static void AlongCover(in SquadStep squad, Vector2 center, in CoverLine line, ReadOnlySpan<Vector2> places, bool known, Span<Vector2> targets)
    {
        Span<int> order = stackalloc int[SquadSoldiers.Count];
        int count = 0;
        for (int i = 0; i < SquadSoldiers.Count; i++) if (SquadSoldiers.Stands(i, squad.Strength, squad.Seed)) order[count++] = i;
        order = order[..count];
        // Everyone goes to the nearest place, so that nobody has to pass a comrade.
        if (known)
            for (int i = 1; i < count; i++)
                for (int k = i; k > 0 && Vector2.Dot(places[order[k]], line.Along) < Vector2.Dot(places[order[k - 1]], line.Along) - .05f; k--)
                    (order[k], order[k - 1]) = (order[k - 1], order[k]);
        float room = MathF.Max(0, line.HalfLength - SquadSurroundings.BodyRadius), spacing = count < 2 ? 0 : Math.Clamp(room * 2 / (count - 1), LeastSpacing, LineSpacing);
        float half = spacing * (count - 1) * .5f, middle = Vector2.Dot(center - line.Middle, line.Along);
        middle = half < room ? Math.Clamp(middle, half - room, room - half) : 0;
        foreach (ref Vector2 target in targets) target = center;
        for (int i = 0; i < count; i++) targets[order[i]] = line.Middle + line.Along * (middle - half + spacing * i);
    }

    internal static float YawOf(Quaternion rotation)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, rotation);
        return MathF.Atan2(ahead.X, ahead.Z);
    }

    /// <summary>From left and ahead to the ground plan.</summary>
    internal static Vector2 Turned(Vector2 value, float yaw)
    {
        (float sine, float cosine) = MathF.SinCos(yaw);
        return new(value.X * cosine + value.Y * sine, value.Y * cosine - value.X * sine);
    }
}

/// <summary>What the soldiers of a squad need besides its action.</summary>
/// <param name="Surroundings">Null leaves the squad in one piece.</param>
/// <param name="Source">For a wreck, the squad that it was.</param>
internal readonly record struct SquadInput(SquadSurroundings? Surroundings, int Strength, EntityId Source = default)
{
    /// <summary>The position of a squad is this high above its feet.</summary>
    internal float MiddleHeight { get; init; }
}
