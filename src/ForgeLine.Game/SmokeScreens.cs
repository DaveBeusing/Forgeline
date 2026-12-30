using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>One smoke cloud on the ground. It grows, stands, shrinks and disappears without other influence.</summary>
public readonly record struct SmokeCloud(Vector3 Center, float RadiusMeters, SimulationTick CreatedAt, SimulationTick ExpiresAt)
{
    /// <summary>Time that the cloud of an artillery smoke round stands.</summary>
    public const int ShellDurationTicks = 30 * FixedTickClock.DefaultTicksPerSecond;

    public const int GrowTicks = 2 * FixedTickClock.DefaultTicksPerSecond;
    public const int FadeTicks = 3 * FixedTickClock.DefaultTicksPerSecond;
    private const float SmallestShare = .35f;

    public float RadiusAt(SimulationTick tick)
    {
        if (tick < CreatedAt || tick >= ExpiresAt) return 0;
        float grown = (tick.Value - CreatedAt.Value) / (float)GrowTicks, left = (ExpiresAt.Value - tick.Value) / (float)FadeTicks;
        return RadiusMeters * float.Lerp(SmallestShare, 1, Math.Clamp(MathF.Min(grown, left), 0, 1));
    }
}

/// <summary>Smoke charges of a vehicle. Supply refills them from its ammunition.</summary>
public readonly record struct SmokeLauncher(int Charges, int MaximumCharges, SimulationTick NextRefillTick)
{
    public const int CloudsPerCharge = 3;
    public const float CloudRadiusMeters = 10;
    public const float DistanceMeters = 26;
    public const int DurationTicks = 20 * FixedTickClock.DefaultTicksPerSecond;
    public const int RefillTicks = 5 * FixedTickClock.DefaultTicksPerSecond;
    public const double AmmunitionPerCharge = 4;

    /// <summary>Angle between two clouds. They overlap, so one charge makes a closed wall.</summary>
    private const float SpreadRadians = .6f;

    /// <summary>Uses one charge for a wall of smoke in the given direction. False without a launcher or a charge.</summary>
    internal static bool TryLaunch(SimulationContext context, EntityId unit, Vector3 direction)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.TryGetComponent(unit, out SmokeLauncher launcher) || launcher.Charges <= 0 ||
            !entities.TryGetComponent(unit, out WorldTransform pose)) return false;
        var flat = new Vector2(direction.X, direction.Z);
        if (flat.LengthSquared() < .0001f)
        {
            Vector3 ahead = Vector3.Transform(Vector3.UnitZ, pose.Rotation);
            flat = new(ahead.X, ahead.Z);
        }
        flat = Vector2.Normalize(flat);
        // Vehicles side by side share one wall instead of spending their charges on the same place.
        if (SmokeSystem.StartedNear(context, pose.Position + new Vector3(flat.X, 0, flat.Y) * DistanceMeters)) return true;
        float heading = MathF.Atan2(flat.X, flat.Y);
        for (int cloud = 0; cloud < CloudsPerCharge; cloud++)
        {
            (float sin, float cos) = MathF.SinCos(heading + (cloud - (CloudsPerCharge - 1) / 2f) * SpreadRadians);
            SmokeSystem.Create(context, pose.Position + new Vector3(sin, 0, cos) * DistanceMeters, CloudRadiusMeters, DurationTicks);
        }
        entities.SetComponent(unit, launcher with
        {
            Charges = launcher.Charges - 1,
            NextRefillTick = new(context.Tick.Value + RefillTicks)
        });
        return true;
    }

    /// <summary>
    /// Uses one charge for smoke around the vehicle and on its way ahead. It hides the vehicle from above, where a wall
    /// in front of it would not.
    /// </summary>
    internal static bool TryCover(SimulationContext context, EntityId unit)
    {
        EntityRegistry entities = context.Entities;
        if (!entities.TryGetComponent(unit, out SmokeLauncher launcher) || launcher.Charges <= 0 ||
            !entities.TryGetComponent(unit, out WorldTransform pose)) return false;
        if (SmokeSystem.StartedNear(context, pose.Position)) return true;
        Vector3 ahead = Vector3.Transform(Vector3.UnitZ, pose.Rotation) with { Y = 0 };
        for (int cloud = 0; cloud < CloudsPerCharge; cloud++)
            SmokeSystem.Create(context, pose.Position + ahead * (cloud * CloudRadiusMeters), CloudRadiusMeters, DurationTicks);
        entities.SetComponent(unit, launcher with
        {
            Charges = launcher.Charges - 1,
            NextRefillTick = new(context.Tick.Value + RefillTicks)
        });
        return true;
    }

    /// <summary>
    /// Direction of the nearest enemy that the faction currently knows about within 300 m.
    /// Otherwise the given fallback direction.
    /// </summary>
    internal static Vector3 TowardEnemy(IReadOnlyList<IntelligenceContact> contacts, Vector3 position, Vector3 fallback)
    {
        float nearest = 300 * 300;
        foreach (IntelligenceContact contact in contacts)
        {
            Vector3 offset = contact.LastKnownPosition - position;
            float distance = offset.X * offset.X + offset.Z * offset.Z;
            if (!contact.IsCurrent || distance >= nearest) continue;
            nearest = distance;
            fallback = offset;
        }
        return fallback;
    }
}

