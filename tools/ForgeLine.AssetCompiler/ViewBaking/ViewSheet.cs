using System.Text.Json;
using ForgeLine.Assets;

namespace ForgeLine.AssetCompiler;

/// <summary>
/// Describes a sheet with pictures of objects from many directions (*.views.json). Textures and meshes name it as their
/// source: a texture gets one of the channels, a mesh the card of one object.
/// </summary>
internal sealed record ViewSheet
{
    internal const string Extension = ".views.json";
    internal const int MaximumDimension = 8192;

    /// <summary>Side of a picture in pixels.</summary>
    public required int Picture { get; init; }
    /// <summary>Number of directions around an object, and of heights above the ground.</summary>
    public required int Yaws { get; init; }
    public required int Pitches { get; init; }
    /// <summary>Number of objects beside each other.</summary>
    public required int Columns { get; init; }
    /// <summary>Materials of the objects. The first one also gives the normals and the surface.</summary>
    public required IReadOnlyList<string> Materials { get; init; }
    /// <summary>The meshes that are photographed.</summary>
    public required IReadOnlyList<string> Meshes { get; init; }

    internal int Width => Columns * Yaws * Picture;
    internal int Height => (Meshes.Count + Columns - 1) / Columns * Pitches * Picture;

    internal static bool IsSource(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    internal static ViewSheet Read(string path)
    {
        ViewSheet sheet = JsonSerializer.Deserialize<ViewSheet>(File.ReadAllText(path), RuntimeAssetCatalog.CreateJsonOptions())
            ?? throw new InvalidDataException("The view sheet is empty.");
        if (sheet.Materials is not { Count: > 0 } || sheet.Meshes is not { Count: > 0 } || sheet.Meshes.Distinct(StringComparer.Ordinal).Count() != sheet.Meshes.Count)
            throw new InvalidDataException("A view sheet needs materials and different meshes.");
        if (sheet.Picture is < 16 or > 512 || sheet.Picture % 4 != 0 || sheet.Yaws is < 4 or > 32 || sheet.Pitches is < 2 or > 16 || sheet.Columns < 1 ||
            sheet.Width > MaximumDimension || sheet.Height > MaximumDimension)
            throw new InvalidDataException("A view sheet needs pictures of 16 to 512 pixels, 4 to 32 yaws, 2 to 16 pitches and at most 8192 pixels on each side.");
        return sheet;
    }

    /// <summary>Upper left corner of the block of an object in pixels.</summary>
    internal (int X, int Y) CornerOf(int mesh) => (mesh % Columns * Yaws * Picture, mesh / Columns * Pitches * Picture);

    internal int Find(string? mesh)
    {
        for (int i = 0; i < Meshes.Count; i++) if (Meshes[i] == mesh) return i;
        throw new InvalidDataException($"The view sheet has no pictures of '{mesh}'.");
    }
}
