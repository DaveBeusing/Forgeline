using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Input;
using ForgeLine.Simulation;
using static ForgeLine.Presentation.Tests.RenderSubmission.SubmissionGraphics;
using ForgeLine.Jobs;
using ForgeLine.Presentation.Tests.WorldSelection;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class SoldierPosesTests
{
    private static readonly Lazy<Dictionary<string, RuntimeSkinBinding>> Skins = new(() => new[] { "rifle_squad", "combat_engineer", "machine_gun_team", "anti_tank_team", "mortar_team", "field_medic", "recon_team", "marksman_team", "assault_squad", "drone_team", "air_defence_team" }.ToDictionary(static name => name, Load));

    [Theory]
    [InlineData("rifle_squad")]
    [InlineData("combat_engineer")]
    [InlineData("machine_gun_team")]
    [InlineData("anti_tank_team")]
    [InlineData("mortar_team")]
    [InlineData("field_medic")]
    [InlineData("recon_team")]
    [InlineData("marksman_team")]
    [InlineData("assault_squad")]
    [InlineData("drone_team")]
    [InlineData("air_defence_team")]
    public void TheJointsOfEveryActionMatchTheSkinThatDeformsVerticesOnTheProcessor(string family)
    {
        RuntimeSkinBinding skin = Skins.Value[family];
        RuntimeSkinData data = skin.Data;
        uint[] influences = skin.PackInfluences();
        var expected = new RuntimeMeshVertex[data.Mesh.Vertices.Count];
        var palette = new Matrix4x4[RuntimeSkinData.MaximumJoints];
        var joints = new Vector4[skin.Parents.Length * 3];
        foreach (InfantryAction action in Enum.GetValues<InfantryAction>())
        {
            RuntimeAnimationData clip = ReadClip(family, action);
            int[] nodes = data.Bind(clip);
            foreach (float share in (float[])[0, .31f, .5f, .98f])
            {
                // The first soldier of a squad keeps the time of a single action.
                var squad = Squad(1, new(true, action, share, false), skin);
                SoldierPoses.Pose(squad, joints);
                data.Evaluate(clip, nodes, share * clip.Duration, palette);
                data.Deform(palette, expected);
                float farthest = 0, turned = 1;
                for (int vertex = 0; vertex < expected.Length; vertex += 7)
                {
                    if (skin.Figures[data.Influences[vertex].A] != 0) continue;
                    RuntimeMeshVertex bind = data.Mesh.Vertices[vertex], wanted = expected[vertex];
                    (Vector3 position, Vector3 normal) = Move(joints, influences.AsSpan(vertex * 2, 2), new(bind.X, bind.Y, bind.Z), new(bind.NormalX, bind.NormalY, bind.NormalZ));
                    farthest = MathF.Max(farthest, Vector3.Distance(position, new(wanted.X, wanted.Y, wanted.Z)));
                    turned = MathF.Min(turned, Vector3.Dot(Vector3.Normalize(normal), new(wanted.NormalX, wanted.NormalY, wanted.NormalZ)));
                }
                // Five millimetres of a soldier in his fastest turn. The joints lie on the line between two poses instead of on the arc.
                Assert.True(farthest * 1.8f < .005f, $"{family} {action} {share}: {farthest * 1.8f} m");
                Assert.True(turned > .999f, $"{family} {action} {share}: {turned}");
            }
        }
    }

    [Fact]
    public void AChangeOfActionTurnsTheJointsInsteadOfShrinkingTheBodies()
    {
        RuntimeSkinBinding skin = Skins.Value["rifle_squad"];
        var joints = new Vector4[skin.Parents.Length * 3];
        var pose = new InfantryAnimationPose(true, InfantryAction.Pinned, .2, true) { From = InfantryAction.Run, FromPhase = .3, FromLoop = true };
        foreach (double share in (double[])[.9, .5, .1])
        {
            SoldierPoses.Pose(Squad(3, pose with { FromShare = share }, skin), joints);
            for (int joint = 0; joint < skin.Parents.Length; joint++)
                for (int column = 0; column < 3; column++)
                    Assert.Equal(1, new Vector3(joints[joint * 3 + column].X, joints[joint * 3 + column].Y, joints[joint * 3 + column].Z).Length(), 3);
        }
        var after = new Vector4[joints.Length];
        SoldierPoses.Pose(Squad(3, pose with { FromShare = 1e-7 }, skin), joints);
        SoldierPoses.Pose(Squad(3, pose, skin), after);
        for (int i = 0; i < joints.Length; i++) Assert.True(Vector4.Distance(joints[i], after[i]) < .01f);
    }

    [Fact]
    public void EverySoldierHasHisOwnStepAndTheSameSquadAlwaysHasTheSame()
    {
        RuntimeSkinBinding skin = Skins.Value["rifle_squad"];
        var walk = new InfantryAnimationPose(true, InfantryAction.Walk, .4, true);
        Vector4[] first = Pose(Squad(1, walk, skin)), again = Pose(Squad(1, walk, skin)), other = Pose(Squad(2, walk, skin));
        Assert.Equal(first, again);
        int perFigure = skin.Parents.Length / skin.FigureCount * 3;
        Assert.Equal(4, skin.FigureCount);
        for (int figure = 0; figure < 4; figure++)
            Assert.False(first.AsSpan(figure * perFigure, perFigure).SequenceEqual(other.AsSpan(figure * perFigure, perFigure)));
        // The shot that is heard belongs to the first soldier. Nobody misses the end of a single action.
        var fire = new InfantryAnimationPose(true, InfantryAction.Fire, .4, false);
        first = Pose(Squad(1, fire, skin)); other = Pose(Squad(2, fire, skin));
        Assert.True(first.AsSpan(0, perFigure).SequenceEqual(other.AsSpan(0, perFigure)));
        Assert.False(first.AsSpan(perFigure).SequenceEqual(other.AsSpan(perFigure)));
        Assert.Equal(Pose(Squad(1, fire with { Phase = 1 }, skin)), Pose(Squad(2, fire with { Phase = 1 }, skin)));
    }

    [Fact]
    public void SmallSquadsFadeIntoStandingFigures()
    {
        RuntimeSkinBinding skin = Skins.Value["rifle_squad"];
        Vector4[] still = Pose(Squad(1, new(true, InfantryAction.Pinned, 0, true), skin) with { Detail = 1e-6f });
        for (int joint = 0; joint < skin.Parents.Length; joint++)
        {
            Assert.True(Vector4.Distance(Vector4.UnitX, still[joint * 3]) < 1e-4f);
            Assert.True(Vector4.Distance(Vector4.UnitY, still[joint * 3 + 1]) < 1e-4f);
            Assert.True(Vector4.Distance(Vector4.UnitZ, still[joint * 3 + 2]) < 1e-4f);
        }
    }

    [Fact]
    public void WorkersAndOrderDoNotChangeAnyPose()
    {
        using var workers = new WorkerTeam(3);
        using SoldierPoses alone = new(null!), together = new(null!);
        SoldierSquad[] squads = Enumerable.Range(1, 120).Select(i => Squad(i, new(true, (InfantryAction)(i % 13), i * .037, i % 13 != 4),
            Skins.Value[i % 2 == 0 ? "rifle_squad" : "combat_engineer"])).ToArray();
        alone.Begin(); together.Begin();
        foreach (SoldierSquad squad in squads) alone.Add(squad);
        foreach (SoldierSquad squad in squads.Reverse()) { together.Add(squad); together.Add(squad); }
        alone.Compose(null); together.Compose(workers);
        Assert.Equal(120, alone.Count); Assert.Equal(120, together.Count);
        foreach (SoldierSquad squad in squads)
        {
            int joints = squad.Skin.Parents.Length * 3, a = (int)alone.Find(squad.Root)!.Value.Now * 3, b = (int)together.Find(squad.Root)!.Value.Now * 3;
            Assert.True(alone.Matrices.Slice(a, joints).SequenceEqual(together.Matrices.Slice(b, joints)));
        }
    }

    [Fact]
    public void BeyondSixteenHundredSoldiersTheSmallestSquadsStandStill()
    {
        using var poses = new SoldierPoses(null!);
        RuntimeSkinBinding skin = Skins.Value["rifle_squad"];
        poses.Begin();
        for (int i = 1; i <= 500; i++) poses.Add(Squad(i, new(true, InfantryAction.Walk, 0, true), skin) with { Diameter = i, InMainView = i <= 390 });
        poses.Compose(null);
        Assert.Equal(1600, SoldierPoses.MaximumSquads * 4);
        Assert.Equal(400, poses.Count); Assert.Equal(100, poses.Unposed);
        // What the picture shows comes before squads that only cast a shadow into it.
        Assert.NotNull(poses.Find(1)); Assert.NotNull(poses.Find(390));
        Assert.Null(poses.Find(490)); Assert.NotNull(poses.Find(491));
    }

    [Fact]
    public void TheNextPictureKnowsWhereTheJointsHaveBeen()
    {
        using var poses = new SoldierPoses(null!);
        RuntimeSkinBinding skin = Skins.Value["rifle_squad"];
        SoldierSquad walking = Squad(1, new(true, InfantryAction.Walk, .1, true), skin), kneeling = Squad(2, new(true, InfantryAction.Cover, .1, true), skin);
        Compose(walking, kneeling);
        Assert.Equal(poses.Find(1)!.Value.Now, poses.Find(1)!.Value.Earlier);
        Assert.False(poses.Moved(1));
        poses.Keep();
        Compose(kneeling, walking with { Pose = walking.Pose with { Phase = .2 } }, Squad(3, walking.Pose, skin));
        uint total = (uint)skin.Parents.Length * 3;
        Assert.Equal(((uint)skin.Parents.Length, total), poses.Find(1)!.Value);
        Assert.Equal((0u, total + (uint)skin.Parents.Length), poses.Find(2)!.Value);
        Assert.True(poses.Moved(1)); Assert.False(poses.Moved(2)); Assert.False(poses.Moved(3));
        // A second look at the same picture still compares with the one before.
        Compose(kneeling, walking with { Pose = walking.Pose with { Phase = .3 } });
        Assert.True(poses.Moved(1));

        void Compose(params SoldierSquad[] squads)
        {
            poses.Begin();
            foreach (SoldierSquad squad in squads) poses.Add(squad);
            poses.Compose(null);
        }
    }

    [Fact]
    public void AllViewsOfAPictureUseTheSameJointsAndAPausedPictureKeepsThem()
    {
        using var graphics = new FakeGraphicsDevice { CaptureUploads = true, TemporalAntialiasing = true, DirectionalShadows = new(DirectionalShadowQuality.Medium) };
        using var renderer = new SimpleInstanceRenderer(graphics, CardSelectionTests.Assets.Value, unitHighlights: true) { SelectsOnCard = false };
        var camera = new RtsCamera(new() { InitialDistance = 120 });
        RenderInstance[] squads = Enumerable.Range(0, 12).Select(i => Instance(i + 1, camera.Target + new Vector3(i * 12 - 66, 0, 0), new(true, InfantryAction.Walk, .2, true))).ToArray();
        renderer.ConfigureHighlights(new(new PlayerId(1), Selected: [squads[0].Entity]), new(), 1);
        RenderWorld world = World(squads);
        List<string> first = Record(out int joints), paused = Record(out _);
        Assert.Equal(first, paused);
        Assert.True(first.Count > squads.Length * 2);
        Assert.Contains(first, static line => line.StartsWith("shadow", StringComparison.Ordinal));
        Assert.Contains(first, static line => line.StartsWith("view UnitHighlight", StringComparison.Ordinal));
        // Nothing moves in a paused picture.
        Assert.DoesNotContain(first, static line => line.StartsWith("motion", StringComparison.Ordinal));
        // Every squad walks in its own step, and every view shows the same twelve.
        foreach (IGrouping<string, string> view in first.GroupBy(static line => line[..line.LastIndexOf(' ')]).Where(static view => !view.Key.Contains("Highlight", StringComparison.Ordinal)))
            Assert.Equal(squads.Length, view.Select(static line => line[(line.LastIndexOf(' ') + 1)..]).Distinct().Count());
        Assert.Equal(squads.Length, first.Select(static line => line[(line.LastIndexOf(' ') + 1)..]).Distinct().Count());
        Assert.Equal(squads.Length * joints * 3 * 16 * 2, renderer.SubmissionMetrics.SkinUploadBytes);
        for (int i = 0; i < squads.Length; i++) squads[i] = squads[i] with { MechanicalPose = squads[i].MechanicalPose with { Infantry = squads[i].MechanicalPose.Infantry with { Phase = .3 } } };
        world = World(squads);
        List<string> later = Record(out _);
        Assert.Empty(first.Intersect(later));
        Assert.Equal(squads.Length, later.Count(static line => line.StartsWith("motion", StringComparison.Ordinal)));
        Assert.Equal(squads.Length, later.Select(static line => line[(line.LastIndexOf(' ') + 1)..]).Distinct().Count());

        List<string> Record(out int jointCount)
        {
            var lines = new List<string>();
            int count = 0;
            for (int picture = 0; picture < 2; picture++)
            {
                GraphicsShadowCascades shadow = DirectionalShadowProjection.Create(camera.CaptureState(), SceneLightingSettings.Default, graphics.DirectionalShadows);
                renderer.Prepare(camera, world, new(1600, 900, 1, shadow, 100000, 1));
                var context = new FakeGraphicsCommandContext { CaptureDraws = true };
                for (int cascade = 0; cascade < shadow.Count; cascade++) renderer.RenderShadow(context, camera, world, 1, shadow[cascade], 100000, 100000, 1);
                int shadows = context.Draws.Count;
                renderer.Render(context, camera, world, 1, 1);
                int views = context.Draws.Count;
                renderer.RenderMotion(context, new GraphicsMotionCamera(camera.GetMatrices(1600, 900).ViewProjection, Matrix4x4.Identity));
                for (int i = 0; i < context.Draws.Count; i++)
                {
                    DrawRecord draw = context.Draws[i];
                    if (draw.Joints is null) continue;
                    count = Skins.Value["rifle_squad"].Parents.Length;
                    string view = i < shadows ? "shadow" : i < views ? "view" : "motion";
                    for (int squad = 0; squad < draw.InstanceCount; squad++)
                        lines.Add($"{view} {draw.Pipeline.Description.VertexShader.SourceName} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(draw.PoseOf(squad, count)))}");
                }
                renderer.Submit(); renderer.Retire();
            }
            jointCount = count;
            lines.Sort(StringComparer.Ordinal);
            return [.. lines.Distinct()];
        }
    }

    [Fact]
    public void PackedWeightsAddUpAndStayCloseToTheSource()
    {
        foreach (RuntimeSkinBinding skin in Skins.Value.Values)
        {
            uint[] packed = skin.PackInfluences();
            for (int vertex = 0; vertex < skin.Data.Influences.Count; vertex++)
            {
                uint weights = packed[vertex * 2 + 1];
                Assert.Equal(255u, (weights & 255) + (weights >> 8 & 255) + (weights >> 16 & 255) + (weights >> 24));
                for (int i = 0; i < 4; i++)
                    Assert.True(MathF.Abs((weights >> i * 8 & 255) / 255f - skin.Data.Influences[vertex].Weights[i]) < .008f);
            }
        }
    }

    // The same steps as in Posing.hlsli.
    internal static (Vector3 Position, Vector3 Normal) Move(Vector4[] joints, ReadOnlySpan<uint> influence, Vector3 position, Vector3 normal)
    {
        Vector4 x = default, y = default, z = default;
        for (int shift = 0; shift < 32; shift += 8)
        {
            float weight = (influence[1] >> shift & 255) / 255f;
            int joint = (int)(influence[0] >> shift & 255) * 3;
            x += joints[joint] * weight; y += joints[joint + 1] * weight; z += joints[joint + 2] * weight;
        }
        var point = new Vector4(position, 1); var direction = new Vector4(normal, 0);
        return (new(Vector4.Dot(x, point), Vector4.Dot(y, point), Vector4.Dot(z, point)), new(Vector4.Dot(x, direction), Vector4.Dot(y, direction), Vector4.Dot(z, direction)));
    }

    private static Vector4[] Pose(in SoldierSquad squad)
    {
        var joints = new Vector4[squad.Skin.Parents.Length * 3];
        SoldierPoses.Pose(squad, joints);
        return joints;
    }

    private static SoldierSquad Squad(int number, InfantryAnimationPose pose, RuntimeSkinBinding skin) =>
        new(number, skin, pose, new EntityId((uint)number, 1), 0, 1, 100, true, false);

    internal static RenderInstance Instance(int number, Vector3 position, InfantryAnimationPose pose) =>
        new(new EntityId((uint)number, 1), new(position, Quaternion.Identity, DirectorateContent.CreateUnitCatalog()[UnitIds.RifleSquad].VisualScale), new RenderMeshHandle(1),
            RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)number)
        {
            Selectable = new(new PlayerId(1), ControllableEntityCategory.Unit),
            UnitFeature = new(UnitIds.RifleSquad, UnitPresentationDamageState.Intact),
            MechanicalPose = new(true, 0, 0, 0, 1, 0, 0) { Infantry = pose }
        };

    internal static Func<RuntimeSkinBinding, SoldierSquad> Squad(RenderInstance instance) =>
        skin => new(1, skin, instance.MechanicalPose.Infantry, instance.Entity, instance.DebugIdentity, 1, 100, true, false);

    internal static RenderWorld World(params RenderInstance[] instances)
    {
        var snapshots = new PresentationSnapshotBuffer();
        snapshots.Publish(new(new SimulationTick(1), TimeSpan.FromMilliseconds(50), instances.Length, instances));
        var world = new RenderWorld();
        Assert.True(world.Update(snapshots));
        return world;
    }

    /// <summary>All levels of detail of the rifle squad.</summary>
    internal static readonly Lazy<RuntimeSkinBinding[]> Levels = new(() =>
    {
        RuntimeAssetCatalog assets = CardSelectionTests.Assets.Value;
        return [.. ((string[])["", ".lod1", ".lod2"]).Select(level => Load("rifle_squad" + level))];
    });

    private static RuntimeAnimationData ReadClip(string family, InfantryAction action)
    {
        RuntimeAssetCatalog assets = CardSelectionTests.Assets.Value;
        string name = System.Text.RegularExpressions.Regex.Replace(action.ToString(), "(?<=.)([A-Z])", "_$1").ToLowerInvariant();
        return assets.Get(AssetId.Parse("skin.directorate." + family)).AnimationReferences
            .Select(id => RuntimeAnimationData.FromPayload(assets.Read(AssetId.Parse(id)).Payload)).Single(clip => clip.Name == name);
    }

    private static RuntimeSkinBinding Load(string family)
    {
        RuntimeAssetCatalog assets = CardSelectionTests.Assets.Value;
        AssetId id = AssetId.Parse("skin.directorate." + family);
        return new(RuntimeSkinData.FromPayload(assets.Read(id).Payload), Enum.GetValues<InfantryAction>().Select(action => ReadClip(family, action)));
    }
}
