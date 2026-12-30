using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Draws into the world whom the selection aims at and what its shots did. Every mark has its own shape, so none depends on its colour.
/// </summary>
public static class TargetMarks
{
    private const int RingPieces = 72, RingTicks = 24;

    /// <param name="aimed">The enemy under the pointer.</param>
    /// <param name="unit">The size of a small mark at the place that the camera looks at, in metres.</param>
    /// <param name="spread">How far the corners around that enemy still stand out, see <see cref="TargetLock"/>.</param>
    public static void Draw(DebugDraw draw, RenderWorld world, float alpha, RtsCamera camera, EntityId aimed, float unit, float spread = 1)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(camera);
        if (!draw.Enabled || world.CurrentSnapshot is not { Aim: { } aim } snapshot || !(unit > 0)) return;
        Pen pen = PenFor(draw, camera);
        (Vector3 right, Vector3 up) = (pen.Right, pen.Up);
        if (aimed.IsValid && world.TryGetInterpolatedInstance(aimed, alpha, out RenderInstance target))
        {
            (Vector3 middle, float size) = Frame(target, unit);
            pen.Corners(middle, size * 1.2f * spread, ForgeLineUiPalette.TextPrimary);
        }
        foreach (AimMark mark in aim.Marks)
        {
            if (mark.Lost)
            {
                // An open diamond with gaps, where the enemy was seen last.
                pen.Diamond(mark.Position + up * unit, unit * 1.5f, ForgeLineUiPalette.Unknown);
                continue;
            }
            if (!world.TryGetInterpolatedInstance(mark.Entity, alpha, out RenderInstance enemy)) continue;
            (Vector3 middle, float size) = Frame(enemy, unit);
            // An arrow from below, because the symbol of the enemy is above it, and clear of the corners around it.
            Vector3 tip = middle - up * (size * 1.35f), left = tip - (up + right) * unit * .8f, other = tip - (up - right) * unit * .8f;
            draw.Line(tip, left, ForgeLineUiPalette.Enemy);
            draw.Line(tip, other, ForgeLineUiPalette.Enemy);
            draw.Line(left, other, ForgeLineUiPalette.Enemy);
        }
        DrawHits(draw, camera, aim.Hits, snapshot.Tick, unit);
    }

    internal static void DrawHits(DebugDraw draw, RtsCamera camera, IReadOnlyList<HitMark> hits, SimulationTick tick, float unit)
    {
        Pen pen = PenFor(draw, camera);
        Vector3 up = pen.Up;
        foreach (HitMark hit in hits)
        {
            float age = tick.Value - hit.Tick.Value;
            Vector3 place = hit.Position + up * (unit * (1 + age * .03f));
            switch (hit.Kind)
            {
                case HitMarkKind.Hit: pen.Cross(place, unit * .7f, .4f, ForgeLineUiPalette.TextPrimary); break;
                case HitMarkKind.Bounce: pen.Bounce(place, unit * .8f, ForgeLineUiPalette.Warning); break;
                case HitMarkKind.Miss: pen.Ring(place, unit * .6f, ForgeLineUiPalette.TextSecondary); break;
                case HitMarkKind.Kill:
                    pen.Cross(place, unit * 1.1f, 0, ForgeLineUiPalette.Critical);
                    pen.Ring(place, unit * 1.3f, ForgeLineUiPalette.Critical);
                    break;
            }
        }
    }

    /// <summary>How far the selected weapons reach while the player aims. Short strokes point into the ground that they cover.</summary>
    public static void DrawRanges(DebugDraw draw, ITerrainQuery terrain, PresentationSnapshot? snapshot, float unit)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(terrain);
        if (!draw.Enabled || snapshot?.Aim is not { } aim) return;
        for (int i = 0; i < aim.Ranges.Count; i++)
        {
            AimRange range = aim.Ranges[i];
            Bow(range.MaximumMeters, -1, "Aim.Maximum", ForgeLineUiPalette.Ready);
            Bow(range.MinimumMeters, 1, "Aim.Minimum", ForgeLineUiPalette.Warning);

            void Bow(float radius, int inside, string name, Vector4 color)
            {
                if (!(radius > 0)) return;
                for (int piece = 0; piece < RingPieces; piece++) draw.Line(Point(piece, radius), Point(piece + 1, radius), color);
                for (int piece = 0; piece < RingPieces; piece += RingPieces / RingTicks) draw.Line(Point(piece, radius), Point(piece, MathF.Max(0, radius + inside * unit * 1.5f)), color);
                // One pair of names is enough for a group.
                if (i > 0) return;
                Span<char> number = stackalloc char[16];
                int length = ReadoutFormat.Distance(number, radius, HudText.Language);
                draw.Label(Point(inside < 0 ? 18 : 54, radius) + Vector3.UnitY, $"{HudText.Get(name)} {number[..length]}", color);
            }

            Vector3 Point(int piece, float radius)
            {
                (float sin, float cos) = MathF.SinCos(piece % RingPieces / (float)RingPieces * MathF.Tau);
                float x = range.Position.X + cos * radius, z = range.Position.Z + sin * radius;
                return new(x, (terrain.TrySampleHeight(x, z, out float height) ? height : range.Position.Y) + .4f, z);
            }
        }
    }

    // The marks stand upright towards the camera.
    private static Pen PenFor(DebugDraw draw, RtsCamera camera)
    {
        Vector3 right = camera.GroundRight, up = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(camera.Target - camera.Position), right));
        return new(draw, right, up.Y < 0 ? -up : up);
    }

    private static (Vector3 Middle, float Size) Frame(in RenderInstance instance, float unit)
    {
        Vector3 half = PresentationBounds.ResolveLocalHalfExtents(instance);
        return (instance.Transform.Position, MathF.Max(unit * 1.4f, MathF.Max(half.X, half.Z)));
    }

    private sealed record Pen(DebugDraw Draw, Vector3 Right, Vector3 Up)
    {
        internal void Corners(Vector3 middle, float size, Vector4 color)
        {
            float arm = size * .4f;
            for (int corner = 0; corner < 4; corner++)
            {
                float x = (corner & 1) == 0 ? -1 : 1, y = (corner & 2) == 0 ? -1 : 1;
                Vector3 place = middle + Right * (x * size) + Up * (y * size);
                Draw.Line(place, place - Right * (x * arm), color);
                Draw.Line(place, place - Up * (y * arm), color);
            }
        }

        internal void Diamond(Vector3 middle, float size, Vector4 color)
        {
            for (int side = 0; side < 4; side++)
            {
                Vector3 from = Point(side), to = Point(side + 1);
                Draw.Line(from, Vector3.Lerp(from, to, .35f), color);
                Draw.Line(Vector3.Lerp(from, to, .65f), to, color);
            }
            Vector3 Point(int index) => middle + (index % 4) switch { 0 => Up, 1 => Right, 2 => -Up, _ => -Right } * size;
        }

        /// <summary>A lying cross that leaves its middle free from <paramref name="gap"/> on.</summary>
        internal void Cross(Vector3 middle, float size, float gap, Vector4 color)
        {
            foreach (Vector3 arm in (ReadOnlySpan<Vector3>)[Right + Up, Right - Up, -Right + Up, -Right - Up])
                Draw.Line(middle + arm * size * gap, middle + arm * size, color);
        }

        /// <summary>A stroke that turns back at a plate.</summary>
        internal void Bounce(Vector3 middle, float size, Vector4 color)
        {
            Draw.Line(middle - (Right - Up) * size, middle, color);
            Draw.Line(middle, middle + (Right + Up) * size, color);
            Draw.Line(middle - Right * size, middle + Right * size, color);
        }

        internal void Ring(Vector3 middle, float size, Vector4 color)
        {
            const int pieces = 10;
            for (int i = 0; i < pieces; i++) Draw.Line(Point(i), Point(i + 1), color);
            Vector3 Point(int index)
            {
                (float sin, float cos) = MathF.SinCos(index * MathF.Tau / pieces);
                return middle + (Right * cos + Up * sin) * size;
            }
        }
    }
}
