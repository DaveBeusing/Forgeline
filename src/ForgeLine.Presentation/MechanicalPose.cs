using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Presentation.Vehicles;

namespace ForgeLine.Presentation;

/// <summary>Copied completed-tick cosmetic state; never gameplay authority.</summary>
public readonly record struct MechanicalPose(
    bool IsSpecified,
    double TravelMeters,
    double ActiveSeconds,
    double Seconds,
    double LastShotSeconds,
    float Elevation,
    float Door)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public InfantryAnimationPose Infantry { get; init; }
    /// <summary>How a vehicle hangs on its springs. Reference scenes without it show a level vehicle.</summary>
    internal VehiclePose Vehicle { get; init; }
    /// <summary>How a helicopter hangs below its rotor. Reference scenes without it show a level one with a standing rotor.</summary>
    internal AircraftPose Aircraft { get; init; }

    public static MechanicalPose Interpolate(MechanicalPose previous, MechanicalPose current, float alpha)
    {
        if (!previous.IsSpecified || !current.IsSpecified) return current;
        double t = float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 1;
        return current with
        {
            TravelMeters = previous.TravelMeters + (current.TravelMeters - previous.TravelMeters) * t,
            ActiveSeconds = previous.ActiveSeconds + (current.ActiveSeconds - previous.ActiveSeconds) * t,
            Seconds = previous.Seconds + (current.Seconds - previous.Seconds) * t,
            Elevation = previous.Elevation + (current.Elevation - previous.Elevation) * (float)t,
            Door = previous.Door + (current.Door - previous.Door) * (float)t,
            Infantry = InfantryAnimationPose.Interpolate(previous.Infantry, current.Infantry, (float)t),
            Vehicle = VehiclePose.Interpolate(previous.Vehicle, current.Vehicle, (float)t),
            Aircraft = AircraftPose.Interpolate(previous.Aircraft, current.Aircraft, (float)t)
        };
    }
}

internal readonly record struct MechanicalPartBinding(MechanicalMeshPart Part, Vector3 Pivot)
{
    public AnimationChannel? ClipTranslation { get; init; }
    public AnimationChannel? ClipRotation { get; init; }
    public int GeometryPartIndex { get; init; } = -1;
    public Vector3 GeometryOffset { get; init; }
}

/// <summary>Mesh-load-only equivalence: identical indexed triangles up to geometric translation share a draw.</summary>
internal static class MechanicalGeometryBatching
{
    internal static void Assign(RuntimeMeshData data, Span<MechanicalPartBinding> parts)
    {
        for (int i = 0; i < parts.Length; i++)
        {
            int canonical = i; Vector3 offset = Vector3.Zero;
            for (int j = 0; j < i; j++)
                if (parts[j].GeometryPartIndex == j && Equivalent(data, parts[i], parts[j], out var translation))
                { canonical = j; offset = translation; break; }
            parts[i] = parts[i] with { GeometryPartIndex = canonical, GeometryOffset = offset };
        }
    }
    internal static bool IsFitting(MechanicalPartBinding part) =>
        part.Part is { Motion: MechanicalMotionKind.Hatch or MechanicalMotionKind.Antenna, Parent: <= 0 };

    /// <summary>
    /// Puts the hatches and antennas of a vehicle right behind its body, so that one draw can show all of them at rest.
    /// Returns the number of indices of that draw, or zero when nothing can be joined.
    /// </summary>
    internal static int JoinFittings(ref uint[] indices, Span<MechanicalPartBinding> parts)
    {
        if (parts.Length < 2 || parts[0].Part is not { Motion: MechanicalMotionKind.Static, Parent: < 0 }) return 0;
        List<int> joined = [0];
        for (int i = 1; i < parts.Length; i++) if (IsFitting(parts[i])) joined.Add(i);
        if (joined.Count == 1) return 0;
        var order = new List<uint>(indices.Length);
        var taken = new bool[indices.Length];
        var starts = new int[parts.Length];
        foreach (int i in joined)
        {
            starts[i] = order.Count;
            order.AddRange(indices.AsSpan(parts[i].Part.FirstIndex, parts[i].Part.IndexCount));
            taken.AsSpan(parts[i].Part.FirstIndex, parts[i].Part.IndexCount).Fill(true);
        }
        int fitted = order.Count;
        var places = new int[indices.Length];
        for (int i = 0; i < indices.Length; i++)
            if (!taken[i]) { places[i] = order.Count; order.Add(indices[i]); }
        for (int i = 0; i < parts.Length; i++)
            parts[i] = parts[i] with { Part = parts[i].Part with { FirstIndex = joined.Contains(i) ? starts[i] : places[parts[i].Part.FirstIndex] } };
        indices = [.. order];
        return fitted;
    }

