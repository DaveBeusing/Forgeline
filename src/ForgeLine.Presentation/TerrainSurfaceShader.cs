using System.Globalization;

namespace ForgeLine.Presentation;

internal static class TerrainSurfaceShader
{
    internal static string Constants(TerrainSurfaceDetailSettings settings)
    {
        settings.Validate();
        return (settings.Landscape ? "#define LANDSCAPE 1\n" : "") + string.Create(CultureInfo.InvariantCulture, $"#define TERRAIN_DETAIL {(settings.Enabled ? 1 : 0)}\nstatic const float DetailTile = {settings.MicroTileMeters:R};\nstatic const float DetailColor = {settings.MicroColorStrength:R};\nstatic const float DetailNormal = {settings.MicroNormalStrength:R};\nstatic const float RockSlopeStart = {settings.RockSlopeStart:R};\nstatic const float RockSlopeEnd = {settings.RockSlopeEnd:R};\nstatic const float FurrowMeters = {TerrainFieldRows.FurrowMeters.ToString("R", CultureInfo.InvariantCulture)};\n");
    }
}