/// <summary>Ends old smoke and publishes the current clouds to the sight checks of the same tick.</summary>
public sealed class SmokeSystem(SmokeScreenSet screens) : ISimulationSystem
{
    private readonly List<EntityId> _expired = [];

    // Same phase as orders: smoke launched by a command blocks sight from the tick it is launched in.
    public SimulationPhase Phase => SimulationPhase.OrderProcessing;

    public int ActiveClouds => screens.Count;

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        screens.Clear();
        _expired.Clear();
        foreach (EntityId entity in context.Entities.Query<SmokeCloud>(QueryIterationOrder.StableByEntityIndex))
        {
            SmokeCloud cloud = context.Entities.GetComponent<SmokeCloud>(entity);
            float radius = cloud.RadiusAt(context.Tick);
            if (radius <= 0) { _expired.Add(entity); continue; }
            screens.TryAdd(cloud.Center, radius);
        }
        foreach (EntityId entity in _expired) context.Entities.DestroyEntity(entity);
    }

    /// <summary>Creates a cloud. At the limit it replaces the one that would end first.</summary>
    internal static void Create(SimulationContext context, Vector3 center, float radiusMeters, int durationTicks)
    {
        EntityRegistry entities = context.Entities;
        int count = 0;
        EntityId first = EntityId.Invalid;
        SimulationTick end = new(ulong.MaxValue);
        foreach (EntityId entity in entities.Query<SmokeCloud>(QueryIterationOrder.StableByEntityIndex))
        {
            count++;
            SmokeCloud cloud = entities.GetComponent<SmokeCloud>(entity);
            if (cloud.ExpiresAt >= end) continue;
            end = cloud.ExpiresAt;
            first = entity;
        }
        if (count >= SmokeScreenSet.MaximumClouds) entities.DestroyEntity(first);
        EntityId created = entities.CreateEntity();
        entities.AddComponent(created, new SmokeCloud(center, radiusMeters, context.Tick, new(context.Tick.Value + (ulong)durationTicks)));
    }

    internal static bool StartedNear(SimulationContext context, Vector3 center)
    {
        foreach (EntityId entity in context.Entities.Query<SmokeCloud>())
        {
            SmokeCloud cloud = context.Entities.GetComponent<SmokeCloud>(entity);
            float x = cloud.Center.X - center.X, z = cloud.Center.Z - center.Z;
            if (cloud.CreatedAt == context.Tick && x * x + z * z <= SmokeLauncher.CloudRadiusMeters * SmokeLauncher.CloudRadiusMeters) return true;
        }
        return false;
    }
}
