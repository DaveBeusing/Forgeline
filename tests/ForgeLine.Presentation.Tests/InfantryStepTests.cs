using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation.Squads;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Follows the soles of a squad over the ground, as the game would show them.</summary>
public sealed class InfantryStepTests
{
    private const double Tick = .05;
    private const float Scale = 1.8f;
    private static readonly InfantryActionInput Live = new(true, false, false, false, false, 0, false, InfantryPosture.Standing);

    [Theory]
    [InlineData((int)InfantryPosture.Standing, 1.3f, 0, 0, InfantryAction.Walk)]
    [InlineData((int)InfantryPosture.Standing, 2.2f, 0, 0, InfantryAction.Walk)]
    [InlineData((int)InfantryPosture.Standing, 4, 0, 0, InfantryAction.Run)]
    [InlineData((int)InfantryPosture.Standing, 7.2f, 0, 0, InfantryAction.Sprint)]
    [InlineData((int)InfantryPosture.Standing, 1, 90, 0, InfantryAction.StepLeft)]
    [InlineData((int)InfantryPosture.Standing, 1, -90, 0, InfantryAction.StepRight)]
    [InlineData((int)InfantryPosture.Standing, 1, 180, 0, InfantryAction.StepBack)]
    [InlineData((int)InfantryPosture.Standing, 0, 0, 1.5f, InfantryAction.TurnLeft)]
    [InlineData((int)InfantryPosture.Standing, 0, 0, -1.5f, InfantryAction.TurnRight)]
    [InlineData((int)InfantryPosture.Suppressed, 1, 0, 0, InfantryAction.CrouchWalk)]
    [InlineData((int)InfantryPosture.Suppressed, 3, 0, 0, InfantryAction.CrouchRun)]
    [InlineData((int)InfantryPosture.Pinned, .5f, 0, 0, InfantryAction.Crawl)]
    public void ASoleOnTheGroundStaysInItsPlace(int posture, float speed, float heading, float turning, InfantryAction expected)
    {
        float angle = heading * MathF.PI / 180;
        Vector3 velocity = new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * speed;
        InfantryActionInput input = Live with { Posture = (InfantryPosture)posture };
        InfantryAnimationPose pose = default;
        for (int tick = 0; tick < 20; tick++) pose = InfantryAnimationState.Advance(pose, input, Tick, new(speed, angle, turning), -1);
        Assert.Equal(expected, pose.Action);
        var soles = new Soles();
        for (int tick = 0; tick < 60; tick++)
        {
            InfantryAnimationPose next = InfantryAnimationState.Advance(pose, input, Tick, new(speed, angle, turning), -1);
            for (int frame = 0; frame < 3; frame++)
            {
                float seconds = (tick + frame / 3f) * (float)Tick;
                // Every soldier turns around himself.
                InfantryAnimationPose shown = InfantryAnimationPose.Interpolate(pose, next, frame / 3f);
                if (turning != 0) shown = shown with { Soldiers = new([.. SquadSoldiers.MeshPlaces.Select(place => new Soldier(true, place, turning * seconds, 0, shown, default))]) };
                soles.Follow(shown, velocity * seconds, Quaternion.Identity);
            }
            pose = next;
        }
        Assert.True(soles.Contacts > 10, $"{soles.Contacts} contacts");
        Assert.True(soles.FarthestSlide < .05f, $"{expected}: {soles.FarthestSlide} m");
    }

    [Theory]
    [InlineData((int)InfantryPosture.Standing, (int)InfantryPosture.Cover)]
    [InlineData((int)InfantryPosture.Suppressed, (int)InfantryPosture.Standing)]
    public void FeetAreLiftedWhenASquadKneelsDownOrGetsUp(int before, int after)
    {
        InfantryAnimationPose pose = default;
        for (int tick = 0; tick < 20; tick++) pose = InfantryAnimationState.Advance(pose, Live with { Posture = (InfantryPosture)before }, Tick, default, -1);
        var soles = new Soles(); var jumps = new Soles(simple: true);
        for (int tick = 0; tick < 14; tick++)
        {
            InfantryAnimationPose next = InfantryAnimationState.Advance(pose, Live with { Posture = (InfantryPosture)after }, Tick, default, -1);
            for (int frame = 0; frame < 3; frame++)
                foreach (Soles each in (Soles[])[soles, jumps]) each.Follow(InfantryAnimationPose.Interpolate(pose, next, frame / 3f), Vector3.Zero, Quaternion.Identity);
            pose = next;
        }
        Assert.True(soles.FarthestSlide < jumps.FarthestSlide * .5f, $"{soles.FarthestSlide} m instead of {jumps.FarthestSlide} m");
        Assert.True(soles.Lowest > -.05f, $"{soles.Lowest} m below the ground");
    }

