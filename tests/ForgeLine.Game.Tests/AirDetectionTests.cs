using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Game.Tests;

public sealed class AirDetectionTests
{
    private static readonly FactionId Blue = new(1);
    private static readonly FactionId Red = new(2);

    [Fact]
    public void RadarSeesLowTargetsOnlyWithAFreeLine()
    {
        var sky = new Sky((x, _) => 60 * MathF.Exp(-(x - 1300) * (x - 1300) / 8000));
        sky.Radar(new(1000, 0, 1000), 600, 200);
        EntityId hidden = sky.Flyer(new(1550, 45, 1000));
        EntityId open = sky.Flyer(new(1000, 45, 1500));
        sky.Run(5);

        Assert.True(sky.Knowledge.IsEntityCurrentlyDetected(Blue, open));
        Assert.False(sky.Knowledge.TryGetContact(Blue, IntelligenceContactKey.FromEntity(hidden), out _));

        sky.Move(hidden, new(1550, 180, 1000));
        sky.Run(5);
        Assert.True(sky.Knowledge.IsEntityCurrentlyDetected(Blue, hidden));
    }

    [Fact]
    public void RadarSeesHighTargetsFromTwiceAsFar()
    {
        var sky = new Sky();
        sky.Radar(new(1000, 0, 1000), 600, 200);
        EntityId low = sky.Flyer(new(1700, 45, 1000));
        EntityId high = sky.Flyer(new(2150, 120, 1000));
        EntityId far = sky.Flyer(new(2250, 120, 1000));
        EntityId near = sky.Flyer(new(1150, 120, 1000));
        sky.Run(5);

        Assert.False(sky.Knowledge.IsEntityCurrentlyDetected(Blue, low));
        Assert.True(sky.Knowledge.IsEntityCurrentlyDetected(Blue, high));
        Assert.False(sky.Knowledge.IsEntityCurrentlyDetected(Blue, far));
        Assert.True(sky.Knowledge.IsEntityCurrentlyIdentified(Blue, near));
        IntelligenceContact contact = sky.Contact(high);
        Assert.True(contact is { IsAir: true, IsHeard: false, IdentityKey: 0 });
    }

    [Theory]
    [InlineData(45, 45, 300, true)] // Both above the trees.
    [InlineData(0, 45, 300, false)] // From the ground through the wood.
    [InlineData(0, 120, 220, true)] // From the ground over the wood.
    [InlineData(45, 0, 170, false)] // Down behind the wood.
    [InlineData(120, 0, 220, true)] // Steeply down past the wood.
    public void WoodsHideOnlyWhatLiesBehindThem(float from, float to, float distance, bool seen)
    {
        var wood = new TacticalAreaDefinition("wood", "Wood", new(new(1120, 0, 900), new(1160, 0, 1100)), .8, true);
        var sky = new Sky(areas: new([wood]));
        sky.Eyes(new(1000, from, 1000), 400);
        EntityId target = sky.Flyer(new(1000 + distance, to, 1000), airborne: to > 0);
        sky.Run(3);
        Assert.Equal(seen, sky.Knowledge.IsEntityCurrentlyIdentified(Blue, target));
    }

    [Fact]
    public void SmokeEndsBelowTheFlight()
    {
        var smoke = new SmokeScreenSet();
        Assert.True(smoke.TryAdd(new(1100, 0, 1000), 15));
        var policy = new VisualOcclusionPolicy(new Ground(null), TacticalAreaSet.Empty, smoke);
        Assert.Equal(VisualTraceResult.SmokeOccluded, policy.EvaluateInAir(new(1000, 0, 1000), new(1300, 40, 1000)));
        Assert.Equal(VisualTraceResult.Clear, policy.EvaluateInAir(new(1000, 0, 1000), new(1200, 80, 1000)));
        Assert.Equal(VisualTraceResult.Clear, policy.EvaluateInAir(new(1000, 50, 1000), new(1300, 40, 1000)));
    }

    [Fact]
    public void SoundGivesARoughContactThatSightReplaces()
    {
        // The hill hides the unit, but not its sound.
        var sky = new Sky((x, _) => 150 * MathF.Exp(-(x - 1200) * (x - 1200) / 3000));
        sky.Eyes(new(1000, 0, 1000), 500);
        EntityId loud = sky.Flyer(new(1410, 45, 1010), noise: 700);
        EntityId quiet = sky.Flyer(new(1410, 45, 1100));
        sky.Run(3);

        IntelligenceContact heard = sky.Contact(loud);
        Assert.True(heard is { IsAir: true, IsHeard: true, State: IntelligenceState.Detected, IdentityKey: 0 });
        Assert.Equal(new Vector3(1408, 0, 1024), heard.LastKnownPosition);
        Assert.False(sky.Knowledge.TryGetContact(Blue, IntelligenceContactKey.FromEntity(quiet), out _));

        sky.Move(loud, new(1000, 45, 1300));
        sky.Run(3);
        IntelligenceContact seen = sky.Contact(loud);
        Assert.True(seen is { IsAir: true, IsHeard: false, State: IntelligenceState.Identified });

        // The last good place stays for a second before the sound takes over again.
        sky.Move(loud, new(1410, 45, 1010));
        sky.Run(5);
        Assert.False(sky.Contact(loud).IsHeard);
        sky.Run(FactionIntelligenceStore.HeardDelayTicks);
        Assert.True(sky.Contact(loud).IsHeard);
    }

