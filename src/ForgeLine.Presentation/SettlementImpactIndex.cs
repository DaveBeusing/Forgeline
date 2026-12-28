using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Immutable multilevel material buckets; a visible impact does not scan all settlement objects.</summary>
internal sealed class SettlementImpactIndex
{
    private const float InitialCellMeters = 64;
    private readonly SettlementPlan _plan;
    private readonly Dictionary<(int Level, int X, int Z), int[]> _cells;
    private readonly int _maximumLevel;

    internal SettlementImpactIndex(SettlementPlan plan)
    {
        _plan = plan;
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < plan.Objects.Count; i++)
        {
            SettlementObject item = plan.Objects[i];
            SettlementModel model = SettlementCatalog.Models[item.Model];
            if (model.Role == SettlementRole.Crop) continue;
            float reach = (model.Width + model.Depth) * .0005f * item.ScalePermille * .001f;
            int level = 0;
            float cell = InitialCellMeters;
            int x0, x1, z0, z1;
            while (true)
            {
                x0 = Cell(item.X * .001f - reach, cell); x1 = Cell(item.X * .001f + reach, cell);
                z0 = Cell(item.Z * .001f - reach, cell); z1 = Cell(item.Z * .001f + reach, cell);
                if (x1 - x0 < 4 && z1 - z0 < 4) break;
                cell *= 2; level++;
            }
            _maximumLevel = Math.Max(_maximumLevel, level);
            for (int z = z0; z <= z1; z++)
            for (int x = x0; x <= x1; x++)
            {
                if (!cells.TryGetValue((level, x, z), out var bucket)) cells.Add((level, x, z), bucket = []);
                bucket.Add(i);
            }
        }
        _cells = cells.ToDictionary(x => x.Key, x => x.Value.ToArray());
    }

    internal ImpactSurface? At(Vector3 position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return null;
        ImpactSurface? result = null;
        float smallest = float.PositiveInfinity;
        int first = int.MaxValue;
        float cell = InitialCellMeters;
        for (int level = 0; level <= _maximumLevel; level++, cell *= 2)
        {
            if (!_cells.TryGetValue((level, Cell(position.X, cell), Cell(position.Z, cell)), out var local)) continue;
            foreach (int i in local.AsSpan())
            {
                SettlementObject item = _plan.Objects[i];
                SettlementModel model = SettlementCatalog.Models[item.Model];
                float scale = item.ScalePermille * .001f;
                float halfX = model.Width * .0005f * scale, halfZ = model.Depth * .0005f * scale;
                float area = halfX * halfZ;
                if (area > smallest || area == smallest && i >= first) continue;
                Vector3 offset = position - new Vector3(item.X, item.Y, item.Z) * .001f;
                if (MathF.Abs(offset.X) > halfX + halfZ || MathF.Abs(offset.Z) > halfX + halfZ || offset.Y < -.25f || offset.Y > model.Height * .001f * scale + .25f) continue;
                (float sin, float cos) = MathF.SinCos(item.YawCentidegrees * (MathF.PI / 18000));
                if (MathF.Abs(offset.X * cos - offset.Z * sin) > halfX || MathF.Abs(offset.X * sin + offset.Z * cos) > halfZ) continue;
                smallest = area;
                first = i;
                result = ImpactSurfaces.FromSettlementModel(model);
            }
        }
        return result;
    }

    private static int Cell(float value, float size) => (int)MathF.Floor(value / size);
}