    private static bool Equivalent(RuntimeMeshData data, in MechanicalPartBinding a, in MechanicalPartBinding b, out Vector3 offset)
    {
        offset = Vector3.Zero;
        if (a.Part.IndexCount != b.Part.IndexCount) return false;
        RuntimeMeshVertex firstA = data.Vertices[(int)data.Indices[a.Part.FirstIndex]];
        RuntimeMeshVertex firstB = data.Vertices[(int)data.Indices[b.Part.FirstIndex]];
        offset = new(firstA.X - firstB.X, firstA.Y - firstB.Y, firstA.Z - firstB.Z);
        for (int k = 0; k < a.Part.IndexCount; k++)
        {
            RuntimeMeshVertex x = data.Vertices[(int)data.Indices[a.Part.FirstIndex + k]];
            RuntimeMeshVertex y = data.Vertices[(int)data.Indices[b.Part.FirstIndex + k]];
            if (MathF.Abs(x.X - y.X - offset.X) > .00001f || MathF.Abs(x.Y - y.Y - offset.Y) > .00001f || MathF.Abs(x.Z - y.Z - offset.Z) > .00001f ||
                x.NormalX != y.NormalX || x.NormalY != y.NormalY || x.NormalZ != y.NormalZ || x.U != y.U || x.V != y.V ||
                MathF.Abs(x.TangentX - y.TangentX) > .000001f || MathF.Abs(x.TangentY - y.TangentY) > .000001f || MathF.Abs(x.TangentZ - y.TangentZ) > .000001f || x.TangentW != y.TangentW) return false;
        }
        return true;
    }
}


internal static class MechanicalMotionSpace
{
    public static Matrix4x4 Rotation(Vector3 scale, Quaternion rotation)
    {
        if (rotation == Quaternion.Identity) return Matrix4x4.Identity;
        if (!Matrix4x4.Invert(Matrix4x4.CreateScale(scale), out Matrix4x4 inverse))
            return Matrix4x4.CreateFromQuaternion(rotation);
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * inverse;
    }

    public static Vector3 RotateOffset(Vector3 offset, Vector3 scale, Quaternion rotation) =>
        Vector3.Transform(offset, Rotation(scale, rotation));
}

internal static class MechanicalTransforms
{
    /// <summary>Guns against targets in the air rise almost straight up.</summary>
    public const float MostFlakElevation = 1.35f;

    public static void Compose(ReadOnlySpan<MechanicalPartBinding> parts, in RenderInstance instance,
        Matrix4x4 world, Span<Matrix4x4> transforms, float weight = 1, RuntimeAnimationData? clip = null) =>
        Compose(parts, instance, world, transforms, Matrix4x4.Identity, default, weight, clip);

