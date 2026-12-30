using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum TrenchPiece { End, Straight, Corner, Tee, Cross }

/// <summary>
/// Which neighbours the two halves of a trench are open to. Every half fills one cell of the construction grid.
/// The directions are +Z, +X, -Z and -X of the trench itself, in four bits for the half at -X and four for the one at +X.
/// </summary>
public readonly record struct TrenchJoints(byte Open)
{
    // The same directions for the pieces as they are modelled.
    private static readonly int[] Pieces = [0b0010, 0b1010, 0b0011, 0b1011, 0b1111];

    public bool IsSpecified => Open != 0;

    /// <summary>What to draw for one half, and how to put it into the unit cube of the whole trench.</summary>
    public (TrenchPiece Piece, Matrix4x4 Place) Half(int half)
    {
        int open = Open >> half * 4 & 15;
        for (int piece = 0; piece < Pieces.Length; piece++)
            for (int turns = 0; turns < 4; turns++)
                if (Turned(Pieces[piece], turns) == open)
                    return ((TrenchPiece)piece, Matrix4x4.CreateScale(4, 1, 4) * Matrix4x4.CreateRotationY(turns * MathF.PI / 2) *
                        Matrix4x4.CreateTranslation(half == 0 ? -2 : 2, 0, 0) * Matrix4x4.CreateScale(1 / 8f, 1, 1 / 4f));
        return (TrenchPiece.End, Matrix4x4.Identity);
    }

    public static string MeshAssetId(TrenchPiece piece, int lod)
    {
        string name = piece switch { TrenchPiece.End => "end", TrenchPiece.Straight => "straight", TrenchPiece.Corner => "corner", TrenchPiece.Tee => "tee", _ => "cross" };
        return "building.directorate.trench_" + name + (lod == 0 ? "" : ".lod" + lod);
    }

    // A quarter turn leads from +Z to +X, to -Z and to -X.
    private static int Turned(int open, int turns) => (open << turns | open >> 4 - turns) & 15;
}

/// <summary>Finds the neighbours of the finished trenches in the picture. The footprints stay as they are.</summary>
internal sealed class TrenchNetwork
{
    private const float Cell = ConstructionGrid.CellSizeMeters;
    // The trench in a cell, and whether it runs along X.
    private readonly Dictionary<(int X, int Z), (EntityId Entity, bool AlongX)> _cells = [];

    public void Update(EntityRegistry entities, Func<EntityId, bool> isVisible)
    {
        _cells.Clear();
        foreach (EntityId entity in entities.Query<Fortification, CompletedBuilding>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!Fortification.IsTrench(entities, entity) || !isVisible(entity) || !entities.TryGetComponent(entity, out WorldTransform pose)) continue;
            Vector2 along = Along(pose.Rotation);
            for (int half = 0; half < 2; half++) _cells[CellOf(pose.Position, along, half)] = (entity, MathF.Abs(along.X) > .5f);
        }
    }

    public TrenchJoints Resolve(EntityId entity, in WorldTransform pose)
    {
        Vector2 along = Along(pose.Rotation);
        bool alongX = MathF.Abs(along.X) > .5f;
        // +Z of the trench is a quarter turn before its +X.
        Vector2 ahead = new(-along.Y, along.X);
        int open = 0;
        for (int half = 0; half < 2; half++)
        {
            (int X, int Z) cell = CellOf(pose.Position, along, half);
            ReadOnlySpan<Vector2> ways = [ahead, along, -ahead, -along];
            for (int way = 0; way < 4; way++)
            {
                (int X, int Z) step = ((int)MathF.Round(ways[way].X), (int)MathF.Round(ways[way].Y));
                if (!_cells.TryGetValue((cell.X + step.X, cell.Z + step.Z), out (EntityId Entity, bool AlongX) next)) continue;
                // Two trenches side by side stay apart. A trench opens to another one only where one of them ends.
                bool stepsAlongX = step.X != 0;
                if (next.Entity == entity || stepsAlongX == alongX || stepsAlongX == next.AlongX) open |= 1 << way + half * 4;
            }
        }
        return new((byte)open);
    }

    private static Vector2 Along(Quaternion rotation)
    {
        Vector3 along = Vector3.Transform(Vector3.UnitX, rotation);
        return MathF.Abs(along.X) >= MathF.Abs(along.Z) ? new(MathF.Sign(along.X), 0) : new(0, MathF.Sign(along.Z));
    }

    private static (int X, int Z) CellOf(Vector3 middle, Vector2 along, int half)
    {
        Vector2 place = new Vector2(middle.X, middle.Z) + along * (half == 0 ? -Cell / 2 : Cell / 2);
        return ((int)MathF.Floor(place.X / Cell), (int)MathF.Floor(place.Y / Cell));
    }
}
