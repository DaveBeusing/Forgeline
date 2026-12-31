using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

/// <summary>A crater or a stain on whatever surface lies around its place. SurfaceMarks.hlsli draws it.</summary>
/// <param name="Reach">No surface further away than this shows any of it.</param>
/// <param name="Size">Radius of its picture.</param>
/// <param name="Look">Shape, water and the distance of two bowls in one whole number.</param>
/// <param name="Turn">Turns the shape, in radians.</param>
/// <param name="Kind">0: crater in the ground. 1: burnt ground. 2: crater in the deck of a building, visible from any distance.</param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsSurfaceMark(Vector3 Position, float Reach, Vector3 Normal, float Size, float Look, float Turn, float Strength, float Kind)
{
    internal const int SizeInBytes = 48;
}

/// <summary>
/// Marks of one frame. Near ones are drawn one by one: they stand in the same clusters as the lights of the frame. The ground
/// also has one texture for each square of the map that holds all of its marks, however many there are.
/// </summary>
public sealed class GraphicsSurfaceMarks
{
    public const int MaximumMarks = 1024;
    /// <summary>Squares along one side of the part of the map that can have textures.</summary>
    public const int GroundSide = 64;
    internal const int HeaderBytes = 32;
    internal const int ByteCount = HeaderBytes + GroundSide * GroundSide * 4 + MaximumMarks * GraphicsSurfaceMark.SizeInBytes;

    private readonly GraphicsSurfaceMark[] _marks = new GraphicsSurfaceMark[MaximumMarks];
    private readonly uint[] _ground = new uint[GroundSide * GroundSide];
    private int _squares;

    public int Count { get; private set; }
    public ReadOnlySpan<GraphicsSurfaceMark> Marks => _marks.AsSpan(0, Count);
    /// <summary>Up to this distance the marks themselves are drawn, and beyond it only the textures of the ground.</summary>
    public float SharpMeters { get; set; }
    /// <summary>How much of a crater is bare soil instead of what lies on the ground.</summary>
    public float SoilShare { get; set; } = .5f;
    public float SquareMeters { get; private set; } = 1;
    /// <summary>The first square, counted from the origin of the world.</summary>
    public (int X, int Z) Origin { get; private set; }

    internal bool Any => Count > 0 || _squares > 0;

    public void Clear()
    {
        Count = 0;
        if (_squares > 0) Array.Clear(_ground);
        _squares = 0;
    }

    public void Add(in GraphicsSurfaceMark mark)
    {
        if (Count == _marks.Length) throw new InvalidOperationException("The limit of surface marks is reached.");
        if (!float.IsFinite(mark.Position.LengthSquared()) || !(mark.Reach > 0) || !float.IsFinite(mark.Reach) || !(mark.Size > 0) || !float.IsFinite(mark.Size) ||
            !(MathF.Abs(mark.Normal.LengthSquared() - 1) < .01f) || !float.IsFinite(mark.Look + mark.Turn + mark.Kind) || !(mark.Strength is >= 0 and <= 1))
            throw new ArgumentException("A surface mark needs a finite place, a direction and a positive size.", nameof(mark));
        _marks[Count++] = mark;
    }

    public void BeginGround(int originX, int originZ, float squareMeters)
    {
        if (!(squareMeters > 0) || !float.IsFinite(squareMeters)) throw new ArgumentOutOfRangeException(nameof(squareMeters));
        Array.Clear(_ground);
        _squares = 0;
        Origin = (originX, originZ);
        SquareMeters = squareMeters;
    }

    /// <summary>Gives a square of the map its texture. Squares outside of the part that has textures are left out.</summary>
    public bool SetGround(int x, int z, IGraphicsTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        (x, z) = (x - Origin.X, z - Origin.Z);
        if (x is < 0 or >= GroundSide || z is < 0 or >= GroundSide) return false;
        _ground[z * GroundSide + x] = (uint)texture.TableIndex + 1;
        _squares++;
        return true;
    }

    internal PictureClusters Clusters(in Matrix4x4 view) => new(view, MemoryMarshal.Cast<GraphicsSurfaceMark, float>(Marks), GraphicsSurfaceMark.SizeInBytes / 4);

    internal void Write(Span<byte> destination, in PictureClusters clusters)
    {
        Span<float> header = stackalloc float[HeaderBytes / 4];
        (header[0], header[1], header[2], header[3]) = (clusters.Scale, 1 / clusters.Nearest, Count, SharpMeters);
        (header[4], header[5], header[6], header[7]) = (Origin.X, Origin.Z, SoilShare, SquareMeters);
        MemoryMarshal.AsBytes(header).CopyTo(destination);
        MemoryMarshal.AsBytes<uint>(_ground).CopyTo(destination[HeaderBytes..]);
        MemoryMarshal.AsBytes(Marks).CopyTo(destination[(HeaderBytes + _ground.Length * 4)..]);
    }
}
