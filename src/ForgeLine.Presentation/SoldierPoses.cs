using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.Squads;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

/// <summary>A squad that has to be posed for the current picture.</summary>
internal readonly record struct SoldierSquad(int Root, RuntimeSkinBinding Skin, InfantryAnimationPose Pose, EntityId Entity, uint Identity,
    float Detail, float Diameter, bool InMainView, bool Coarse)
{
    /// <summary>Fewer poses per second, no steps between two postures and nobody passes the time.</summary>
    internal bool Simple { get; init; }
}

/// <summary>
/// The joints of all posed soldiers of one picture. They are worked out once and serve every view, the outlines and the
/// motion of the picture. The vertex shaders move the vertices, see Posing.hlsli.
/// </summary>
internal sealed class SoldierPoses(IGraphicsDevice graphics) : IBlockWork, IDisposable
{
    /// <summary>1,600 soldiers in squads of four. Smaller squads on the screen stand still first.</summary>
    internal const int MaximumSquads = 400;
    internal const int MatrixBytes = 48;
    private const int SquadsPerBlock = 16;
    // Metres in one unit of the squad meshes.
    private const float GameScale = 1.8f;
    // A single action never starts later than this share, so that everybody still finishes it.
    private const float LatestStart = .3f, LatestChange = .5f;
    // A waiting soldier has the chance to do something every few seconds.
    private const double RestSeconds = 9, RestingSeconds = 4.5, FirstRest = 1.5;
    // The share of a fall after which a soldier lies on the ground.
    private const float Landed = .67f;
    private const float RestFade = .08f, StepHeight = .12f;

    private readonly List<SoldierSquad> _squads = [];
    private readonly Dictionary<int, int> _numbers = [];
    private readonly List<int> _starts = [], _earlierStarts = [];
    private Dictionary<(EntityId, uint), (int Start, int Joints)> _shown = [], _shownBefore = [];
    private Vector4[] _matrices = [], _earlier = [];
    private int _joints, _earlierJoints;
    private IGraphicsBuffer? _resident;
    private (IGraphicsBuffer Buffer, int Offset) _bound;
    private bool _uploaded;

    /// <summary>The picture with these joints is finished, so the next one needs its own.</summary>
    internal bool Finished { get; private set; }

    /// <summary>Squads that are posed in this picture.</summary>
    internal int Count => _squads.Count;
    /// <summary>Squads beyond the limit. They stand still.</summary>
    internal int Unposed { get; private set; }
    internal long UploadBytes { get; private set; }
    internal long GraphicsBytes => (long)(_resident?.Description.SizeInBytes ?? 0);
    internal ReadOnlySpan<Vector4> Matrices => _matrices.AsSpan(0, _joints * 3);

    internal void Begin()
    {
        if (Finished)
        {
            (_matrices, _earlier) = (_earlier, _matrices);
            (_shown, _shownBefore) = (_shownBefore, _shown);
            _earlierJoints = _joints;
            Finished = false;
        }
        _squads.Clear(); _numbers.Clear(); _starts.Clear(); _earlierStarts.Clear(); _shown.Clear();
        _joints = 0; Unposed = 0; UploadBytes = 0; _uploaded = false;
    }

    /// <summary>Several parts of one squad count once.</summary>
    internal void Add(in SoldierSquad squad)
    {
        if (_numbers.TryAdd(squad.Root, _squads.Count)) _squads.Add(squad);
    }

