using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Presentation;

/// <summary>One plant or object of the scenery, as the graphics card reads it.</summary>
/// <param name="Turn">Cosine and sine of the turn around the vertical, 16 bits each.</param>
/// <param name="SizeAndLook">The size in thousandths, then the number of the look plus one. Zero marks an empty place.</param>
/// <param name="RankTintMarks">Rank in 16 bits (original plan index plus one for marked buildings), tint in eight and the <see cref="SceneryMarks"/>.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SceneryItem(Vector3 Position, uint Turn, uint SizeAndLook, uint RankTintMarks)
{
    internal const int SizeInBytes = 24;

    internal static uint PackTurn(float radians)
    {
        (float sine, float cosine) = MathF.SinCos(radians);
        return Pack(cosine) | Pack(sine) << 16;
        static uint Pack(float value) => (ushort)(short)MathF.Round(value * short.MaxValue);
    }
}

[Flags]
internal enum SceneryMarks : uint { None = 0, Landmark = 1, SettlementBuilding = 4 }

/// <summary>The box around 64 items that follow each other.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SceneryCluster(Vector3 Lowest, uint Count, Vector3 Highest, uint Unused)
{
    internal const int SizeInBytes = 32, Items = 64;
}

[Flags]
internal enum SceneryTraits : uint
{
    None = 0,
    /// <summary>Thins out with the density of the quality profile and grows a little where few are left.</summary>
    Plant = 1,
    /// <summary>Levels change by coverage. Without it they switch.</summary>
    Forest = 2,
    /// <summary>The limits of the levels grow with the size of the item.</summary>
    LimitsBySize = 4,
    /// <summary>The low ground of a field, which rises where the ground cover ends.</summary>
    Crop = 8,
    /// <summary>The last level is a card, whose pictures do not follow the wind.</summary>
    CardsAtTheEnd = 16,
    /// <summary>A piece of a field. No moss grows on it.</summary>
    Field = 32
}

/// <summary>What all items of one kind share.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct SceneryLook
{
    internal const int SizeInBytes = 192, Levels = 4;
    /// <summary>Size of an item with a scale of one, and the radius that decides about its detail.</summary>
    internal Vector3 Size;
    internal float Radius;
    /// <summary>Sizes on the screen below which the next levels are used.</summary>
    internal Vector3 Limits;
    internal SceneryTraits Traits;
    internal Vector3 Color;
    internal float Sway;
    internal uint Deepest, ShadowLevel;
    internal float Pivot;
    internal uint Unused;
    internal SceneryLevel Level0, Level1, Level2, Level3;

    internal readonly SceneryLevel this[int level] => level switch { 0 => Level0, 1 => Level1, 2 => Level2, _ => Level3 };
    internal void Set(int level, in SceneryLevel value)
    {
        switch (level) { case 0: Level0 = value; break; case 1: Level1 = value; break; case 2: Level2 = value; break; default: Level3 = value; break; }
    }
}

/// <summary>The draw call and the material of a level, and how its mesh is brought to a size of one meter.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SceneryLevel(uint Group, uint Material, Vector3 Offset, Vector3 Scale);

/// <summary>The mesh of a draw call: indices, first index and first vertex.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SceneryGroup(uint IndexCount, uint FirstIndex, uint BaseVertex) { internal const int SizeInBytes = 12; }
