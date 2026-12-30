using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

/// <summary>A skin together with the clips of all infantry actions.</summary>
internal sealed class RuntimeSkinBinding
{
    private static readonly string[] Names = ["idle","walk","run","aim","fire","reload","hit","suppression","death","cover","pinned","crouch_fire","crouch_walk",
        "sprint","crouch_run","crawl","step_left","step_right","step_back","turn_left","turn_right","idle_check","idle_radio","idle_kneel",
        "prone_fire","launcher_aim","crouch_reload","prone_reload","signal","hit_ahead","hit_left","hit_right","fall_ahead","fall_back","fall_left","fall_right","blown_ahead","blown_back"];
    // All detail levels of a role play the same clips on the same joints.
    private static readonly ConditionalWeakTable<RuntimeAnimationData, SampledClip> Sampled = [];
    private readonly SampledClip?[] _clips = new SampledClip?[Names.Length];

    internal RuntimeSkinBinding(RuntimeSkinData data, IEnumerable<RuntimeAnimationData> clips)
    {
        Data = data;
        InverseBinds = data.Joints.Select(static joint => joint.InverseBind).ToArray();
        Parents = data.Joints.Select(static joint => joint.Parent).ToArray();
        // Every joint without a parent begins a soldier. All others belong to the one of their parent.
        Figures = new int[Parents.Length];
        for (int joint = 0; joint < Parents.Length; joint++) Figures[joint] = Parents[joint] < 0 ? FigureCount++ : Figures[Parents[joint]];
        Limbs = new FigureLimbs[FigureCount];
        IsUpper = new bool[Parents.Length];
        for (int figure = 0; figure < FigureCount; figure++)
        {
            int Joint(string bone) => data.Joints.ToList().FindIndex(joint => joint.Name == $"member_{figure}_{bone}");
            Limbs[figure] = new(Joint("spine"), new(Joint("thigh_left"), Joint("shin_left"), Joint("foot_left")), new(Joint("thigh_right"), Joint("shin_right"), Joint("foot_right")));
            if (Limbs[figure] is { Spine: < 0 } or { Left: { Thigh: < 0 } or { Shin: < 0 } or { Foot: < 0 } } or { Right: { Thigh: < 0 } or { Shin: < 0 } or { Foot: < 0 } })
                throw new InvalidDataException("Infantry skins require the joints of a spine and two legs for every soldier.");
        }
        for (int joint = 0; joint < Parents.Length; joint++) IsUpper[joint] = joint == Limbs[Figures[joint]].Spine || Parents[joint] >= 0 && IsUpper[Parents[joint]];
        foreach (var clip in clips)
        {
            int action = Array.IndexOf(Names, clip.Name);
            if (action < 0 || _clips[action] is not null) throw new InvalidDataException("Skin clip names must uniquely identify supported infantry actions.");
            int[] nodes = data.Bind(clip);
            _clips[action] = Sampled.GetValue(clip, key => new(data, key, nodes));
        }
        if (_clips.Any(static clip => clip is null)) throw new InvalidDataException($"Infantry skins require the clips {string.Join('/', Names)}.");
    }

    internal RuntimeSkinData Data { get; }
    internal Matrix4x4[] InverseBinds { get; }
    internal int[] Parents { get; }
    internal int[] Figures { get; }
    internal int FigureCount { get; }
    internal FigureLimbs[] Limbs { get; }
    /// <summary>The spine and everything that hangs on it: arms, head and weapon.</summary>
    internal bool[] IsUpper { get; }
    internal SampledClip Get(InfantryAction action) => (uint)action < _clips.Length ? _clips[(int)action]! : throw new ArgumentOutOfRangeException(nameof(action));

    /// <summary>Joints and weights of every vertex in 8 bytes: four joints, then four weights that add up to 255.</summary>
    internal uint[] PackInfluences()
    {
        var packed = new uint[Data.Influences.Count * 2];
        Span<int> weights = stackalloc int[4];
        for (int vertex = 0; vertex < Data.Influences.Count; vertex++)
        {
            SkinInfluence influence = Data.Influences[vertex];
            int rest = 255, largest = 0;
            for (int i = 0; i < 4; i++)
            {
                rest -= weights[i] = (int)(influence.Weights[i] * 255 + .5f);
                if (weights[i] > weights[largest]) largest = i;
            }
            weights[largest] += rest;
            packed[vertex * 2] = (uint)(influence.A | influence.B << 8 | influence.C << 16 | influence.D << 24);
            packed[vertex * 2 + 1] = (uint)(weights[0] | weights[1] << 8 | weights[2] << 16 | weights[3] << 24);
        }
        return packed;
    }