    /// <summary>Works out all joints. The result depends only on the squads, not on their order or on the workers.</summary>
    internal void Compose(WorkerTeam? workers)
    {
        // The fallen are limited themselves. They come on top, because standing up again would be worse than anything else.
        int fallen = 0;
        foreach (ref readonly SoldierSquad squad in CollectionsMarshal.AsSpan(_squads)) if (squad.Pose.Action == InfantryAction.Death) fallen++;
        int maximum = MaximumSquads + Math.Min(fallen, FallenSoldiers.Maximum);
        if (_squads.Count > maximum)
        {
            Unposed = _squads.Count - maximum;
            _squads.Sort(static (left, right) => (left.Pose.Action == InfantryAction.Death) != (right.Pose.Action == InfantryAction.Death) ? left.Pose.Action == InfantryAction.Death ? -1 : 1 : left.InMainView != right.InMainView ? right.InMainView.CompareTo(left.InMainView) :
                right.Diameter.CompareTo(left.Diameter) is not 0 and int size ? size : left.Root.CompareTo(right.Root));
            _squads.RemoveRange(maximum, Unposed);
            _numbers.Clear();
            for (int i = 0; i < _squads.Count; i++) _numbers.Add(_squads[i].Root, i);
        }
        foreach (ref readonly SoldierSquad squad in CollectionsMarshal.AsSpan(_squads))
        {
            _starts.Add(_joints);
            int joints = squad.Skin.Parents.Length;
            if (IsKnown(squad))
            {
                _shown[(squad.Entity, squad.Identity)] = (_joints, joints);
                _earlierStarts.Add(_shownBefore.TryGetValue((squad.Entity, squad.Identity), out var before) && before.Joints == joints ? before.Start : -1);
            }
            else _earlierStarts.Add(-1);
            _joints += joints;
        }
        if (_matrices.Length < _joints * 3) _matrices = new Vector4[Math.Max(_joints * 3, _matrices.Length * 2)];
        int blocks = (_squads.Count + SquadsPerBlock - 1) / SquadsPerBlock;
        if (workers is not null) workers.Run(blocks, this);
        else for (int block = 0; block < blocks; block++) Run(block, 0);
    }

    public void Run(int block, int worker)
    {
        int end = Math.Min(_squads.Count, (block + 1) * SquadsPerBlock);
        for (int i = block * SquadsPerBlock; i < end; i++)
            Pose(_squads[i], _matrices.AsSpan(_starts[i] * 3, _squads[i].Skin.Parents.Length * 3));
    }

    /// <summary>The first joints of a squad now and in the last picture, as the shaders count them. Null if it stands still.</summary>
    internal (uint Now, uint Earlier)? Find(int root)
    {
        if (!_numbers.TryGetValue(root, out int number)) return null;
        int earlier = _earlierStarts[number];
        return ((uint)_starts[number], (uint)(earlier < 0 ? _starts[number] : _joints + earlier));
    }

    /// <summary>Whether the last picture has shown other joints of this squad.</summary>
    internal bool Moved(int root) => _numbers.TryGetValue(root, out int number) && _earlierStarts[number] is >= 0 and int earlier &&
        !_matrices.AsSpan(_starts[number] * 3, _squads[number].Skin.Parents.Length * 3).SequenceEqual(_earlier.AsSpan(earlier * 3, _squads[number].Skin.Parents.Length * 3));

    /// <summary>Sends the joints once per picture and returns where the vertex shaders find them.</summary>
    /// <param name="resident">Keeps them in the memory of the graphics card, because every vertex reads them.</param>
    internal (IGraphicsBuffer Buffer, int Offset) Upload(IGraphicsCommandContext context, UploadArena arena, bool motion, bool resident)
    {
        if (_uploaded) return _bound;
        int now = _joints * 3, all = now + (motion ? _earlierJoints * 3 : 0);
        if (_matrices.Length < all) Array.Resize(ref _matrices, all);
        if (motion) _earlier.AsSpan(0, _earlierJoints * 3).CopyTo(_matrices.AsSpan(now));
        _bound = arena.Write<Vector4>(_matrices.AsSpan(0, all));
        UploadBytes = (long)all * 16;
        _uploaded = true;
        if (!resident) return _bound;
        if (_resident is null || _resident.Description.SizeInBytes < (ulong)UploadBytes)
        {
            ulong size = _resident?.Description.SizeInBytes ?? 64 * 1024;
            while (size < (ulong)UploadBytes) size *= 2;
            _resident?.Dispose();
            _resident = graphics.CreateBuffer(new(size, GraphicsBufferMemory.GpuLocal) { Writable = true });
        }
        context.CopyBuffer(_bound.Buffer, _resident, (int)UploadBytes, _bound.Offset);
        return _bound = (_resident, 0);
    }

