using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

internal static class RtsMinimapCameraFootprint
{
    // A quadrilateral cut by the four map edges has at most eight corners.
    internal const int MaximumCorners = 8;

    /// <summary>Writes the visible ground area, cut at the map border, and returns its corner count or zero.</summary>
    internal static int Project(RtsCamera camera, HudRect map, in AxisAlignedBounds bounds,
        int width,int height,Span<Vector2> output)
    {
        if (output.Length < MaximumCorners) throw new ArgumentException("Eight camera footprint corners are required.",nameof(output));
        Vector3 size = bounds.Maximum-bounds.Minimum;
        if (map.IsEmpty || width <= 0 || height <= 0 || size.X <= 0 || size.Z <= 0) return 0;
        Span<Vector2> corners = stackalloc Vector2[MaximumCorners], cut = stackalloc Vector2[MaximumCorners];
        for (int corner=0;corner<4;corner++)
        {
            Vector2 screen = new(corner is 1 or 2 ? width : 0,corner is 2 or 3 ? height : 0);
            if (!camera.TryScreenPointToWorldOnHorizontalPlane(screen,camera.GroundHeight,width,height,out var world)) return 0;
            corners[corner] = new((world.X-bounds.Minimum.X)/size.X,(world.Z-bounds.Minimum.Z)/size.Z);
        }
        int count = 4;
        for (int side=0;side<4 && count>0;side++)
        {
            int cutCount = 0;
            for (int i=0;i<count;i++)
            {
                Vector2 a = corners[i], b = corners[(i+1)%count];
                float insideA = Inside(a,side), insideB = Inside(b,side);
                if (insideA >= 0) cut[cutCount++] = a;
                if (insideA >= 0 != insideB >= 0) cut[cutCount++] = Vector2.Lerp(a,b,insideA/(insideA-insideB));
            }
            cut[..cutCount].CopyTo(corners);
            count = cutCount;
        }
        for (int i=0;i<count;i++) output[i] = new(map.X+corners[i].X*map.Width,map.Y+(1-corners[i].Y)*map.Height);
        return count;
    }

    private static float Inside(Vector2 p,int side) => side switch { 0 => p.X, 1 => 1-p.X, 2 => p.Y, _ => 1-p.Y };
}
