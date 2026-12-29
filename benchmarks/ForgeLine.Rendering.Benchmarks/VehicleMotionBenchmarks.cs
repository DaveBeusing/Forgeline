using System.Numerics;
using BenchmarkDotNet.Attributes;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.Presentation.Squads;
using ForgeLine.Presentation.Vehicles;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Rendering.Benchmarks;

/// <summary>80 vehicles that drive in curves between craters: what the processor does for their movement.</summary>
[MemoryDiagnoser]
public class VehicleMotionBenchmarks
{
    private const int Count = 80;
    private const double Step = .05;
    private static readonly (UnitId Unit, string Name)[] Families =
        [(UnitIds.MainBattleTank, "main_battle_tank"), (UnitIds.MobileArtillery, "self_propelled_artillery"), (UnitIds.ScoutVehicle, "scout_vehicle"), (UnitIds.CargoTruck, "cargo_truck")];

    private readonly RenderInstance[] _instances = new RenderInstance[Count];
    private readonly VehicleTraits[] _traits = new VehicleTraits[Count];
    private readonly Vector3[] _sizes = new Vector3[Count];
    private readonly MechanicalPartBinding[][] _parts = new MechanicalPartBinding[Count][];
    private readonly Matrix4x4[] _matrices = new Matrix4x4[MechanicalMeshValidation.MaximumParts];
    private MechanicalPoseHistory _history = null!;
    private VehicleGround _ground = null!;
    private TerrainWorld _terrain = null!;
    private ulong _tick;

    /// <summary>Whether the vehicles hang on their springs. Without them only wheels and gun move, as before.</summary>
    [Params(false, true)]
    public bool Springs { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        RuntimeAssetCatalog catalog = PresentationBenchmarks.LoadRuntimeAssets();
        UnitDefinitionCatalog units = DirectorateContent.CreateUnitCatalog();
        _terrain = CentralDivideTerrainFactory.Create(CentralDivideBattlefield.Create());
        var marks = new GroundMarkField();
        for (int i = 0; i < 60; i++) marks.Add(new(GroundMarkKind.Crater, new(600 + i % 10 * 14, 0, 480 + i / 10 * 14), Vector3.UnitY, 5, .95f));
        _ground = new(_terrain, marks, new SquadSurroundings(_terrain, [], []));
        _history = new();
        for (int i = 0; i < Count; i++)
        {
            (UnitId unit, string name) = Families[i % Families.Length];
            if (!VehicleTraits.TryGet(unit, out _traits[i])) throw new InvalidOperationException("The unit is not a vehicle.");
            _sizes[i] = units[unit].VisualScale;
            RuntimeAssetRecord record = catalog.Get(AssetId.Parse("unit.directorate." + name));
            _parts[i] = [.. record.MechanicalParts.Select(part =>
            {
                var socket = record.Sockets.FirstOrDefault(x => x.Name == part.Socket);
                return new MechanicalPartBinding(part, new(socket.X, socket.Y, socket.Z));
            })];
        }
        for (int i = 0; i < 40; i++) Tick();
        if (Springs && !_instances[0].MechanicalPose.Vehicle.IsSpecified) throw new InvalidOperationException("The vehicles do not move.");
    }

    /// <summary>One tick of the simulation, 20 times per second.</summary>
    [Benchmark]
    public float Tick()
    {
        _history.Begin(new SimulationSessionId(1), ++_tick, Step);
        for (int i = 0; i < Count; i++)
        {
            float angle = _tick * .035f + i, radius = 14;
            var place = new Vector2(600 + i % 10 * 14 + MathF.Cos(angle) * radius, 480 + i / 10 * 10 + MathF.Sin(angle) * radius);
            _terrain.TrySampleHeight(place.X, place.Y, out float height);
            var entity = new EntityId((uint)i + 1, 1);
            var middle = new Vector3(place.X, height + _traits[i].Lift, place.Y);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
            MechanicalPose pose = _history.Capture(entity, middle, rotation, true, (_tick + (ulong)i) % 60 == 0, 0, false,
                vehicle: Springs ? new(_ground, _traits[i], _sizes[i], 0, false, false, true) : default);
            _instances[i] = new(entity, new(middle, rotation, _sizes[i]), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
                UnitFeature: new(Families[i % Families.Length].Unit, UnitPresentationDamageState.Intact), MechanicalPose: pose);
        }
        return _instances[0].Transform.Position.X;
    }

    /// <summary>The places of all moving parts in one picture.</summary>
    [Benchmark]
    public float Frame()
    {
        float sum = 0;
        for (int i = 0; i < Count; i++)
        {
            ref readonly RenderInstance instance = ref _instances[i];
            Matrix4x4 world = Matrix4x4.CreateScale(_sizes[i]) * Matrix4x4.CreateFromQuaternion(instance.Transform.Rotation) * Matrix4x4.CreateTranslation(instance.Transform.Position);
            if (instance.MechanicalPose.Vehicle.IsSpecified) world = instance.MechanicalPose.Vehicle.Hull(_sizes[i]) * world;
            MechanicalTransforms.Compose(_parts[i], instance, world, _matrices);
            sum += _matrices[^1].M41;
        }
        return sum;
    }
}
