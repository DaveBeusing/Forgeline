namespace ForgeLine.Presentation;

/// <summary>The colors of uniforms. All three share their cut, normals and roughness, so they only differ in one texture.</summary>
public enum UnitCamouflage { Temperate, Winter, Desert }

internal static class UnitCamouflageMaterials
{
    /// <summary>Returns the material of a uniform in these colors. Everything that is no uniform keeps its own.</summary>
    internal static string Resolve(string material, UnitCamouflage camouflage) => (material, camouflage) switch
    {
        ("material.directorate.unit.rifle_squad", UnitCamouflage.Winter) => "material.directorate.unit.infantry.winter",
        ("material.directorate.unit.rifle_squad", UnitCamouflage.Desert) => "material.directorate.unit.infantry.desert",
        _ => material
    };
}
