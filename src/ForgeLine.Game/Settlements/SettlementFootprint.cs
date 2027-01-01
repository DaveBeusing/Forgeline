using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The ground below a building as boxes along the axes of the map. Every box is a strip across the turned rectangle, so the boxes hardly
/// reach beyond the walls and a narrow street between two rows stays open.
/// </summary>
internal readonly struct SettlementFootprint
{
    private const double StripMeters = 3, Micro = 1_000_000;
    private readonly double _x, _z, _acrossX, _acrossZ, _halfWidth, _halfDepth, _bottom, _top;

    internal SettlementFootprint(in SettlementObject house)
    {
        SettlementModel model = SettlementCatalog.Models[house.Model];
        double yaw = house.YawCentidegrees * Math.PI / 18000, scale = house.ScalePermille * 1e-6;
        // Rounded, so that every system gets the same boxes.
        (_acrossX, _acrossZ) = (Math.Round(Math.Cos(yaw) * Micro) / Micro, -Math.Round(Math.Sin(yaw) * Micro) / Micro);
        (_x, _z, _halfWidth, _halfDepth) = (house.X / 1000d, house.Z / 1000d, model.Width * scale / 2, model.Depth * scale / 2);
        (_bottom, _top) = (house.Y / 1000d, house.Y / 1000d + model.Height * scale);
    }

    private double ExtentZ => _halfWidth * Math.Abs(_acrossZ) + _halfDepth * Math.Abs(_acrossX);

    /// <summary>The place at a share of half the width and half the depth, from -1 to 1.</summary>
    internal (double X, double Z) At(double across, double ahead) =>
        (_x + _acrossX * _halfWidth * across - _acrossZ * _halfDepth * ahead, _z + _acrossZ * _halfWidth * across + _acrossX * _halfDepth * ahead);

    internal static int CountPieces(in SettlementObject house) => new SettlementFootprint(house).Count;

    private int Count => _acrossX == 0 || _acrossZ == 0 ? 1 : Math.Max(1, (int)Math.Ceiling(ExtentZ * 2 / StripMeters));

    internal AxisAlignedBounds[] Pieces()
    {
        Span<(double X, double Z)> corners = [At(-1, -1), At(1, -1), At(1, 1), At(-1, 1)];
        var pieces = new AxisAlignedBounds[Count];
        double low = _z - ExtentZ, step = ExtentZ * 2 / pieces.Length;
        for (int piece = 0; piece < pieces.Length; piece++)
        {
            double from = low + step * piece, to = from + step, left = double.PositiveInfinity, right = double.NegativeInfinity;
            for (int i = 0; i < 4; i++)
            {
                (double X, double Z) a = corners[i], b = corners[(i + 1) % 4];
                if (a.Z >= from && a.Z <= to) (left, right) = (Math.Min(left, a.X), Math.Max(right, a.X));
                foreach (double z in (ReadOnlySpan<double>)[from, to])
                    if (a.Z < z != b.Z < z)
                    {
                        double x = a.X + (b.X - a.X) * (z - a.Z) / (b.Z - a.Z);
                        (left, right) = (Math.Min(left, x), Math.Max(right, x));
                    }
            }
            pieces[piece] = new(new((float)left, (float)_bottom, (float)from), new((float)right, (float)_top, (float)to));
        }
        return pieces;
    }

    /// <summary>Whether two buildings stand in each other. Walls may touch.</summary>
    internal bool Overlaps(in SettlementFootprint other, double slack)
    {
        double x = other._x - _x, z = other._z - _z;
        return Reach(this, other, _acrossX, _acrossZ) && Reach(this, other, -_acrossZ, _acrossX) &&
            Reach(this, other, other._acrossX, other._acrossZ) && Reach(this, other, -other._acrossZ, other._acrossX);

        bool Reach(in SettlementFootprint a, in SettlementFootprint b, double alongX, double alongZ) =>
            Math.Abs(x * alongX + z * alongZ) < a.Half(alongX, alongZ) + b.Half(alongX, alongZ) - slack;
    }

    /// <summary>The shares of a line at which it enters and leaves the building and a margin around it. The first is not smaller if they never meet.</summary>
    internal (double Enter, double Leave) Cross(double x, double z, double alongX, double alongZ, double margin)
    {
        double enter = 0, leave = 1;
        (x, z) = (x - _x, z - _z);
        Side(x * _acrossX + z * _acrossZ, alongX * _acrossX + alongZ * _acrossZ, _halfWidth + margin);
        Side(z * _acrossX - x * _acrossZ, alongZ * _acrossX - alongX * _acrossZ, _halfDepth + margin);
        return (enter, leave);

        void Side(double start, double step, double half)
        {
            if (Math.Abs(step) < 1e-9)
            {
                if (Math.Abs(start) >= half) leave = 0;
                return;
            }
            double first = (-half - start) / step, second = (half - start) / step;
            (enter, leave) = (Math.Max(enter, Math.Min(first, second)), Math.Min(leave, Math.Max(first, second)));
        }
    }

    internal bool Holds(double x, double z) => Math.Abs((x - _x) * _acrossX + (z - _z) * _acrossZ) <= _halfWidth && Math.Abs((z - _z) * _acrossX - (x - _x) * _acrossZ) <= _halfDepth;
    internal double Radius => Math.Sqrt(_halfWidth * _halfWidth + _halfDepth * _halfDepth);
    internal double SquareMeters => 4 * _halfWidth * _halfDepth;

    private double Half(double alongX, double alongZ) =>
        _halfWidth * Math.Abs(_acrossX * alongX + _acrossZ * alongZ) + _halfDepth * Math.Abs(-_acrossZ * alongX + _acrossX * alongZ);
}