    [Fact]
    public void EveryTransitionIsContinuous()
    {
        // A soldier may move fast, but no joint may jump between two pictures.
        (InfantryActionInput Input, InfantryMotion Motion)[] states =
        [
            (Live, default), (Live, new(1.5)), (Live, new(4)), (Live, new(7)), (Live, default), (Live with { Aiming = true }, default),
            (Live with { Aiming = true }, new(1.5)), (Live with { Posture = InfantryPosture.Cover }, default), (Live with { Posture = InfantryPosture.Pinned }, default),
            (Live with { Posture = InfantryPosture.Pinned }, new(.5)), (Live with { Posture = InfantryPosture.Suppressed }, new(1)), (Live with { Posture = InfantryPosture.Suppressed }, new(3)),
            (Live, new(1, 1.5)), (Live, new(1, 3.1)), (Live, new(0, 0, 1.5)), (Live, new(0, 0, -1.5)), (Live with { Posture = InfantryPosture.Pinned }, default), (Live, default)
        ];
        RuntimeSkinBinding skin = SoldierPosesTests.Levels.Value[2];
        var joints = new Vector4[skin.Parents.Length * 3]; Vector3[]? earlier = null;
        InfantryAnimationPose pose = default;
        foreach ((InfantryActionInput input, InfantryMotion motion) in states)
            for (int tick = 0; tick < 24; tick++)
            {
                InfantryAnimationPose next = InfantryAnimationState.Advance(pose, input, Tick, motion, -1);
                for (int frame = 0; frame < 3 && pose.IsSpecified; frame++)
                {
                    SoldierPoses.Pose(new(1, skin, InfantryAnimationPose.Interpolate(pose, next, frame / 3f), new EntityId(7, 1), 0, 1, 100, true, false), joints);
                    Vector3[] places = [.. Enumerable.Range(0, skin.Parents.Length).Select(joint =>
                    {
                        Assert.True(Matrix4x4.Invert(skin.InverseBinds[joint], out Matrix4x4 bind));
                        return Move(joints, joint, bind.Translation) * Scale;
                    })];
                    for (int joint = 0; earlier is not null && joint < places.Length; joint++)
                    {
                        float way = Vector3.Distance(places[joint], earlier[joint]);
                        // 15 metres per second. The swinging foot of a runner is a little faster.
                        Assert.True(way < (motion.Speed > InfantryGaits.RunSpeed ? .4f : .25f), $"{pose.Action} to {next.Action}, {pose.FromShare}: {skin.Data.Joints[joint].Name} jumps {way} m");
                    }
                    earlier = places;
                }
                pose = next;
            }
    }

    [Fact]
    public void SoldiersStandUprightOnAHill()
    {
        RuntimeSkinBinding skin = SoldierPosesTests.Levels.Value[2];
        var level = new Vector4[skin.Parents.Length * 3]; var hill = new Vector4[level.Length];
        var slope = new Vector2(.2f, -.3f);
        SoldierSquad squad = new(1, skin, new(true, InfantryAction.Walk, .3, true), new EntityId(7, 1), 0, 1, 100, true, false);
        SoldierPoses.Pose(squad, level); SoldierPoses.Pose(squad with { Pose = squad.Pose with { Slope = slope } }, hill);
        foreach (RuntimeMeshVertex vertex in skin.Data.Mesh.Vertices.Take(200))
        {
            int joint = skin.Data.Influences[0].A;
            Vector3 a = Move(level, joint, new(vertex.X, vertex.Y, vertex.Z)), b = Move(hill, joint, new(vertex.X, vertex.Y, vertex.Z));
            Assert.Equal(a.X, b.X, 5); Assert.Equal(a.Z, b.Z, 5);
            Assert.Equal(a.Y + a.X * slope.X + a.Z * slope.Y, b.Y, 4);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheHillBelowASquadIsFoundForUnitsAsTheGameCreatesThem(bool engineer)
    {
        var hill = new Hill();
        UnitDefinition unit = DirectorateContent.CreateUnitCatalog()[engineer ? UnitIds.CombatEngineer : UnitIds.RifleSquad];
        var place = new WorldTransform(new(30, 30 * .1f + 40 * .2f + unit.Movement.HeightOffset, 40), Quaternion.Identity, unit.VisualScale);
        Vector2 slope = InfantryAnimationState.SlopeAt(hill, place);
        Assert.Equal(.1f, slope.X, 4); Assert.Equal(.2f, slope.Y, 4);
        // Looking to the left, the rise ahead is now the one to the left before.
        slope = InfantryAnimationState.SlopeAt(hill, place with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) });
        Assert.Equal(-.2f, slope.X, 4); Assert.Equal(.1f, slope.Y, 4);
        // A bridge above the ground is level.
        Assert.Equal(default, InfantryAnimationState.SlopeAt(hill, place with { Position = place.Position + new Vector3(0, 2, 0) }));
    }