    /// <summary>The picture is finished. The next one compares its joints with these.</summary>
    internal void Keep() => Finished = true;

    private static bool IsKnown(in SoldierSquad squad) => squad.Entity.IsValid || squad.Identity != 0;

    /// <summary>Writes the way of every joint from the bind pose, three columns each.</summary>
    internal static void Pose(in SoldierSquad squad, Span<Vector4> target)
    {
        RuntimeSkinBinding skin = squad.Skin;
        InfantryAnimationPose pose = squad.Pose;
        uint seed = Mix(squad.Entity.Index * 0x9E3779B1u ^ squad.Entity.Generation * 0x85EBCA77u ^ squad.Identity);
        bool coarse = squad.Coarse || squad.Simple;
        int joints = skin.Parents.Length;
        bool alone = pose.Soldiers is not null && skin.FigureCount <= SquadSoldiers.Count;
        for (int figure = 0; figure < skin.FigureCount; figure++)
        {
            if (!alone) { PoseFigure(squad, seed, figure, coarse, target); continue; }
            Soldier soldier = pose.SoldierAt(figure);
            if (soldier.IsPresent) PoseFigure(squad with { Pose = soldier.Pose }, seed, figure, coarse, target);
            PlaceFigure(skin, figure, soldier, pose.Slope, target);
        }
        if (!alone && pose.Slope != Vector2.Zero)
            // Every soldier stands upright on his own piece of the hill.
            for (int joint = 0; joint < joints; joint++) target[joint * 3 + 1] += target[joint * 3] * pose.Slope.X + target[joint * 3 + 2] * pose.Slope.Y;
        if (squad.Detail < 1)
            for (int joint = 0; joint < joints; joint++)
            {
                target[joint * 3] = Vector4.Lerp(Vector4.UnitX, target[joint * 3], squad.Detail);
                target[joint * 3 + 1] = Vector4.Lerp(Vector4.UnitY, target[joint * 3 + 1], squad.Detail);
                target[joint * 3 + 2] = Vector4.Lerp(Vector4.UnitZ, target[joint * 3 + 2], squad.Detail);
            }
    }

    private static void PoseFigure(in SoldierSquad squad, uint seed, int figure, bool coarse, Span<Vector4> target)
    {
        SoldierPlan plan = Plan(squad, seed, figure, coarse);
        if (plan.IsPlain) PoseFromClip(squad.Skin, plan.Action, figure, target); else PoseInLayers(squad.Skin, plan, figure, target);
    }

