using BenchmarkDotNet.Attributes;
using ForgeLine.Assets;
using ForgeLine.Graphics;
using ForgeLine.Presentation;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>Skin work of one frame with 200 visible squads that all move, take cover and fire out of step.</summary>
[MemoryDiagnoser]
public class SkinFrameCacheBenchmarks : IDisposable
{
    private const int Squads = 200;
    private static readonly string[] Families = ["rifle_squad", "combat_engineer"];
    private readonly InfantryAnimationPose[] _poses = new InfantryAnimationPose[Squads];
    private readonly AssetId[] _ids = new AssetId[Families.Length];
    private readonly RuntimeMeshBuffers[] _meshes = new RuntimeMeshBuffers[Families.Length];
    private SkinFrameCache _cache = null!;
    private int _frame;

    /// <summary>Whether every squad has its own action and phase, or all of them stand in the same pose.</summary>
    [Params(false, true)]
    public bool Mixed { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        RuntimeAssetCatalog catalog = PresentationBenchmarks.LoadRuntimeAssets();
        var device = new PresentationBenchmarks.NullGraphicsDevice();
        for (int family = 0; family < Families.Length; family++)
        {
            _ids[family] = AssetId.Parse("unit.directorate." + Families[family]);
            AssetId skinId = AssetId.Parse("skin.directorate." + Families[family]);
            var skin = RuntimeSkinData.FromPayload(catalog.Read(skinId).Payload);
            var clips = catalog.Get(skinId).AnimationReferences.Select(id => RuntimeAnimationData.FromPayload(catalog.Read(AssetId.Parse(id)).Payload));
            int count = skin.Mesh.Vertices.Count;
            _meshes[family] = new RuntimeMeshBuffers(device.CreateBuffer(new((ulong)count * RuntimeMeshData.VertexStride, GraphicsBufferMemory.Upload)),
                device.CreateBuffer(new(12, GraphicsBufferMemory.Upload)), RuntimeMeshData.VertexStride, 3, skin.Mesh.Attributes, default, false, false, 1)
                { Skin = new(skin, clips) };
        }
        _cache = new SkinFrameCache(device);
        int actions = Enum.GetValues<InfantryAction>().Length;
        for (int squad = 0; squad < Squads; squad++)
            _poses[squad] = Mixed
                ? new(true, (InfantryAction)(squad % actions), squad * .137, true)
                    { From = InfantryAction.Walk, FromPhase = squad * .071, FromLoop = true, FromShare = squad % 4 / 3d }
                : new(true, InfantryAction.Walk, 0, true);
        for (int frame = 0; frame < 8; frame++) OneFrame();
        Console.WriteLine($"Evaluated {_cache.EvaluatedPoses}, approximated {_cache.ApproximatedPoses}, static {_cache.StaticFallbacks}, {_cache.ResidentBytes} bytes in two frame slots.");
    }

    [Benchmark]
    public int OneFrame()
    {
        // Every frame advances all squads by one step of the clips, so that nothing of the last frame can be reused.
        _frame++;
        _cache.Begin(_frame % 2, false);
        for (int squad = 0; squad < Squads; squad++)
        {
            int family = squad / 13 % 2;
            _cache.Resolve(_ids[family], _meshes[family], _poses[squad] with { Phase = _poses[squad].Phase + _frame / 24d }, 1, out _);
        }
        return _cache.EvaluatedPoses;
    }

    public void Dispose()
    {
        if (_cache is null) return;
        _cache.Dispose();
        foreach (RuntimeMeshBuffers mesh in _meshes) mesh.Dispose();
        GC.SuppressFinalize(this);
    }
}
