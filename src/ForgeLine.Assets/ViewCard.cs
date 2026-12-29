using System.Numerics;

namespace ForgeLine.Assets;

/// <summary>
/// A flat card that always faces the camera and shows a picture of an object from about the same direction. A sheet holds a
/// block of pictures for every object: from left to right around it, from top to bottom from low to high directions.
/// Shaders/ViewCard.hlsli reads the numbers that this mesh carries.
/// </summary>
public static class ViewCard
{
    /// <summary>Heights of the lowest and the highest direction in degrees above the ground.</summary>
    public const float LowestPitch = 10, HighestPitch = 85;

    /// <summary>Direction from the object to the camera of a picture.</summary>
    public static Vector3 Direction(int yaw, int pitch, int yaws, int pitches)
    {
        double around = 2 * Math.PI * yaw / yaws;
        double height = (LowestPitch + (HighestPitch - LowestPitch) * pitch / (pitches - 1)) * Math.PI / 180;
        return new((float)(Math.Sin(around) * Math.Cos(height)), (float)Math.Sin(height), (float)(Math.Cos(around) * Math.Cos(height)));
    }

    /// <summary>The right and the upper side of a picture from this direction.</summary>
    public static (Vector3 Right, Vector3 Up) Axes(Vector3 direction)
    {
        Vector3 right = Vector3.Normalize(new(direction.Z, 0, -direction.X));
        return (right, Vector3.Cross(direction, right));
    }

    /// <summary>Share of the sheet that a meter of the object covers, or null for any other mesh.</summary>
    public static float? SheetPerMeter(RuntimeMeshData mesh)
    {
        // Only a card has tangents whose last part is neither 1 nor -1.
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Count != 4 || mesh.Indices.Count != 6 || !mesh.Vertices.All(static v => v.TangentW > 1 && MathF.Abs(v.TangentX) == 1 && MathF.Abs(v.TangentY) == 1)) return null;
        RuntimeMeshVertex vertex = mesh.Vertices[0];
        return MathF.Min(vertex.NormalZ, vertex.TangentZ) / (2 * (vertex.TangentW - 1));
    }

    /// <param name="center">Center of the pictures in the space of the object.</param>
    /// <param name="half">Half the side of a picture in meters. The depth of the pictures has the same range.</param>
    /// <param name="corner">Upper left corner of the block in the sheet, from 0 to 1.</param>
    /// <param name="picture">Size of a picture in the sheet, from 0 to 1.</param>
    public static RuntimeMeshData Create(Vector3 center, float half, Vector2 corner, Vector2 picture, int yaws, int pitches, string material)
    {
        if (!(half > 0) || yaws < 1 || pitches < 2 || !(picture.X > 0) || !(picture.Y > 0)) throw new InvalidDataException("A view card needs a size and pictures.");
        var vertices = new RuntimeMeshVertex[4];
        for (int i = 0; i < 4; i++)
        {
            float x = i % 2 * 2 - 1, y = i / 2 * 2 - 1;
            // The attributes of a mesh carry other values here: how the block is divided, the corner and the half side plus one.
            vertices[i] = new(center.X + x * half, center.Y + y * half, center.Z, yaws, pitches, picture.X, corner.X, corner.Y, x, y, picture.Y, half + 1);
        }
        return new(RuntimeMeshAttributes.Normal | RuntimeMeshAttributes.Uv0 | RuntimeMeshAttributes.Tangent, vertices, [0, 1, 2, 2, 1, 3], [material], [new(0, 6, 0)]);
    }
}
