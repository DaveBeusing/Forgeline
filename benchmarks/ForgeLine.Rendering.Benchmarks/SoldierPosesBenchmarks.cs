using BenchmarkDotNet.Attributes;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Jobs;
using ForgeLine.Presentation;
using ForgeLine.Presentation.Squads;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>The joints of one frame with 1,600 visible soldiers, each in a step of his own.</summary>
[MemoryDiagnoser]
public class SoldierPosesBenchmarks : IDisposable
{
    private static readonly string[] Families = ["rifle_squad", "combat_engineer"];
    private readonly SoldierSquad[] _squads = new SoldierSquad[SoldierPoses.MaximumSquads];
    private readonly SoldierSquad[] _fallen = new SoldierSquad[FallenSoldiers.Maximum];
    private SoldierPoses _poses = null!;
    private WorkerTeam _workers = null!;
    private int _frame;

    /// <summary>Whether all squads are just changing from one action to another, which is the most expensive case.</summary>
    [Params(false, true)]
    public bool Changing { get; set; }

    /// <summary>Whether every soldier has a place and an action of his own, as in a match.</summary>
    [Params(false, true)]
    public bool Spread { get; set; }

    [Params(0, 3)]
    public int Helpers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        RuntimeAssetCatalog catalog = PresentationBenchmarks.LoadRuntimeAssets();
        RuntimeSkinBinding[] skins = [.. Families.Select(family =>
        {
            AssetId id = AssetId.Parse("skin.directorate." + family);
            return new RuntimeSkinBinding(RuntimeSkinData.FromPayload(catalog.Read(id).Payload),
                catalog.Get(id).AnimationReferences.Select(clip => RuntimeAnimationData.FromPayload(catalog.Read(AssetId.Parse(clip)).Payload)));
        })];
        _workers = new WorkerTeam(Helpers);
        _poses = new SoldierPoses(new PresentationBenchmarks.NullGraphicsDevice());
        int actions = Enum.GetValues<InfantryAction>().Length;
        for (int i = 0; i < _squads.Length; i++)
        {
            InfantryAnimationPose pose = new(true, (InfantryAction)(i % actions), i * .137, true);
            if (Changing) pose = pose with { From = InfantryAction.Walk, FromPhase = i * .071, FromLoop = true, FromShare = .2 + i % 4 * .2 };
            if (Spread) pose = pose with { Soldiers = new([.. Enumerable.Range(0, SquadSoldiers.Count).Select(k => new Soldier(true, new(k % 2 * 3 - 1.5f, k / 2 * 3 - 1.5f), k * .4f, 0, pose with { Phase = pose.Phase + k * .2 }, default))]) };
            _squads[i] = new(i, skins[i / 13 % 2], pose, new EntityId((uint)i + 1, 1), 0, 1, 40, true, false);
        }
        for (int i = 0; i < _fallen.Length; i++)
        {
            // Each lies alone on a slope.
            var body = new Soldier(true, default, i * .3f, 0, new(true, InfantryAction.FallAhead + i % 6, 1, false), default) { Twist = .3f, Ground = new(.2f, .3f) };
            _fallen[i] = new(_squads.Length + i, skins[i % 2], body.Pose with { Action = InfantryAction.Death, Soldiers = SquadMovement.Alone(i % 4, body) }, new EntityId((uint)(_squads.Length + i) + 1, 1), 0, 1, 40, true, false);
        }
        for (int frame = 0; frame < 8; frame++) OneFrame();
        Console.WriteLine($"Posed {_poses.Count} squads, {_poses.Matrices.Length * 16} bytes of joints.");
    }

    [Benchmark]
    public int OneFrame() => Compose(false);

    /// <summary>With as many fallen soldiers as can lie on the map.</summary>
    [Benchmark]
    public int OneFrameWithFallen() => Compose(true);

    private int Compose(bool fallen)
    {
        _frame++;
        _poses.Begin();
        foreach (ref readonly SoldierSquad squad in _squads.AsSpan()) _poses.Add(squad with { Pose = squad.Pose with { Phase = squad.Pose.Phase + _frame / 60d } });
        if (fallen) foreach (ref readonly SoldierSquad body in _fallen.AsSpan()) _poses.Add(body);
        _poses.Compose(_workers);
        _poses.Keep();
        return _poses.Count;
    }

    public void Dispose()
    {
        _poses?.Dispose();
        _workers?.Dispose();
        GC.SuppressFinalize(this);
    }
}
