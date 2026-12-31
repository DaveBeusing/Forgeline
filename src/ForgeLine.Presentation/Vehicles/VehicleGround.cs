using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Presentation.Squads;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation.Vehicles;

/// <summary>Heights in metres at five places along one side of a vehicle, from the back to the front.</summary>
[InlineArray(Count)]
internal struct WheelHeights : IEquatable<WheelHeights>
{
    internal const int Count = 5;
    private float _first;

    /// <summary>The height at a place between the back (-1) and the front (1).</summary>
    internal readonly float At(float along)
    {
        float place = (Math.Clamp(along, -1, 1) + 1) * .5f * (Count - 1);
        int low = Math.Min((int)place, Count - 2);
        return this[low] + (this[low + 1] - this[low]) * (place - low);
    }

    internal static WheelHeights Mix(in WheelHeights a, in WheelHeights b, float share)
    {
        WheelHeights mixed = default;
        for (int i = 0; i < Count; i++) mixed[i] = a[i] + (b[i] - a[i]) * share;
        return mixed;
    }

    public readonly bool Equals(WheelHeights other) { for (int i = 0; i < Count; i++) if (this[i] != other[i]) return false; return true; }
    public readonly override bool Equals(object? obj) => obj is WheelHeights other && Equals(other);
    public readonly override int GetHashCode() => HashCode.Combine(this[0], this[1], this[2], this[3], this[4]);
}

/// <summary>The ground below a vehicle: the flat board that touches it best, and what every wheel finds above or below that board.</summary>
/// <param name="Pitch">Radians by which the bow points down.</param>
/// <param name="Roll">Radians by which the left side points up.</param>
/// <param name="Rise">Metres that the board is higher than the ground in the middle.</param>
internal readonly record struct GroundBoard(float Pitch, float Roll, float Rise, WheelHeights Left, WheelHeights Right);

/// <summary>What a vehicle needs besides its place to hang on its springs. Without <paramref name="Ground"/> it stays level.</summary>
internal readonly record struct VehicleInput(VehicleGround? Ground, VehicleTraits Traits, Vector3 Size, float AimYaw, bool Wreck, bool Deployed, bool Alert, float Missiles = 0);

/// <summary>
/// Reads the ground for vehicles. The simulation only knows the height of the terrain. Craters and small bumps exist in
/// the picture alone, so nothing here may reach it.
/// </summary>
internal sealed class VehicleGround(ITerrainQuery? terrain, GroundMarkField? marks, SquadSurroundings? surroundings)
{
    private const float BridgeStep = .3f, Steepest = .9f, MostTilt = .6f;
    private const float RoughMeters = .035f, RoughOnRoad = .2f, RoughLength = 1.9f;
    // Shares of the radius. The ground in the picture is flat, so a wheel must not go down as far as the bowl looks.
    private const float CraterDepth = .16f, DeepestWheel = -.024f;
    private const int MostCraters = 8;

    /// <param name="middle">The ground below the middle of the vehicle.</param>
    /// <param name="half">Half the distance between the sides (X) and between the first and the last wheel (Y).</param>
    /// <param name="play">Metres that a wheel can leave the board.</param>
    internal GroundBoard Below(Vector3 middle, float yaw, Vector2 half, float play)
    {
        // A bridge is level, whatever the ground below it does.
        if (terrain is null || !terrain.TrySampleHeight(middle.X, middle.Z, out float ground) || MathF.Abs(ground - middle.Y) > BridgeStep) return default;
        (float sine, float cosine) = MathF.SinCos(yaw);
        Span<GroundMark> near = stackalloc GroundMark[MostCraters];
        int craters = marks?.FindCraters(new(middle.X, middle.Z), half.Length(), near) ?? 0;
        float rough = RoughMeters * (surroundings?.TryFindRoad(new(middle.X, middle.Z), out _) == true ? RoughOnRoad : 1);
        WheelHeights left = default, right = default;
        float sum = 0, slope = 0, squares = 0, tilt = 0;
        for (int i = 0; i < WheelHeights.Count; i++)
        {
            float along = (i * 2f / (WheelHeights.Count - 1) - 1) * half.Y;
            left[i] = Height(half.X, along, near[..craters]);
            right[i] = Height(-half.X, along, near[..craters]);
            sum += left[i] + right[i]; tilt += left[i] - right[i];
            slope += along * (left[i] + right[i]); squares += along * along * 2;
        }
        float rise = sum / (WheelHeights.Count * 2), ahead = slope / squares, across = tilt / (WheelHeights.Count * 2 * half.X);
        for (int i = 0; i < WheelHeights.Count; i++)
        {
            float board = rise + ahead * (i * 2f / (WheelHeights.Count - 1) - 1) * half.Y;
            left[i] = Math.Clamp(left[i] - board - across * half.X, -play, play);
            right[i] = Math.Clamp(right[i] - board + across * half.X, -play, play);
        }
        return new(-Math.Clamp(MathF.Atan(ahead), -MostTilt, MostTilt), Math.Clamp(MathF.Atan(across), -MostTilt, MostTilt), rise, left, right);

        float Height(float side, float along, ReadOnlySpan<GroundMark> craters)
        {
            float x = middle.X + side * cosine + along * sine, z = middle.Z - side * sine + along * cosine;
            if (!terrain!.TrySampleHeight(x, z, out float height)) return 0;
            height -= ground;
            // Next to a bridge the ground falls away below the road.
            if (MathF.Abs(height) > BridgeStep + Steepest * MathF.Sqrt(side * side + along * along)) return 0;
            foreach (ref readonly GroundMark crater in craters)
                height += CraterHeight(Vector2.Distance(new(x, z), new(crater.Position.X, crater.Position.Z)) / crater.RadiusMeters) * crater.RadiusMeters * crater.Strength;
            return height + rough * Bumps(x / RoughLength, z / RoughLength);
        }
    }

    /// <summary>Height of a crater as a share of its radius: a wall around a shallow bowl. The picture paints the same shape on flat ground.</summary>
    internal static float CraterHeight(float share)
    {
        if (share >= 1) return 0;
        float wall = (share - .66f) / .13f, bowl = Math.Clamp((share - .05f) / .57f, 0, 1);
        return MathF.Max(DeepestWheel, CraterDepth * (.3f * MathF.Exp(-wall * wall) - .5f * (1 - bowl * bowl * (3 - 2 * bowl))));
    }

    /// <summary>Small bumps between -1 and 1 that belong to the place, so that every drive over it feels the same ones.</summary>
    private static float Bumps(float x, float z)
    {
        float column = MathF.Floor(x), row = MathF.Floor(z);
        float u = x - column, v = z - row;
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        int i = (int)column, k = (int)row;
        float low = Noise(i, k) + (Noise(i + 1, k) - Noise(i, k)) * u, high = Noise(i, k + 1) + (Noise(i + 1, k + 1) - Noise(i, k + 1)) * u;
        return low + (high - low) * v;
    }

    private static float Noise(int x, int z)
    {
        uint value = unchecked((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u);
        value = unchecked((value ^ value >> 15) * 0xC2B2AE3Du);
        return (value >> 16) / 32767.5f - 1;
    }
}