    private sealed class Hill : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds => new(new(-1000f), new(1000f));
        public bool TrySampleHeight(float x, float z, out float height) { height = x * .1f + z * .2f; return true; }
        public bool TrySampleNormal(float x, float z, out Vector3 normal) { normal = Vector3.Normalize(new(-.1f, 1, -.2f)); return true; }
    }

    [Fact]
    public void WaitingSoldiersPassTheTimeOneByOne()
    {
        RuntimeSkinBinding skin = SoldierPosesTests.Levels.Value[2];
        int figure = skin.Parents.Length / skin.FigureCount * 3, busy = 0, pictures = 0;
        var full = new Vector4[skin.Parents.Length * 3]; var simple = new Vector4[full.Length];
        for (int i = 1; i <= 20; i++)
            for (int cycle = 0; cycle < 60; cycle++, pictures += 4)
            {
                SoldierSquad squad = new(1, skin, new(true, InfantryAction.Idle, cycle, true), new EntityId((uint)i, 1), 0, 1, 100, true, false);
                SoldierPoses.Pose(squad, full); SoldierPoses.Pose(squad with { Simple = true }, simple);
                for (int soldier = 0; soldier < 4; soldier++)
                    if (Enumerable.Range(soldier * figure, figure).Max(place => Vector4.Distance(full[place], simple[place])) > .3f) busy++;
            }
        Assert.InRange(busy / (float)pictures, .15f, .4f);
    }

    private static Vector3 Move(Vector4[] joints, int joint, Vector3 position)
    {
        var point = new Vector4(position, 1);
        return new(Vector4.Dot(joints[joint * 3], point), Vector4.Dot(joints[joint * 3 + 1], point), Vector4.Dot(joints[joint * 3 + 2], point));
    }

    internal sealed class Soles
    {
        private readonly RuntimeSkinBinding _skin = SoldierPosesTests.Levels.Value[1];
        private readonly (int Joint, Vector3 Place)[] _vertices;
        private readonly (Vector3 Place, float Way)[] _standing;
        private readonly bool _simple;

        internal Soles(bool simple = false)
        {
            _simple = simple;
            HashSet<int> feet = [.. _skin.Limbs.SelectMany(static limbs => new[] { limbs.Left.Foot, limbs.Right.Foot })];
            _vertices = [.. Enumerable.Range(0, _skin.Data.Influences.Count).Where(vertex => _skin.Data.Influences[vertex].Weights.X > .99f && feet.Contains(_skin.Data.Influences[vertex].A))
                .Select(vertex => { RuntimeMeshVertex place = _skin.Data.Mesh.Vertices[vertex]; return ((int)_skin.Data.Influences[vertex].A, new Vector3(place.X, place.Y, place.Z)); }).Distinct()];
            Assert.True(_vertices.Length > 40);
            _standing = new (Vector3, float)[_vertices.Length];
        }

        internal int Contacts { get; private set; }
        private readonly List<float> _ways = [];
        /// <summary>Nineteen of twenty steps slide less than this.</summary>
        internal float TypicalSlide => _ways.Order().ElementAtOrDefault((int)(_ways.Count * .95f));
        internal float FarthestSlide { get; private set; }
        internal float Lowest { get; private set; }

        internal void Follow(InfantryAnimationPose pose, Vector3 position, Quaternion rotation)
        {
            var joints = new Vector4[_skin.Parents.Length * 3];
            SoldierPoses.Pose(new(1, _skin, pose, new EntityId(7, 1), 0, 1, 100, true, false) { Simple = _simple }, joints);
            for (int i = 0; i < _vertices.Length; i++)
            {
                Vector3 place = Vector3.Transform(Move(joints, _vertices[i].Joint, _vertices[i].Place) * Scale, rotation) + position;
                float height = place.Y + Scale / 2;
                Lowest = MathF.Min(Lowest, height);
                // Half a centimetre above the ground is still a contact.
                if (height > .005f) { if (_standing[i].Place != default) _ways.Add(_standing[i].Way); _standing[i] = default; continue; }
                float way = _standing[i].Place == default ? 0 : _standing[i].Way + Vector2.Distance(new(place.X, place.Z), new(_standing[i].Place.X, _standing[i].Place.Z));
                if (_standing[i].Place == default) Contacts++;
                _standing[i] = (place, way);
                FarthestSlide = MathF.Max(FarthestSlide, way);
            }
        }
    }
}
