using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Presentation.WorldSelection;

[Flags]
internal enum SelectionTraits : uint
{
    None = 0,
    /// <summary>The box turns with the object. Otherwise its sides follow the axes of the world.</summary>
    Turns = 1,
    /// <summary>Shrinks in the overview like all units and can be highlighted.</summary>
    Unit = 2,
    /// <summary>Is left out beyond the distance for plants.</summary>
    Plant = 4,
    /// <summary>Fades with the scenery in the overview.</summary>
    Scenery = 8,
    CastsShadow = 16,
    /// <summary>Its motion counts for the picture.</summary>
    Moves = 32,
    /// <summary>A squad that keeps low. It shows its full detail for longer, because the others only know standing figures.</summary>
    KeepsLow = 64,
    /// <summary>Keeps its place and its look, so its shadow can be kept too.</summary>
    Still = 128
}

/// <summary>What the graphics card has to know about an object to choose it. Its place is in <see cref="WorldTables.ObjectRecord"/>.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SelectionRecord
{
    internal const int Words = 12, Bytes = Words * 4;

    /// <summary>One more than the number of the look. Zero means that the graphics card leaves this object out.</summary>
    internal uint Look;
    internal SelectionTraits Traits;
    /// <summary>Tells an object from another one that had the same place before.</summary>
    internal uint Identity;
    /// <summary>Order in which scenery disappears.</summary>
    internal float Rank;
    /// <summary>Decides the size on the screen.</summary>
    internal float Radius;
    /// <summary>Middle of the box, seen from the object.</summary>
    internal Vector3 Center;
    internal Vector3 HalfSize;
    /// <summary>The player whose unit this is, or zero.</summary>
    internal uint Owner;
}

/// <summary>Everything that objects of the same kind and state have in common: when they show which parts.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct LookRecord
{
    internal const int Words = 16, Bytes = Words * 4, Levels = 3;

    /// <summary>Below these sizes the second and the third level begin. Negative values are distances above which they begin.</summary>
    internal float SecondLevel, ThirdLevel;
    internal uint Deepest;
    internal uint FirstPart0, Parts0, FirstPart1, Parts1, FirstPart2, Parts2;
    /// <summary>The box around the parts of all levels, on the object. Nothing that is drawn lies outside.</summary>
    internal Vector3 Lowest, Highest;
    private readonly uint _unused;

    internal readonly (uint First, uint Count) Level(int level) => level switch
    {
        0 => (FirstPart0, Parts0), 1 => (FirstPart1, Parts1), _ => (FirstPart2, Parts2)
    };

    internal void SetLevel(int level, uint first, uint count)
    {
        if (level == 0) (FirstPart0, Parts0) = (first, count);
        else if (level == 1) (FirstPart1, Parts1) = (first, count);
        else (FirstPart2, Parts2) = (first, count);
    }
}

/// <summary>The range of a mesh that a draw call shows.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GroupRecord(uint IndexCount, uint FirstIndex, GroupTraits Traits);

/// <summary>What the diagnostics tell apart.</summary>
[Flags]
internal enum GroupTraits : uint { None = 0, RuntimeMesh = 1, RuntimeMaterial = 2 }