    [Fact]
    public void UnitsOnTheGroundAreNeitherHeardNorShownAsAir()
    {
        var sky = new Sky();
        sky.Eyes(new(1000, 0, 1000), 300);
        EntityId down = sky.Flyer(new(1100, 0, 1000), noise: 700, airborne: false);
        EntityId away = sky.Flyer(new(1500, 0, 1000), noise: 700, airborne: false);
        sky.Run(3);
        Assert.False(sky.Contact(down).IsAir);
        Assert.False(sky.Knowledge.TryGetContact(Blue, IntelligenceContactKey.FromEntity(away), out _));
    }

    [Fact]
    public void ManyTargetsShareTheBudgetInTurn()
    {
        var sky = new Sky();
        sky.Radar(new(2000, 0, 2000), 600, 0);
        EntityId[] flyers = [.. Enumerable.Range(0, 300).Select(index => sky.Flyer(new(1800 + index % 20 * 20, 50, 1800 + index / 20 * 20)))];
        var known = new HashSet<EntityId>();
        for (int tick = 0; tick < 300; tick++)
        {
            sky.Run(1);
            int current = flyers.Count(unit => sky.Knowledge.IsEntityCurrentlyDetected(Blue, unit));
            Assert.InRange(current, 0, BattlefieldIntelligenceSystem.MaximumVisualTracesPerSensor);
            known.UnionWith(flyers.Where(unit => sky.Knowledge.TryGetContact(Blue, IntelligenceContactKey.FromEntity(unit), out _)));
        }

        Assert.Equal(flyers.Length, known.Count);
    }

    private sealed class Ground(Func<float, float, float>? height) : ITerrainQuery
    {
        public AxisAlignedBounds WorldBounds { get; } = new(Vector3.Zero, new(4096, 400, 4096));

        public bool TrySampleHeight(float worldX, float worldZ, out float result)
        {
            result = height?.Invoke(worldX, worldZ) ?? 0;
            return worldX is >= 0 and <= 4096 && worldZ is >= 0 and <= 4096;
        }

        public bool TrySampleNormal(float worldX, float worldZ, out Vector3 normal)
        {
            normal = Vector3.UnitY;
            return true;
        }
    }

    private sealed class Sky
    {
        private readonly SimulationCoordinator _simulation = new(ticksPerSecond: 20);

        public Sky(Func<float, float, float>? height = null, TacticalAreaSet? areas = null) =>
            _simulation.RegisterSystem(new BattlefieldIntelligenceSystem(Knowledge,
                visualOcclusion: new VisualOcclusionPolicy(new Ground(height), areas ?? TacticalAreaSet.Empty)));

        public FactionIntelligenceStore Knowledge { get; } = new();

        public void Eyes(Vector3 position, float range)
        {
            EntityId unit = Place(position);
            _simulation.Entities.AddComponent(unit, new VisualSensorState(Blue, range));
            if (position.Y > 0) _simulation.Entities.AddComponent(unit, AirMovementState.At(position));
        }

        public void Radar(Vector3 position, float range, float identification) =>
            _simulation.Entities.AddComponent(Place(position), new RadarSensorState(Blue, range, identification, 1));

        public EntityId Flyer(Vector3 position, float noise = 0, bool airborne = true)
        {
            EntityId unit = Place(position);
            _simulation.Entities.AddComponent(unit, new IntelligenceSignature(Red, 7));
            _simulation.Entities.AddComponent(unit, AirMovementTests.Hovering with { NoiseRangeMeters = noise });
            AirMovementState state = AirMovementState.At(position);
            _simulation.Entities.AddComponent(unit, airborne ? state : state with { Status = FlightStatus.Down });
            return unit;
        }

        public void Move(EntityId unit, Vector3 position) =>
            _simulation.Entities.SetComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));

        public IntelligenceContact Contact(EntityId unit)
        {
            Assert.True(Knowledge.TryGetContact(Blue, IntelligenceContactKey.FromEntity(unit), out IntelligenceContact contact));
            return contact;
        }

        public void Run(int ticks) => _simulation.RunTicks((ulong)ticks, TestContext.Current.CancellationToken);

        private EntityId Place(Vector3 position)
        {
            EntityId unit = _simulation.Entities.CreateEntity();
            _simulation.Entities.AddComponent(unit, new WorldTransform(position, Quaternion.Identity, Vector3.One));
            return unit;
        }
    }
}
