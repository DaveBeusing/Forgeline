using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests.WorldSelection;

/// <summary>Objects of all kinds that drive, turn, stop, take damage, appear and disappear.</summary>
internal sealed class SelectionBattle
{
    internal static readonly PlayerId Player = new(1);
    private static readonly UnitId[] Units = [UnitIds.MainBattleTank, UnitIds.RifleSquad, UnitIds.CargoTruck, UnitIds.ScoutVehicle, UnitIds.MobileArtillery];
    private static readonly WorldVisualId[] Deposits = [WorldVisualId.ResourceFerrousOre];
    private readonly Random _random;
    private readonly float _half;
    private readonly InstanceListBuilder _builder = new();
    private readonly SimulationSessionId _session;
    private PresentationSnapshotBuffer _snapshots = new();
    private uint _next = 1;
    private ulong _tick;

    internal List<RenderInstance> Instances { get; } = [];
    internal RenderWorld World { get; private set; } = new();

    internal SelectionBattle(int count, float half = 700, int seed = 602, ulong session = 1)
    {
        _random = new(seed); _half = half; _session = new(session);
        for (int i = 0; i < count; i++) Instances.Add(Create());
        Publish();
    }

    /// <summary>The same renderer world goes on with another match.</summary>
    internal void Continue(SelectionBattle next) { next.World = World; next._snapshots = new(); next.Publish(); }

    internal void Tick()
    {
        for (int i = Instances.Count - 1; i >= 0; i--)
        {
            RenderInstance item = Instances[i];
            int chance = _random.Next(400);
            if (chance == 0) { Instances.RemoveAt(i); Instances.Add(Create()); continue; }
            // Nobody comes back from the dead: a wreck keeps its lowest detail for good.
            if (item.UnitFeature is { IsSpecified: true, IsWreck: false } && chance == 1)
                item = item with { UnitFeature = item.UnitFeature with { DamageState = (UnitPresentationDamageState)_random.Next(4) } };
            if (item.BuildingFeature.IsSpecified && chance == 1)
                item = item with { BuildingFeature = item.BuildingFeature with { State = (BuildingPresentationState)_random.Next(1, 10) } };
            if (item.UnitFeature is { IsSpecified: true, IsWreck: false })
            {
                bool drives = (item.Entity.Index + _tick / 5) % 3 != 0;
                item = item with { MechanicalPose = PoseOf(item, drives), UnitFeature = item.UnitFeature with { AimYawRadians = MathF.Sin(_tick * .1f + item.Entity.Index) } };
                if (drives) item = item with
                {
                    Transform = item.Transform with
                    {
                        Position = item.Transform.Position + new Vector3(Next(-1, 1), 0, Next(-1, 1)),
                        Rotation = Quaternion.Normalize(item.Transform.Rotation * Quaternion.CreateFromYawPitchRoll(Next(-.3f, .3f), Next(-.05f, .05f), 0))
                    }
                };
            }
            else if (item.UnitFeature.Unit == UnitIds.RifleSquad && item.Entity.Index % 2 == 0) item = item with { MechanicalPose = Pose(InfantryAction.Death) };
            else item = item with { MechanicalPose = default };
            Instances[i] = item;
        }
        Publish();
    }

    private MechanicalPose PoseOf(in RenderInstance item, bool drives)
    {
        if (item.UnitFeature.Unit == UnitIds.RifleSquad)
        {
            var action = (InfantryAction)(drives ? 1 + (item.Entity.Index + _tick / 6) % 12 : 0);
            return Pose(action == InfantryAction.Death ? InfantryAction.Pinned : action);
        }
        return drives ? new(true, _tick * .3, 1, 1, .9, .1f, 0) : default;
    }

    private MechanicalPose Pose(InfantryAction action) => new(true, _tick * .3, 1, 1, .9, .1f, 0) { Infantry = new(true, action, _tick % 9 / 9d, true) };

    private float Next(float from, float to) => from + _random.NextSingle() * (to - from);

    private RenderInstance Create()
    {
        uint number = _next++;
        var instance = new RenderInstance(new(number, 1), new(new(Next(-_half, _half), Next(0, 12), Next(-_half, _half)),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, Next(0, 6)), new(Next(2, 9), Next(2, 9), Next(2, 9))), new(1), RenderMaterialHandle.Default,
            RenderVisibilityMask.World, number);
        Vector3 equal = new(instance.Transform.Scale.X);
        switch (number % 12)
        {
            case 0 or 1 or 2 or 3:
                return instance with
                {
                    Selectable = new(new PlayerId(1 + number / 12 % 2), ControllableEntityCategory.Unit),
                    UnitFeature = new(Units[_random.Next(Units.Length)], (UnitPresentationDamageState)(_random.Next(8) == 0 ? 3 : _random.Next(3)))
                };
            case 4: return instance with { InfrastructureFeature = new((InfrastructurePresentationKind)(1 + _random.Next(9)), InfrastructurePresentationState.Operational) };
            case 5: return instance with { WorldFeature = new(WorldVisualId.PropCrate, WorldPresentationKind.Prop, default, false) };
            case 6 or 7: return instance with { WorldFeature = new(WorldVisualId.VegetationConifer, WorldPresentationKind.Vegetation, default, false) };
            case 8:
                return instance with { BuildingFeature = new(BuildingIds.PowerPlant, (BuildingPresentationState)_random.Next(1, 10), Next(0, 1)) { IsCollapsing = _random.Next(9) == 0 } };
            case 9: return instance with { VfxFeature = new(VfxEffectKind.MuzzleInfantry, number, 1, true, 1) };
            case 10:
                return instance with
                {
                    Transform = instance.Transform with { Scale = equal },
                    WorldFeature = new(Deposits[_random.Next(Deposits.Length)], WorldPresentationKind.ResourceDeposit, ResourceDepositPresentationState.Untouched, true)
                    { ResourceVariant = ResourceDepositVariantCatalog.SelectAuthored(Deposits[0], (int)(number % 12), 1) }
                };
            default: return number % 24 == 11 ? instance with { DecalFeature = new(DecalKind.Scorch, .5f, DecalSurface.Ground) } : instance;
        }
    }

    internal void Publish()
    {
        _tick++;
        _builder.Begin(_tick * .05);
        foreach (RenderInstance instance in Instances) _builder.Add(instance);
        _builder.EndSection();
        (RenderInstanceList instances, InstanceChanges changes) = _builder.Finish();
        _snapshots.Publish(new(new SimulationTick(_tick), TimeSpan.FromMilliseconds(50), instances.Length, instances, sessionId: _session) { Changes = changes });
        Assert.True(World.Update(_snapshots));
    }
}
