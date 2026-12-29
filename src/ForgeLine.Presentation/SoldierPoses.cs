using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Graphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.WorldTables;

namespace ForgeLine.Presentation;

/// <summary>A squad that has to be posed for the current picture.</summary>
internal readonly record struct SoldierSquad(int Root, RuntimeSkinBinding Skin, InfantryAnimationPose Pose, EntityId Entity, uint Identity,
    float Detail, float Diameter, bool InMainView, bool Coarse);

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
    // A single action never starts later than this share, so that everybody still finishes it.
    private const float LatestStart = .3f, LatestChange = .5f;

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
        if (_squads.Count > MaximumSquads)
        {
            Unposed = _squads.Count - MaximumSquads;
            _squads.Sort(static (left, right) => left.InMainView != right.InMainView ? right.InMainView.CompareTo(left.InMainView) :
                right.Diameter.CompareTo(left.Diameter) is not 0 and int size ? size : left.Root.CompareTo(right.Root));
            _squads.RemoveRange(MaximumSquads, Unposed);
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
        RuntimeSkinBinding.SampledClip clip = skin.Get(pose.Action), from = skin.Get(pose.From);
        Span<RuntimeSkinBinding.PoseSample> samples = stackalloc RuntimeSkinBinding.PoseSample[skin.FigureCount], fromSamples = stackalloc RuntimeSkinBinding.PoseSample[skin.FigureCount];
        Span<float> fromShares = stackalloc float[skin.FigureCount];
        bool changes = false;
        for (int figure = 0; figure < skin.FigureCount; figure++)
        {
            // The first soldier fires the shot that everybody sees, so he keeps the time of the squad.
            float own = Share(seed, figure);
            samples[figure] = clip.At(pose.Phase, pose.Loop, pose.Loop ? own : figure == 0 ? 0 : own * LatestStart, squad.Coarse);
            float late = 1 + own * LatestChange;
            fromShares[figure] = pose.FromShare > 0 ? Smooth(MathF.Min(1, (float)pose.FromShare * late)) : 0;
            if (fromShares[figure] <= 0) continue;
            changes = true;
            fromSamples[figure] = from.At(pose.FromPhase, pose.FromLoop, pose.FromLoop ? own : figure == 0 ? 0 : own * LatestStart, coarse: true);
        }
        int joints = skin.Parents.Length;
        if (!changes)
            for (int joint = 0; joint < joints; joint++)
            {
                (int step, float share) = samples[skin.Figures[joint]];
                ReadOnlySpan<Vector4> first = clip.Matrices.AsSpan((step * joints + joint) * 3, 3);
                Span<Vector4> matrix = target.Slice(joint * 3, 3);
                if (share <= 0) { first.CopyTo(matrix); continue; }
                ReadOnlySpan<Vector4> second = clip.Matrices.AsSpan(((step + 1) * joints + joint) * 3, 3);
                for (int column = 0; column < 3; column++) matrix[column] = first[column] + (second[column] - first[column]) * share;
            }
        else PoseBetween(skin, clip, from, samples, fromSamples, fromShares, target);
        if (squad.Detail < 1)
            for (int joint = 0; joint < joints; joint++)
            {
                target[joint * 3] = Vector4.Lerp(Vector4.UnitX, target[joint * 3], squad.Detail);
                target[joint * 3 + 1] = Vector4.Lerp(Vector4.UnitY, target[joint * 3 + 1], squad.Detail);
                target[joint * 3 + 2] = Vector4.Lerp(Vector4.UnitZ, target[joint * 3 + 2], squad.Detail);
            }
    }

    // Two actions can be far apart, so here every joint turns around its own parent.
    private static void PoseBetween(RuntimeSkinBinding skin, RuntimeSkinBinding.SampledClip clip, RuntimeSkinBinding.SampledClip from,
        ReadOnlySpan<RuntimeSkinBinding.PoseSample> samples, ReadOnlySpan<RuntimeSkinBinding.PoseSample> fromSamples, ReadOnlySpan<float> fromShares, Span<Vector4> target)
    {
        int joints = skin.Parents.Length;
        Span<Matrix4x4> places = stackalloc Matrix4x4[RuntimeSkinData.MaximumJoints];
        for (int joint = 0; joint < joints; joint++)
        {
            int figure = skin.Figures[joint];
            (int step, float share) = samples[figure];
            int place = step * joints + joint, next = share > 0 ? place + joints : place;
            Vector3 translation = Vector3.Lerp(clip.Translations[place], clip.Translations[next], share);
            Quaternion rotation = Quaternion.Lerp(clip.Rotations[place], clip.Rotations[next], share);
            if (fromShares[figure] > 0)
            {
                int old = fromSamples[figure].Step * joints + joint;
                translation = Vector3.Lerp(translation, from.Translations[old], fromShares[figure]);
                rotation = Quaternion.Slerp(rotation, from.Rotations[old], fromShares[figure]);
            }
            places[joint] = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            if (skin.Parents[joint] >= 0) places[joint] *= places[skin.Parents[joint]];
            Store(skin.InverseBinds[joint] * places[joint], target.Slice(joint * 3, 3));
        }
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