    /// <param name="place">Where the mesh sits on its object.</param>
    /// <param name="places">Where every part sits on the object, or empty.</param>
    public static void Compose(ReadOnlySpan<MechanicalPartBinding> parts, in RenderInstance instance,
        Matrix4x4 world, Span<Matrix4x4> transforms, in Matrix4x4 place, Span<Matrix4x4> places, float weight, RuntimeAnimationData? clip)
    {
        if (parts.Length > MechanicalMeshValidation.MaximumParts || transforms.Length < parts.Length)
            throw new ArgumentException("Insufficient bounded mechanical transform storage.");
        MechanicalPose pose = instance.MechanicalPose;
        bool enabled = pose.IsSpecified && instance.UnitFeature.Look != UnitPresentationDamageState.Wreck && !instance.BuildingFeature.IsDestroyed;
        if (!Matrix4x4.Decompose(world, out Vector3 scale, out _, out _)) scale = instance.Transform.Scale;
        VehiclePose vehicle = pose.Vehicle;
        // Wheels and tracks stay on the ground while the hull moves on its springs.
        Matrix4x4 undercarriage = vehicle.IsSpecified ? vehicle.Undercarriage(scale) : Matrix4x4.Identity;
        float highest = UnitPresentationCatalog.TryGet(instance.UnitFeature.Unit, out UnitPresentationDefinition? unit) ? unit.HighestGunRadians
            : instance.BuildingFeature.Building == BuildingIds.AirDefencePosition ? MostFlakElevation : 0.55f;
        float clipTime = clip?.LoopTime(pose.ActiveSeconds) ?? 0;
        for (int i = 0; i < parts.Length; i++)
        {
            MechanicalPartBinding binding = parts[i];
            MechanicalMeshPart part = binding.Part;
            Quaternion rotation = Quaternion.Identity;
            Vector3 translation = Vector3.Zero;
            bool rolls = vehicle.IsSpecified && part.Motion is MechanicalMotionKind.Wheel or MechanicalMotionKind.TrackRun or MechanicalMotionKind.TrackWrap;
            if (enabled)
            {
                // In a turn the outer side goes a longer way than the inner one.
                double travel = vehicle.IsSpecified ? pose.TravelMeters - vehicle.Turned * binding.Pivot.X * scale.X : pose.TravelMeters;
                float phase = (float)Math.IEEERemainder(pose.ActiveSeconds * part.Rate, Math.Tau);
                rotation = part.Motion switch
                {
                    MechanicalMotionKind.TurretYaw => Quaternion.CreateFromAxisAngle(Vector3.UnitY,
                        instance.UnitFeature.AimYawRadians + instance.BuildingFeature.AimYawRadians),
                    MechanicalMotionKind.Cannon => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -Math.Clamp(pose.Elevation + (vehicle.IsSpecified ? vehicle.GunCorrection(instance.UnitFeature.AimYawRadians) : 0), -0.15f,
                        highest)),
                    MechanicalMotionKind.InfantryStride => Quaternion.CreateFromAxisAngle(Vector3.UnitX,
                        MathF.Sin((float)Math.IEEERemainder(pose.TravelMeters * part.Rate, Math.Tau)) * part.Travel),
                    MechanicalMotionKind.Wheel => Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)Math.IEEERemainder(travel * part.Rate, Math.Tau)),
                    MechanicalMotionKind.TrackWrap => Quaternion.CreateFromAxisAngle(Vector3.UnitX, LinkShare(travel) * part.Travel),
                    MechanicalMotionKind.Antenna when vehicle.IsSpecified => Bend(vehicle.Antenna * part.Rate),
                    MechanicalMotionKind.Hatch when vehicle.IsSpecified => Quaternion.CreateFromAxisAngle(Vector3.UnitX, vehicle.Hatch * part.Travel),
                    MechanicalMotionKind.Spade when vehicle.IsSpecified => Quaternion.CreateFromAxisAngle(Vector3.UnitX, vehicle.Spade * part.Travel),
                    MechanicalMotionKind.Gate when vehicle.IsSpecified => Quaternion.CreateFromAxisAngle(Vector3.UnitY, vehicle.Spade * part.Travel),
                    MechanicalMotionKind.Rotor when pose.Aircraft.IsSpecified => Quaternion.CreateFromAxisAngle(part.Travel > 0 ? Vector3.UnitX : Vector3.UnitY,
                        (float)Math.IEEERemainder(pose.Aircraft.Turned * part.Rate, Math.Tau)),
                    MechanicalMotionKind.Gear when pose.Aircraft.IsSpecified => Quaternion.CreateFromAxisAngle(Vector3.UnitX, pose.Aircraft.GearIn * part.Rate),
                    MechanicalMotionKind.Fan or MechanicalMotionKind.Radar => Quaternion.CreateFromAxisAngle(Vector3.UnitY, phase),
                    MechanicalMotionKind.Crane => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Sin(phase) * part.Travel),
                    _ => Quaternion.Identity
                };
                translation = part.Motion switch
                {
                    MechanicalMotionKind.Cannon => new Vector3(0, 0, -Recoil(pose) * part.Travel),
                    MechanicalMotionKind.Door => new Vector3(0, pose.Door * part.Travel, 0),
                    MechanicalMotionKind.Wheel when vehicle.IsSpecified => new Vector3(0, vehicle.WheelRise(binding.Pivot.X > 0, binding.Pivot.Z / VehiclePose.LastWheel) / scale.Y, 0),
                    // The rate is the direction of this piece of the track: 0 goes ahead, a quarter turn goes up.
                    MechanicalMotionKind.TrackRun => new Vector3(0, MathF.Sin(part.Rate) / scale.Y, MathF.Cos(part.Rate) / scale.Z) * (LinkShare(travel) * part.Travel),
                    _ => Vector3.Zero
                };
            }
            float size = 1;
            if (enabled && vehicle.IsSpecified && part.Motion == MechanicalMotionKind.Missile)
            {
                float loaded = Math.Clamp(vehicle.Missiles - part.Rate + 1, 0, 1);
                translation = new(0, 0, (loaded - 1) * part.Travel);
                // An empty rail. The smallest size keeps the normals valid.
                size = Math.Clamp(loaded * 12, .001f, 1);
            }
            // The doors close behind the wheels, and an empty rack shows nothing.
            if (enabled && pose.Aircraft.IsSpecified && (part.Motion == MechanicalMotionKind.Gear && pose.Aircraft.GearIn > .96f ||
                part.Motion == MechanicalMotionKind.Store && !AircraftStores.Shows(pose.Aircraft.Now!.Stores, part.Rate))) size = .001f;
            if (enabled && clip is not null)
            {
                if (binding.ClipTranslation is { } ct) { Vector4 v = ct.Evaluate(clipTime); translation = new(v.X, v.Y, v.Z); }
                if (binding.ClipRotation is { } cr) { Vector4 v = cr.Evaluate(clipTime); rotation = new(v.X, v.Y, v.Z, v.W); }
            }
            // A rotor turns at every distance, because its disc comes and goes with its speed and not with its size.
            if (part.Motion is MechanicalMotionKind.Rotor or MechanicalMotionKind.Gear) { }
            else if (weight <= 0) { rotation = Quaternion.Identity; translation = Vector3.Zero; }
            else if (weight < 1) { rotation = Quaternion.Slerp(Quaternion.Identity, rotation, weight); translation *= weight; }
            Matrix4x4 motion = clip is null
                ? Matrix4x4.CreateTranslation(translation) * MechanicalMotionSpace.Rotation(scale, rotation)
                : Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);
            Matrix4x4 local = Matrix4x4.CreateTranslation(-binding.Pivot) * (size == 1 ? motion : Matrix4x4.CreateScale(size) * motion) * Matrix4x4.CreateTranslation(binding.Pivot);
            if (rolls) local *= undercarriage;
            bool root = part.Parent < 0 || rolls;
            transforms[i] = local * (root ? world : transforms[part.Parent]);
            if (!places.IsEmpty) places[i] = local * (root ? place : places[part.Parent]);
        }
    }

    /// <summary>
    /// Share of the pixels that the blades of a rotor cover. They melt into a disc when it gets faster, see RotorDiscs.
    /// The pattern of the share is the one of the detail levels.
    /// </summary>
    internal static float Coverage(MechanicalMotionKind motion, in MechanicalPose pose) =>
        motion == MechanicalMotionKind.Rotor && pose.IsSpecified && pose.Aircraft.IsSpecified ? 1 - AircraftPose.Blur(pose.Aircraft.Rotor) : 1;

    /// <summary>Way of a track since its links were last in the place of their neighbours, as a share of one link.</summary>
    private static float LinkShare(double travel)
    {
        double links = travel / VehiclePose.LinkMeters;
        return (float)(links - Math.Floor(links));
    }

    private static Quaternion Bend(Vector2 antenna) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -antenna.X) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -antenna.Y);

    private static float Recoil(MechanicalPose pose)
    {
        double age = pose.Seconds - pose.LastShotSeconds;
        if (pose.LastShotSeconds < 0 || age < 0 || age >= 0.35) return 0;
        // Fast impulse followed by a smooth, heavier return.
        double t = age < 0.05 ? age / 0.05 : 1 - (age - 0.05) / 0.30;
        return (float)(t * t * (3 - 2 * t));
    }
}
