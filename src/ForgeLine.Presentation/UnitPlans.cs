using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>
/// Drawings from above of every vehicle and building. build/Author-UnitPlans.py makes them from the game models. Infantry
/// has none, because its soldiers are shown instead.
/// </summary>
internal static class UnitPlans
{
    /// <summary>The field of a drawing is this much longer than the longest side of the model. The script has the same values.</summary>
    internal const float UnitField = 1.6f, BuildingField = 1.15f;
    private static readonly Dictionary<UnitId, Plan> Units = CreateUnits();
    private static readonly Dictionary<BuildingId, string> Buildings = BuildingPresentationCatalog.All.ToDictionary(static building => building.Building, static building => Name(building.MeshAssetId));

    /// <param name="Pivot">Where the turret turns, as a share of the field to the right and down from its middle.</param>
    internal readonly record struct Plan(string Hull, string? Turret, Vector2 Pivot);

    internal static IEnumerable<string> RequiredSprites => Units.Values.SelectMany(static plan => new[] { plan.Hull, plan.Turret }).OfType<string>().Concat(Buildings.Values);

    internal static bool TryGet(UnitId unit, out Plan plan) => Units.TryGetValue(unit, out plan);
    internal static bool TryGet(BuildingId building, out string plan) => Buildings.TryGetValue(building, out plan!);

    private static Dictionary<UnitId, Plan> CreateUnits()
    {
        var definitions = DirectorateContent.CreateUnitCatalog();
        var result = new Dictionary<UnitId, Plan>();
        foreach (UnitPresentationDefinition unit in UnitPresentationCatalog.All)
        {
            if (UnitRoles.IsInfantry(unit.Unit) || !definitions.TryGet(unit.Unit, out UnitDefinition? definition)) continue;
            Vector3 size = definition.VisualScale;
            float field = UnitField * MathF.Max(size.X, size.Z);
            // The front (+Z) is at the top, so +X is on the left.
            result[unit.Unit] = new(Name(unit.MeshAssetId), unit.TurretMeshAssetId is { } turret ? Name(turret) : null,
                new(-unit.TurretPivot.X * size.X / field, -unit.TurretPivot.Z * size.Z / field));
        }
        return result;
    }

    private static string Name(string mesh) => "ui.plan.directorate." + mesh.Replace(".directorate.", ".", StringComparison.Ordinal);
}