    /// <summary>
    /// All poses of a clip, 24 per second, so that a frame only mixes two neighbours. The matrices of a joint that turns far
    /// between two of them would shrink on the way, so such a clip keeps up to eight times as many.
    /// </summary>
    internal sealed class SampledClip
    {
        internal const int Rate = 24, MostRefinement = 8;
        // Half of the angle has this cosine. A joint that turns by 15 degrees loses less than one percent of its length.
        private static readonly float SmallTurn = MathF.Cos(15 * MathF.PI / 360);
        private readonly RuntimeAnimationData _clip;
        private readonly int _refinement = 1;

        internal SampledClip(RuntimeSkinData skin, RuntimeAnimationData clip, int[] nodes)
        {
            _clip = clip;
            Joints = skin.Joints.Count;
            int steps = Math.Max(1, (int)MathF.Round(clip.Duration * Rate));
            while (_refinement < MostRefinement && TurnsFar(skin, clip, nodes, steps * _refinement)) _refinement *= 2;
            Steps = steps * _refinement;
            Matrices = new Vector4[(Steps + 1) * Joints * 3];
            Translations = new Vector3[(Steps + 1) * Joints];
            Rotations = new Quaternion[(Steps + 1) * Joints];
            var palette = new Matrix4x4[RuntimeSkinData.MaximumJoints];
            for (int step = 0; step <= Steps; step++)
            {
                float time = clip.Duration * step / Steps;
                skin.Evaluate(clip, nodes, time, palette);
                for (int joint = 0; joint < Joints; joint++)
                {
                    int place = step * Joints + joint;
                    SoldierPoses.Store(palette[joint], Matrices.AsSpan(place * 3, 3));
                    (Translations[place], Rotations[place]) = skin.SampleJoint(joint, clip, nodes[joint], time);
                    // Both signs mean the same turn, but only one of them is close to the step before.
                    if (step > 0 && Quaternion.Dot(Rotations[place - Joints], Rotations[place]) < 0) Rotations[place] = -Rotations[place];
                }
            }
        }

        private static bool TurnsFar(RuntimeSkinData skin, RuntimeAnimationData clip, int[] nodes, int steps)
        {
            for (int joint = 0; joint < nodes.Length; joint++)
            {
                Quaternion before = skin.SampleJoint(joint, clip, nodes[joint], 0).Rotation;
                for (int step = 1; step <= steps; step++)
                {
                    Quaternion after = skin.SampleJoint(joint, clip, nodes[joint], clip.Duration * step / steps).Rotation;
                    if (MathF.Abs(Quaternion.Dot(before, after)) < SmallTurn) return true;
                    before = after;
                }
            }
            return false;
        }

        internal int Joints { get; }
        internal int Steps { get; }
        /// <summary>Three columns for every joint, from the bind pose to the pose.</summary>
        internal Vector4[] Matrices { get; }
        /// <summary>Every joint relative to its parent.</summary>
        internal Vector3[] Translations { get; }
        internal Quaternion[] Rotations { get; }

        /// <param name="phase">Seconds in a loop, otherwise the finished share.</param>
        /// <param name="ahead">Share of a loop by which a soldier is ahead of the squad. In a single action, the share by which he starts later.</param>
        internal PoseSample At(double phase, bool loop, float ahead, bool coarse)
        {
            float time = loop ? _clip.LoopTime(phase + ahead * _clip.Duration) / _clip.Duration
                : ((float)Math.Clamp(phase, 0, 1) - ahead) / (1 - ahead);
            float step = Math.Clamp(time, 0, 1) * Steps;
            // Far away, 12 poses per second look the same.
            if (coarse) return new((int)(step / (2 * _refinement)) * 2 * _refinement, 0);
            int first = Math.Min((int)step, Steps - 1);
            return new(first, step - first);
        }
    }

    internal readonly record struct Leg(int Thigh, int Shin, int Foot);
    internal readonly record struct FigureLimbs(int Spine, Leg Left, Leg Right);

    /// <summary>A place between two neighbouring poses of a clip.</summary>
    internal readonly record struct PoseSample(int Step, float Share);
}
