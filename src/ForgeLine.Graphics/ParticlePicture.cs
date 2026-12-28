namespace ForgeLine.Graphics;

/// <summary>
/// The kind of a particle that plays frames of the picture sheet. The shader reads the same bits in <c>Particle.hlsli</c>.
/// </summary>
public readonly record struct ParticlePicture(int FirstFrame, int FrameCount, bool LiesOnGround = false, bool StandsOnGround = false)
{
    /// <summary>Kinds from here on play the sheet; lower ones are drawn by formula.</summary>
    public const int SheetKind = 16;
    /// <summary>Frames in a row and rows in the sheet.</summary>
    public const int SheetColumns = 16;
    /// <summary>Added to the angle of a mirrored picture.</summary>
    public const float Mirrored = 16;

    public float Kind => SheetKind + (FirstFrame | FrameCount << 8 | (LiesOnGround ? 1 << 14 : 0) | (StandsOnGround ? 1 << 15 : 0));

    public static bool TryRead(float kind, out ParticlePicture picture)
    {
        picture = default;
        if (kind < SheetKind || kind >= SheetKind + (1 << 16) || kind != MathF.Floor(kind)) return false;
        int value = (int)kind - SheetKind;
        picture = new(value & 255, value >> 8 & 63, (value >> 14 & 1) != 0, (value >> 15 & 1) != 0);
        return picture.FrameCount > 1 && picture.FirstFrame + picture.FrameCount <= SheetColumns * SheetColumns;
    }
}
