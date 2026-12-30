using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Presentation.WorldTables;

/// <summary>
/// An object of the world as the graphics card keeps it. The first and the second half take turns in holding the newer
/// tick, so a moved object sends only one half. The word between the halves tells which one is newer.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ObjectRecord
{
    internal const int Words = 24, Bytes = Words * 4, HalfWords = 8, SecondHalfOffset = 7 * 4;

    internal Vector3 FirstPosition;
    internal Quaternion FirstRotation;
    internal uint NewerIsSecond;
    internal Vector3 SecondPosition;
    internal Quaternion SecondRotation;
    internal Vector3 FirstScale, SecondScale;
    /// <summary>Share of both parts of the wind, and the size that decides when a plant is large enough to sway.</summary>
    internal Vector3 Sway;

    internal readonly RenderTransform Newer => NewerIsSecond != 0 ? Second : First;
    internal readonly RenderTransform Older => NewerIsSecond != 0 ? First : Second;
    private readonly RenderTransform First => new(FirstPosition, FirstRotation, FirstScale);
    private readonly RenderTransform Second => new(SecondPosition, SecondRotation, SecondScale);

    internal static ObjectRecord Create(in RenderTransform older, in RenderTransform newer, Vector3 sway) => new()
    {
        FirstPosition = older.Position, FirstRotation = older.Rotation, FirstScale = older.Scale,
        SecondPosition = newer.Position, SecondRotation = newer.Rotation, SecondScale = newer.Scale,
        NewerIsSecond = 1, Sway = sway
    };

    /// <summary>Writes the next tick over the older half.</summary>
    internal void Turn(in RenderTransform next)
    {
        if (NewerIsSecond != 0) { FirstPosition = next.Position; FirstRotation = next.Rotation; FirstScale = next.Scale; NewerIsSecond = 0; }
        else { SecondPosition = next.Position; SecondRotation = next.Rotation; SecondScale = next.Scale; NewerIsSecond = 1; }
    }
}

/// <summary>A drawn piece of an object: where it sits on the object, and its look.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct PartRecord
{
    internal const int Words = 20, Bytes = Words * 4, PlaceWords = 12;
    /// <summary>The place is one in the world and not on an object.</summary>
    internal const uint NoObject = uint.MaxValue;

    internal Vector3 X, Y, Z, Origin;
    internal Vector4 Color;
    internal int Material;
    internal float UnitLight;
    internal uint Object;
    /// <summary>Whose colors it wears: 0 nobody's, 1 those of the player, 2 those of the enemy. Damage and place above the ground
    /// follow in higher steps, see SimpleInstanceRenderer.PackedFoot.</summary>
    internal float Team;

    internal static PartRecord Create(in Matrix4x4 place, Vector4 color, int material, float unitLight, float team, bool onObject) => new()
    {
        X = new(place.M11, place.M12, place.M13), Y = new(place.M21, place.M22, place.M23),
        Z = new(place.M31, place.M32, place.M33), Origin = new(place.M41, place.M42, place.M43),
        Color = color, Material = material, UnitLight = unitLight, Team = team, Object = onObject ? 0 : NoObject
    };

    private static ReadOnlySpan<byte> BytesOf(in PartRecord record) => MemoryMarshal.AsBytes(new ReadOnlySpan<PartRecord>(in record));

    internal readonly bool SamePlace(in PartRecord other) =>
        BytesOf(this)[..(PlaceWords * 4)].SequenceEqual(BytesOf(other)[..(PlaceWords * 4)]);
    internal readonly bool SameLook(in PartRecord other) =>
        BytesOf(this)[(PlaceWords * 4)..].SequenceEqual(BytesOf(other)[(PlaceWords * 4)..]);
}