    // The clips show a soldier in his fixed place in the mesh. This takes him to where he is.
    private static void PlaceFigure(RuntimeSkinBinding skin, int figure, in Soldier soldier, Vector2 slope, Span<Vector4> target)
    {
        // Whoever falls ends up flat on his own piece of ground, whatever its slope.
        float lies = InfantryGaits.IsFall(soldier.Pose.Action) ? Smooth(MathF.Min(1, (float)soldier.Pose.Phase / Landed)) : 0;
        (float sine, float cosine) = MathF.SinCos(soldier.Turn + soldier.Twist * lies);
        slope *= 1 - lies;
        bool tilts = lies > 0 && soldier.Ground != Vector2.Zero;
        Matrix4x4 tilt = tilts ? Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(Quaternion.Identity, Between(Vector3.UnitY, new(-soldier.Ground.X, 1, -soldier.Ground.Y)), lies)) : default;
        Vector2 from = SquadSoldiers.MeshPlaces[figure] / GameScale, to = soldier.Place / GameScale;
        for (int joint = 0; joint < skin.Parents.Length; joint++)
        {
            if (skin.Figures[joint] != figure) continue;
            Span<Vector4> columns = target.Slice(joint * 3, 3);
            // Whoever is missing shrinks to a point, which nothing draws.
            if (!soldier.IsPresent) { columns.Clear(); continue; }
            Vector4 left = columns[0] - new Vector4(0, 0, 0, from.X), ahead = columns[2] - new Vector4(0, 0, 0, from.Y);
            (left, ahead) = (left * cosine + ahead * sine, ahead * cosine - left * sine);
            if (tilts)
            {
                // The ground is half a unit below the middle of the mesh.
                Vector4 up = columns[1] + new Vector4(0, 0, 0, .5f);
                (left, columns[1], ahead) = (left * tilt.M11 + up * tilt.M21 + ahead * tilt.M31, left * tilt.M12 + up * tilt.M22 + ahead * tilt.M32 - new Vector4(0, 0, 0, .5f),
                    left * tilt.M13 + up * tilt.M23 + ahead * tilt.M33);
            }
            columns[1] += left * slope.X + ahead * slope.Y + new Vector4(0, 0, 0, (soldier.Rise - soldier.Sunk) / GameScale);
            columns[0] = left + new Vector4(0, 0, 0, to.X); columns[2] = ahead + new Vector4(0, 0, 0, to.Y);
        }
    }

    /// <summary>A clip and a place in it.</summary>
    private readonly record struct Layer(RuntimeSkinBinding.SampledClip Clip, RuntimeSkinBinding.PoseSample Sample)
    {
        internal (Vector3 Translation, Quaternion Rotation) At(int joint)
        {
            int place = Sample.Step * Clip.Joints + joint;
            if (Sample.Share <= 0) return (Clip.Translations[place], Clip.Rotations[place]);
            int next = place + Clip.Joints;
            return (Vector3.Lerp(Clip.Translations[place], Clip.Translations[next], Sample.Share), Quaternion.Lerp(Clip.Rotations[place], Clip.Rotations[next], Sample.Share));
        }
    }

    /// <summary>What one soldier does. Shares of 0 leave a layer out.</summary>
    private readonly record struct SoldierPlan(Layer Action)
    {
        internal Layer From { get; init; }
        internal float FromShare { get; init; }
        /// <summary>The knees on the way between standing and lying.</summary>
        internal Layer Between { get; init; }
        internal bool PassesKnees { get; init; }
        /// <summary>One foot after the other goes to its new place.</summary>
        internal bool Steps { get; init; }
        internal bool RightFirst { get; init; }
        internal Layer Rest { get; init; }
        internal float RestShare { get; init; }
        internal Layer Upper { get; init; }
        internal float UpperShare { get; init; }
        internal Vector2 Lean { get; init; }
        internal bool IsPlain => FromShare <= 0 && RestShare <= 0 && UpperShare <= 0 && Lean == Vector2.Zero;
    }

    private static SoldierPlan Plan(in SoldierSquad squad, uint seed, int figure, bool coarse)
    {
        RuntimeSkinBinding skin = squad.Skin;
        InfantryAnimationPose pose = squad.Pose;
        // The first soldier fires the shot that everybody sees, so he keeps the time of the squad.
        float own = Share(seed, figure), late = figure == 0 ? 0 : own * LatestStart;
        var plan = new SoldierPlan(new(skin.Get(pose.Action), skin.Get(pose.Action).At(pose.Phase, pose.Loop, pose.Loop ? own : late, coarse)))
        {
            Lean = squad.Simple ? Vector2.Zero : pose.Lean
        };
        if (pose.UpperShare > 0)
            plan = plan with
            {
                UpperShare = Smooth((float)Math.Min(pose.UpperShare, 1)),
                Upper = new(skin.Get(pose.Upper), skin.Get(pose.Upper).At(pose.UpperPhase, pose.UpperLoop, pose.UpperLoop ? own : late, coarse))
            };
        float share = pose.FromShare > 0 ? Smooth(MathF.Min(1, (float)pose.FromShare * (1 + own * LatestChange))) : 0;
        if (share > 0)
            plan = plan with
            {
                FromShare = share,
                From = new(skin.Get(pose.From), skin.Get(pose.From).At(pose.FromPhase, pose.FromLoop, pose.FromLoop ? own : late, coarse)),
                PassesKnees = Math.Abs(InfantryGaits.Height(pose.From) - InfantryGaits.Height(pose.Action)) == 2,
                Between = new(skin.Get(InfantryAction.Cover), new(0, 0)),
                Steps = !coarse && InfantryGaits.Height(pose.Action) < 2 && InfantryGaits.Height(pose.From) < 2 && !InfantryGaits.IsGait(pose.Action) && !InfantryGaits.IsTurn(pose.Action),
                RightFirst = own >= .5f
            };
        if (pose.Action != InfantryAction.Idle || squad.Simple) return plan;
        // Waiting soldiers pass the time, each at his own moments. This follows from the time alone, so every picture agrees.
        double time = pose.Phase + own * RestSeconds, turn = Math.Floor(time / RestSeconds), rest = time - turn * RestSeconds;
        if (rest >= RestingSeconds || pose.Phase - rest < FirstRest) return plan;
        uint choice = Mix(seed + (uint)figure * 0x9E3779B9u + (uint)(long)turn * 0xC2B2AE35u) % 5;
        if (choice > 2) return plan;
        RuntimeSkinBinding.SampledClip clip = skin.Get(InfantryAction.IdleCheck + (int)choice);
        float progress = (float)(rest / RestingSeconds);
        return plan with { Rest = new(clip, clip.At(progress, false, 0, false)), RestShare = Smooth(MathF.Min(1, MathF.Min(progress, 1 - progress) / RestFade)) };
    }

    // Most soldiers only follow one clip, whose matrices are ready.
    private static void PoseFromClip(RuntimeSkinBinding skin, in Layer layer, int figure, Span<Vector4> target)
    {
        int joints = skin.Parents.Length; (int step, float share) = layer.Sample;
        for (int joint = 0; joint < joints; joint++)
        {
            if (skin.Figures[joint] != figure) continue;
            ReadOnlySpan<Vector4> first = layer.Clip.Matrices.AsSpan((step * joints + joint) * 3, 3);
            Span<Vector4> matrix = target.Slice(joint * 3, 3);
            if (share <= 0) { first.CopyTo(matrix); continue; }
            ReadOnlySpan<Vector4> second = layer.Clip.Matrices.AsSpan(((step + 1) * joints + joint) * 3, 3);
            for (int column = 0; column < 3; column++) matrix[column] = first[column] + (second[column] - first[column]) * share;
        }
    }

    // Different actions can be far apart, so here every joint turns around its own parent.
    private static void PoseInLayers(RuntimeSkinBinding skin, in SoldierPlan plan, int figure, Span<Vector4> target)
    {
        int joints = skin.Parents.Length;
        RuntimeSkinBinding.FigureLimbs limbs = skin.Limbs[figure];
        Span<Matrix4x4> places = stackalloc Matrix4x4[RuntimeSkinData.MaximumJoints];
        for (int joint = 0; joint < joints; joint++)
        {
            if (skin.Figures[joint] != figure) continue;
            (Vector3 translation, Quaternion rotation) = Blend(plan, joint, plan.FromShare);
            if (plan.UpperShare > 0 && skin.IsUpper[joint])
            {
                (Vector3 place, Quaternion turn) = plan.Upper.At(joint);
                translation = Vector3.Lerp(translation, place, plan.UpperShare); rotation = Turn(rotation, turn, plan.UpperShare, AreClose(plan.Action, plan.Upper, joint));
            }
            Matrix4x4 local = Matrix4x4.CreateFromQuaternion(rotation); local.Translation = translation;
            places[joint] = skin.Parents[joint] < 0 ? local : local * places[skin.Parents[joint]];
            if (joint == limbs.Spine && plan.Lean != Vector2.Zero)
                places[joint] = TurnAround(places[joint], places[joint].Translation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, plan.Lean.X) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -plan.Lean.Y));
        }
        if (plan.FromShare > 0 && plan.Steps)
        {
            float progress = 1 - plan.FromShare;
            StepWith(skin, plan, plan.RightFirst ? limbs.Right : limbs.Left, MathF.Min(1, progress / .6f), places);
            StepWith(skin, plan, plan.RightFirst ? limbs.Left : limbs.Right, MathF.Max(0, (progress - .4f) / .6f), places);
        }
        for (int joint = 0; joint < joints; joint++)
            if (skin.Figures[joint] == figure) Store(skin.InverseBinds[joint] * places[joint], target.Slice(joint * 3, 3));
    }

    private static (Vector3 Translation, Quaternion Rotation) Blend(in SoldierPlan plan, int joint, float fromShare)
    {
        Layer action = plan.Action;
        (Vector3 translation, Quaternion rotation) = action.At(joint);
        if (plan.RestShare > 0) Mix(plan.Rest, plan.RestShare);
        if (fromShare <= 0) return (translation, rotation);
        if (plan.PassesKnees)
        {
            // Halfway, the soldier is mostly on his knees.
            (Vector3 oldPlace, Quaternion oldTurn) = plan.From.At(joint); (Vector3 kneePlace, Quaternion kneeTurn) = plan.Between.At(joint);
            bool close = AreClose(action, plan.Between, joint);
            Vector3 down = Vector3.Lerp(kneePlace, oldPlace, fromShare); Quaternion turned = Turn(kneeTurn, oldTurn, fromShare, AreClose(plan.Between, plan.From, joint));
            return (Vector3.Lerp(Vector3.Lerp(translation, kneePlace, fromShare), down, fromShare), Turn(Turn(rotation, kneeTurn, fromShare, close), turned, fromShare, close));
        }
        Mix(plan.From, fromShare);
        return (translation, rotation);

        void Mix(in Layer layer, float share)
        {
            (Vector3 place, Quaternion turn) = layer.At(joint);
            translation = Vector3.Lerp(translation, place, share); rotation = Turn(rotation, turn, share, AreClose(action, layer, joint));
        }
    }

    // Two clips can turn a joint in opposite directions. The shorter way would then change from one picture to the next, so
    // the beginnings of the clips decide on it.
    private static bool AreClose(in Layer first, in Layer second, int joint) => Quaternion.Dot(first.Clip.Rotations[joint], second.Clip.Rotations[joint]) >= 0;

    private static Quaternion Turn(Quaternion from, Quaternion to, float share, bool close)
    {
        if (!close) to = -to;
        float cosine = Quaternion.Dot(from, to);
        // For less than 40 degrees, or once around, a straight mix is as good.
        if (MathF.Abs(cosine) > .94f) return Quaternion.Lerp(from, to, share);
        float angle = MathF.Acos(cosine), scale = 1 / MathF.Sin(angle);
        return from * (MathF.Sin((1 - share) * angle) * scale) + to * (MathF.Sin(share * angle) * scale);
    }

    // Carries a foot from its old to its new place in an arc and bends the knee to fit.
    private static void StepWith(RuntimeSkinBinding skin, in SoldierPlan plan, in RuntimeSkinBinding.Leg leg, float progress, Span<Matrix4x4> places)
    {
        Matrix4x4 old = FootOf(skin, plan, leg.Foot, 1), next = FootOf(skin, plan, leg.Foot, 0);
        progress = Smooth(progress);
        Vector3 way = next.Translation - old.Translation;
        float height = MathF.Min(StepHeight / GameScale, new Vector2(way.X, way.Z).Length() * .4f) * MathF.Sin(MathF.PI * progress);
        Vector3 foot = old.Translation + way * progress + new Vector3(0, height, 0);
        Vector3 hip = places[leg.Thigh].Translation, knee = places[leg.Shin].Translation, ankle = places[leg.Foot].Translation;
        float thigh = Vector3.Distance(hip, knee), shin = Vector3.Distance(knee, ankle);
        Vector3 along = foot - hip;
        float reach = Math.Clamp(along.Length(), MathF.Abs(thigh - shin) + 1e-4f, (thigh + shin) * .999f);
        along = Vector3.Normalize(along);
        Vector3 side = knee - hip; side -= along * Vector3.Dot(side, along);
        if (side.LengthSquared() < 1e-10f) return;
        side = Vector3.Normalize(side);
        float share = (thigh * thigh - shin * shin + reach * reach) / (2 * reach);
        Vector3 bent = hip + along * share + side * MathF.Sqrt(MathF.Max(0, thigh * thigh - share * share)), end = hip + along * reach;
        places[leg.Thigh] = TurnAround(places[leg.Thigh], hip, Between(knee - hip, bent - hip));
        Matrix4x4 lower = TurnAround(places[leg.Shin], knee, Between(ankle - knee, end - bent));
        lower.Translation = bent; places[leg.Shin] = lower;
        Matrix4x4 sole = Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(Quaternion.CreateFromRotationMatrix(old), Quaternion.CreateFromRotationMatrix(next), progress));
        sole.Translation = end; places[leg.Foot] = sole;
    }

    private static Matrix4x4 FootOf(RuntimeSkinBinding skin, in SoldierPlan plan, int joint, float fromShare)
    {
        Matrix4x4 place = Matrix4x4.Identity;
        for (; joint >= 0; joint = skin.Parents[joint])
        {
            // Only the ends of the way matter here.
            (Vector3 translation, Quaternion rotation) = fromShare >= 1 ? plan.From.At(joint) : Blend(plan, joint, fromShare);
            Matrix4x4 local = Matrix4x4.CreateFromQuaternion(rotation); local.Translation = translation;
            place *= local;
        }
        return place;
    }

    private static Matrix4x4 TurnAround(in Matrix4x4 place, Vector3 center, Quaternion turn)
    {
        Matrix4x4 moved = place; moved.Translation -= center;
        moved *= Matrix4x4.CreateFromQuaternion(turn); moved.Translation += center;
        return moved;
    }

    // The shortest turn from one direction to another.
    private static Quaternion Between(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from); to = Vector3.Normalize(to);
        Vector3 axis = Vector3.Cross(from, to); float cosine = Vector3.Dot(from, to);
        return cosine < -.9999f ? Quaternion.Identity : Quaternion.Normalize(new(axis, 1 + cosine));
    }

    internal static void Store(in Matrix4x4 matrix, Span<Vector4> columns)
    {
        columns[0] = new(matrix.M11, matrix.M21, matrix.M31, matrix.M41);
        columns[1] = new(matrix.M12, matrix.M22, matrix.M32, matrix.M42);
        columns[2] = new(matrix.M13, matrix.M23, matrix.M33, matrix.M43);
    }

    private static float Smooth(float share) => share * share * (3 - 2 * share);
    private static float Share(uint seed, int figure) => (Mix(seed + (uint)figure * 0x9E3779B9u) >> 8) / 16777216f;

    private static uint Mix(uint value)
    {
        value = (value ^ value >> 16) * 0x7FEB352Du;
        value = (value ^ value >> 15) * 0x846CA68Bu;
        return value ^ value >> 16;
    }

    public void Dispose() { _resident?.Dispose(); _resident = null; }
}
