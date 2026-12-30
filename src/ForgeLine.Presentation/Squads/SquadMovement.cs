using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Squads;

/// <summary>What a squad does in a tick, as far as its soldiers have to know.</summary>
/// <param name="Position">On the ground below the middle of the squad.</param>
/// <param name="Way">Metres that the squad moved since the last tick, on the ground plan.</param>
/// <param name="Strength">Soldiers who are still standing.</param>
/// <param name="Seed">Tells one squad from another. The same squad always spreads out in the same way.</param>
internal readonly record struct SquadStep(Vector3 Position, Quaternion Rotation, Vector2 Way, double Seconds, double Step, int Strength, uint Seed, InfantryActionInput Input, double ShotAge)
{
    /// <summary>What hit the squad since the last tick.</summary>
    internal SquadHit Hit { get; init; }
    /// <summary>One soldier carries a machine gun and one a launcher.</summary>
    internal bool HasSupport { get; init; }
    /// <summary>The squad aims at a vehicle or a building.</summary>
    internal bool AimsAtArmor { get; init; }
    /// <summary>The soldiers of a crew with one heavy weapon, see <see cref="SquadSoldiers.CrewOf"/>.</summary>
    internal int Crew { get; init; }
    internal bool IsCrew => Crew > 0;
    /// <summary>The first soldier of the crew has a launcher on his shoulder and not a weapon on the ground.</summary>
    internal bool SteersMissiles { get; init; }
    /// <summary>The first soldier of the crew has a mortar, which stands on the ground in front of him.</summary>
    internal bool HasMortar { get; init; }
    /// <summary>Nobody lies down, because everybody looks up or prepares the next drone.</summary>
    internal bool SteersDrones { get; init; }
    /// <summary>A missile is on its way and he may not put the launcher down.</summary>
    internal bool MissileFlies { get; init; }
    /// <summary>What a medic does with a wounded soldier, who is then the second figure of the squad.</summary>
    internal MedicPhase Care { get; init; }
    /// <summary>The ground of the field defence on which the squad works, or null.</summary>
    internal (Vector2 Low, Vector2 High)? Work { get; init; }
    /// <summary>The crew has put its weapon down, or is doing so.</summary>
    internal bool WeaponIsDown { get; init; }
    /// <summary>The ropes on which the squad has just come down, or null.</summary>
    internal RopeSlide? Ropes { get; init; }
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
    // So long everybody keeps his place in a firefight after the last target is gone. Getting up holds him for this share of the way.
    private const float AlertSeconds = 4, StillGettingUp = .3f;
    private const float LyingBack = 1.6f, BesideWork = .7f;
    private const int Gunner = 1, Kneeling = 2, LauncherCarrier = 3;
    private const uint BothStagger = 3;
    private const int Wounded = 1;
    // From the medic to the feet of the wounded soldier in the mesh. The poses in infantry_poses.py fit to these.
    private const float DraggedAhead = 1.1f, TreatedAhead = .55f;

    // Left and ahead of the squad, in the direction in which it moves or looks.
    private static readonly Vector2[] Wedge = [new(0, 1.5f), new(1.9f, -.1f), new(-1.9f, -.4f), new(.3f, -2)];
    // The weapon in front, one soldier beside it with the ammunition, and one who watches over both.
    private static readonly Vector2[] Crew = [new(0, .9f), new(.95f, .35f), new(-1.5f, -.9f), default];
    // Behind the launcher it is dangerous.
    private static readonly Vector2[] MissileCrew = [new(-.45f, .5f), new(1, .1f), default, default];
    // The mortar stands a step ahead of the first soldier. The second one loads it from the side.
    private static readonly Vector2[] MortarCrew = [new(-.12f, .1f), new(1.05f, 1.05f), new(-1.5f, -.9f), default];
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
        FindPlaces(squad, center, yaw, surroundings, places, previous is not null, targets, looks, out bool alongCover);
        if (squad.Care == MedicPhase.Treating && previous is not null && previous[Wounded].IsPresent)
        {
            // He kneels down at the side of the soldier whom he has just brought here.
            looks[0] = before + previous[Wounded].Turn - MathF.PI / 2;
            targets[0] = places[Wounded] - Turned(new(0, TreatedAhead), looks[0]);
        }

        bool moves = squad.Speed > MovingSpeed;
        var soldiers = new Soldier[SquadSoldiers.Count];
        float highest = 0;
        for (int i = 0; i < soldiers.Length; i++)
        {
            if (!SquadSoldiers.Stands(i, squad.Strength, squad.Seed)) continue;
            if (squad.Ropes is { } ropes && ropes.HeightOf(i) is { } height)
            {
                // Before his turn he is still inside the helicopter.
                if (!(height < ropes.Meters)) continue;
                Vector2 rope = ropes.PlaceOf(i);
                float inward = MathF.Atan2(ropes.Middle.X - rope.X, ropes.Middle.Y - rope.Y);
                Soldier slider = Put(previous is { } above ? above[i] : default, squad with { Input = squad.Input with { Aiming = false, Posture = InfantryPosture.Standing } },
                    center, yaw, rope, inward, default, surroundings, i, false, false);
                soldiers[i] = slider with { Rise = slider.Rise + height, Alert = 0 };
                highest = MathF.Max(highest, new Vector2(slider.Place.Length(), soldiers[i].Rise).Length());
                continue;
            }

            // Nobody has seen the squad before, so everyone is already in his place.
            if (previous is null || squad.Step <= 0)
            {
                Vector2 place = previous is { } known && known[i].IsPresent ? places[i] : targets[i];
                soldiers[i] = Put(previous is { } last ? last[i] : default, squad, center, yaw, place, previous is { } same && same[i].IsPresent ? before + same[i].Turn : looks[i], default, surroundings, i, alongCover, false);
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
            // Whoever lies has to get up first.
            if (squad.Input.Posture != InfantryPosture.Pinned && (InfantryGaits.Height(soldier.Pose.Action) == 2 && soldier.Pose.IsSpecified ||
                soldier.Pose.FromShare > StillGettingUp && InfantryGaits.Height(soldier.Pose.From) == 2)) wanted = Vector2.Zero;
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
            // Below the ropes he can stand farther away and walks over.
            float away = Vector2.Distance(places[i], center), most = away > SquadSoldiers.MostDistance + 1 ? away : SquadSoldiers.MostDistance;
            if (apart.Length() > most) next = center + apart * (most / apart.Length());
            next = surroundings.KeepOutside(next);
            velocity = (next - places[i]) / step;
            speed = velocity.Length();
            // Soldiers look where they go, unless there is somebody to look at.
            bool fights = squad.Input.Aiming || squad.Input.Posture is InfantryPosture.Suppressed or InfantryPosture.Pinned;
            float wish = squad.Care == MedicPhase.Dragging && speed > .4f ? MathF.Atan2(-velocity.X, -velocity.Y) : speed > .4f && !(fights && speed < InfantryGaits.RunSpeed) ? MathF.Atan2(velocity.X, velocity.Y) : looks[i];
            float turn = Math.Clamp(MathF.IEEERemainder(wish - look, MathF.Tau), -(speed > .4f ? TurnWhileMoving : TurnWhileStanding) * step, (speed > .4f ? TurnWhileMoving : TurnWhileStanding) * step);
            // A small difference is not worth a step.
            if (speed <= .4f && MathF.Abs(MathF.IEEERemainder(wish - look, MathF.Tau)) < .12f && !InfantryGaits.IsTurn(soldier.Pose.Action)) turn = 0;
            look += turn;
            float forward = velocity.X * MathF.Sin(look) + velocity.Y * MathF.Cos(look), side = velocity.X * MathF.Cos(look) - velocity.Y * MathF.Sin(look);
            var motion = new InfantryMotion(speed, Math.Atan2(side, forward), turn / step, (speed - soldier.Velocity.Length()) / step);
            // The leader waves his squad on when it sets off.
            bool signals = i == 0 && moves && !fights && soldier.Velocity.Length() < MovingSpeed && speed >= InfantryGaits.MovingSpeed;
            soldiers[i] = Put(soldier, squad, center, yaw, next, look, motion, surroundings, i, alongCover, signals);
        }
        if (squad.Care is MedicPhase.Dragging or MedicPhase.Treating && soldiers[0].IsPresent)
            soldiers[Wounded] = Lay(previous is not null ? previous[Wounded] : default, soldiers[0], squad, center, yaw, before, places[Wounded], surroundings);
        return new(soldiers) { Reach = highest, OnRopes = highest > 0 };
    }

    /// <summary>The soldier whom a medic pulls behind himself, head first, or treats.</summary>
    private static Soldier Lay(in Soldier previous, in Soldier medic, in SquadStep squad, Vector2 center, float yaw, float before, Vector2 last, SquadSurroundings surroundings)
    {
        Vector2 at = center + Turned(medic.Place, yaw), place = last;
        float look = yaw + medic.Turn;
        if (squad.Care == MedicPhase.Dragging)
        {
            // The medic has to turn around first.
            if (!previous.IsPresent && (squad.Speed <= MovingSpeed || Vector2.Dot(Turned(new(0, 1), look), squad.Way) > -.9f * squad.Way.Length())) return default;
            if (previous.IsPresent)
            {
                float most = TurnWhileMoving * (float)squad.Step, now = before + previous.Turn;
                look = now + Math.Clamp(MathF.IEEERemainder(look - now, MathF.Tau), -most, most);
            }
            place = at + Turned(new(0, DraggedAhead), look);
        }
        else if (previous.IsPresent) look = before + previous.Turn;
        else
        {
            place = surroundings.KeepOutside(at + Turned(new(0, TreatedAhead), look));
            look += MathF.PI / 2;
        }
        InfantryActionInput input = squad.Input with { Posture = InfantryPosture.Standing, Stance = SoldierStance.Launcher, Signals = false, Hit = false };
        return new(true, Turned(place - center, -yaw), MathF.IEEERemainder(look - yaw, MathF.Tau), surroundings.RiseAt(place, squad.Position),
            InfantryAnimationState.Advance(previous.Pose, input, squad.Step, default, -1), default);
    }

    /// <summary>
    /// The soldiers of a squad in a building. Nobody sees them walk inside, so they leave one window and turn up at another.
    /// </summary>
    internal static SquadSoldiers Hold(SquadSoldiers? previous, Quaternion previousRotation, SquadPost[] posts, in SquadStep squad)
    {
        float yaw = YawOf(squad.Rotation), before = YawOf(previousRotation), reach = 0;
        Vector2 center = new(squad.Position.X, squad.Position.Z);
        var soldiers = new Soldier[SquadSoldiers.Count];
        for (int i = 0; i < soldiers.Length; i++)
        {
            SquadPost post = posts[i];
            if (post.Number == 0 || !SquadSoldiers.Stands(i, squad.Strength, squad.Seed)) continue;
            Soldier last = previous is not null && previous[i].IsPresent && previous[i].Post == post.Number ? previous[i] : default;
            float look = post.Look;
            if (last.IsPresent)
            {
                float most = TurnWhileStanding * (float)squad.Step, now = before + last.Turn;
                look = now + Math.Clamp(MathF.IEEERemainder(post.Look - now, MathF.Tau), -most, most);
            }
            InfantryPosture posture = squad.Input.Posture;
            // At a window one stands, behind the edge of a roof one kneels. Under fire both go down.
            if (posture is InfantryPosture.Standing or InfantryPosture.Cover) posture = post.IsRoof ? InfantryPosture.Cover : InfantryPosture.Standing;
            InfantryActionInput input = squad.Input with
            {
                Posture = posture, Slope = default, Signals = false, Hit = squad.Hit.Force != HitForce.None && Staggers(i, squad),
                Stance = !post.IsRoof && (i == LauncherCarrier && squad.HasSupport && squad.AimsAtArmor && squad.Input.Aiming || i == 0 && squad.SteersMissiles && squad.WeaponIsDown && (squad.MissileFlies || !squad.Input.Reloading)) ? SoldierStance.Launcher : SoldierStance.None
            };
            Vector2 place = new(post.Feet.X, post.Feet.Z);
            // Who lies down must not stick out of the wall.
            if (posture == InfantryPosture.Pinned) place -= post.Out * LyingBack;
            Vector2 away = place - center;
            float rise = post.Feet.Y - squad.Position.Y;
            reach = MathF.Max(reach, new Vector2(away.Length(), rise).Length());
            soldiers[i] = new(true, Turned(away, -yaw), MathF.IEEERemainder(look - yaw, MathF.Tau), rise,
                InfantryAnimationState.Advance(last.Pose, input, squad.Step, default, squad.ShotAge), default) { Post = post.Number };
        }
        return new(soldiers) { Reach = reach };
    }

    /// <summary>The soldiers of a squad that was just destroyed fall where they stood.</summary>
    internal static SquadSoldiers Fall(SquadSoldiers standing, SquadHit hit, Vector3 position, Quaternion rotation, SquadSurroundings? surroundings)
    {
        var soldiers = new Soldier[SquadSoldiers.Count];
        for (int i = 0; i < soldiers.Length; i++) if (standing[i].IsPresent && standing[i].Post == 0) soldiers[i] = hit.Fell(standing[i], position, YawOf(rotation), surroundings);
        return new(soldiers);
    }

    /// <summary>Soldiers who fall or lie on the ground.</summary>
    /// <param name="phase">Finished share of the fall.</param>
    /// <param name="sunk">Metres that they have disappeared into the ground.</param>
    internal static SquadSoldiers Lying(SquadSoldiers fallen, double phase, float sunk)
    {
        var soldiers = new Soldier[SquadSoldiers.Count];
        for (int i = 0; i < soldiers.Length; i++) if (fallen[i].IsPresent) soldiers[i] = fallen[i] with { Pose = fallen[i].Pose with { Phase = phase }, Sunk = sunk };
        return new(soldiers);
    }

    /// <summary>Only this soldier of a squad.</summary>
    internal static SquadSoldiers Alone(int soldier, in Soldier only)
    {
        var soldiers = new Soldier[SquadSoldiers.Count];
        soldiers[soldier] = only;
        return new(soldiers);
    }

    private static Soldier Put(in Soldier previous, in SquadStep squad, Vector2 center, float yaw, Vector2 place, float look, in InfantryMotion motion, SquadSurroundings surroundings,
        int number, bool alongCover, bool signals)
    {
        float alert = squad.Input.Aiming ? AlertSeconds : MathF.Max(0, previous.Alert - (float)squad.Step);
        bool settled = alert > 0 && squad.Speed <= MovingSpeed && motion.Speed <= InfantryGaits.MovingSpeed / 2 && squad.Input.Posture is InfantryPosture.Standing or InfantryPosture.Cover;
        // A crew stays with its weapon, whether somebody is there to shoot at or not.
        if (squad.IsCrew) settled = squad.WeaponIsDown && squad.Speed <= MovingSpeed && motion.Speed <= InfantryGaits.MovingSpeed / 2 && squad.Input.Posture is (InfantryPosture.Standing or InfantryPosture.Cover);
        if (squad.Care == MedicPhase.Treating) settled = motion.Speed <= InfantryGaits.MovingSpeed / 2;
        bool builds = squad.Work is not null && squad.Speed <= MovingSpeed && Builds(number, squad);
        if (builds) settled = motion.Speed <= InfantryGaits.MovingSpeed / 2;
        InfantryActionInput input = squad.Input with
        {
            Signals = signals,
            Hit = squad.Hit.Force != HitForce.None && Staggers(number, squad),
            Stagger = squad.Hit.Stagger(place, center, look),
            Builds = builds && settled,
            Stance = !settled ? SoldierStance.None : number switch
            {
                _ when builds => SoldierStance.Launcher,
                0 when squad.Care == MedicPhase.Treating => SoldierStance.Launcher,
                // Between two missiles he takes the empty tube down and gets the next one.
                0 when squad.SteersMissiles => squad.Input.Reloading && !squad.MissileFlies ? SoldierStance.Kneels : SoldierStance.Launcher,
                0 when squad.HasMortar => SoldierStance.Launcher,
                _ when squad.IsCrew => number == 0 && !alongCover && !squad.SteersDrones ? SoldierStance.Lies : SoldierStance.Kneels,
                // Behind a wall he could not see anything from the ground.
                Gunner when squad.HasSupport => alongCover ? SoldierStance.Kneels : SoldierStance.Lies,
                Kneeling => SoldierStance.Kneels,
                LauncherCarrier when squad.HasSupport && squad.AimsAtArmor => SoldierStance.Launcher,
                _ => SoldierStance.None
            }
        };
        InfantryAnimationPose pose = InfantryAnimationState.Advance(previous.Pose, input, squad.Step, motion, squad.ShotAge);
        return new(true, Turned(place - center, -yaw), MathF.IEEERemainder(look - yaw, MathF.Tau), surroundings.RiseAt(place, squad.Position), pose, Velocity(motion)) { Alert = alert };
    }

    // In infantry_poses.py the leader and the men with the heavy weapons have no picture of this work.
    private static bool Builds(int soldier, in SquadStep squad) => squad.HasSupport ? soldier == Kneeling : soldier > 0;

    // An explosion shakes everybody. A bullet hits one soldier, and sometimes the next one flinches too.
    private static bool Staggers(int soldier, in SquadStep squad)
    {
        if (squad.Hit.IsExplosion) return true;
        uint chance = (squad.Seed ^ (uint)(long)Math.Round(squad.Seconds * 1000)) * 0x9E3779B9u; chance ^= chance >> 15;
        int first = (int)(chance % SquadSoldiers.Count), after = (soldier - first + SquadSoldiers.Count) % SquadSoldiers.Count;
        // Only those who still stand count.
        for (int i = 0; i < SquadSoldiers.Count && !SquadSoldiers.Stands(first, squad.Strength, squad.Seed); i++) { first = (first + 1) % SquadSoldiers.Count; after = (soldier - first + SquadSoldiers.Count) % SquadSoldiers.Count; }
        return after == 0 || after == 1 && (chance >> 8) % BothStagger == 0;
    }

    private static Vector2 Velocity(in InfantryMotion motion) => new((float)(Math.Sin(motion.Heading) * motion.Speed), (float)(Math.Cos(motion.Heading) * motion.Speed));

    private static void FindPlaces(in SquadStep squad, Vector2 center, float yaw, SquadSurroundings surroundings, ReadOnlySpan<Vector2> places, bool known, Span<Vector2> targets, Span<float> looks, out bool alongCover)
    {
        bool moves = squad.Speed > MovingSpeed;
        CoverLine line = default;
        alongCover = !moves && surroundings.TryFindCover(center, out line);
        if (alongCover)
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
            // Whoever builds stands at the edge of the work and looks at it. The others of a rifle squad keep watch.
            for (int i = 0; i < targets.Length; i++)
            {
                uint own = squad.Seed * 0x9E3779B9u + (uint)i * 0x85EBCA77u; own ^= own >> 15;
                Vector2 loose = column ? default : new Vector2((own & 255) / 255f - .5f, (own >> 8 & 255) / 255f - .5f) * .7f;
                targets[i] = center + Turned((column ? Column[i] : squad.SteersMissiles ? MissileCrew[i] : squad.HasMortar ? MortarCrew[i] : squad.IsCrew ? Crew[i] : Wedge[i]) + (squad.IsCrew ? loose * .3f : loose), heading);
                looks[i] = moves ? heading : squad.HasMortar && squad.WeaponIsDown && i == 1 ? yaw - MathF.PI / 2 : alert || squad.WeaponIsDown ? yaw : yaw + Watch[i] + loose.X;
                if (moves || squad.Work is not { } work || !Builds(i, squad)) continue;
                Vector2 edge = Vector2.Clamp(targets[i], work.Low, work.High), away = targets[i] - edge;
                if (away.LengthSquared() < .01f) continue;
                Vector2 beside = edge + Vector2.Normalize(away) * MathF.Min(away.Length(), BesideWork);
                if (Vector2.Distance(beside, center) <= SquadSoldiers.MostDistance) targets[i] = beside;
                looks[i] = MathF.Atan2(-away.X, -away.Y);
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
    /// <summary>The windows of a squad in a building, otherwise null.</summary>
    internal SquadPost[]? Posts { get; init; }
    internal SquadHit Hit { get; init; }
    internal bool HasSupport { get; init; }
    internal bool AimsAtArmor { get; init; }
    internal int Crew { get; init; }
    internal bool IsCrew => Crew > 0;
    internal bool SteersMissiles { get; init; }
    internal bool HasMortar { get; init; }
    internal bool SteersDrones { get; init; }
    internal bool MissileFlies { get; init; }
    internal bool WeaponIsDown { get; init; }
    internal MedicPhase Care { get; init; }
    internal RopeSlide? Ropes { get; init; }
    /// <summary>The ground of the field defence on which the squad works, or null.</summary>
    internal (Vector2 Low, Vector2 High)? Work { get; init; }
    /// <summary>Metres that the soldiers of a wreck have sunk into the ground.</summary>
    internal float Sunk { get; init; }
}
