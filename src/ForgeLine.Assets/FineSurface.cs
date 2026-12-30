namespace ForgeLine.Assets;

/// <summary>What a place of an object is made of. It decides which fine texture covers it from near.</summary>
public enum FineSurface : byte { None, Paint, Metal, Concrete, Brick, Wood, Fabric, Rubber }

/// <summary>The material names the surface of every cell of its texture, one letter each and one text for each row.</summary>
public static class FineSurfaces
{
    /// <summary>Cells along a side of a texture.</summary>
    public const int Largest = 16;
    private const string Letters = "-pmcbwfr";

    public static IReadOnlyList<AssetId> Textures { get; } =
        [.. Enum.GetValues<FineSurface>().Skip(1).Select(static surface => TextureOf(surface))];

    public static AssetId TextureOf(FineSurface surface) => surface == FineSurface.None || !Enum.IsDefined(surface)
        ? throw new ArgumentOutOfRangeException(nameof(surface))
        : AssetId.Parse("texture.world.surface." + surface.ToString().ToLowerInvariant());

    /// <summary>The surfaces row by row. The number of cells along a side is a power of two up to <see cref="Largest"/>.</summary>
    public static FineSurface[] Parse(IReadOnlyList<string> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count is < 1 or > Largest || !int.IsPow2(rows.Count) || rows.Any(row => row?.Length != rows.Count))
            throw new InvalidDataException($"Fine surfaces need as many letters in each row as there are rows: 1, 2, 4, 8 or {Largest}.");
        var surfaces = new FineSurface[rows.Count * rows.Count];
        for (int i = 0; i < surfaces.Length; i++)
        {
            char letter = rows[i / rows.Count][i % rows.Count];
            int found = Letters.IndexOf(letter, StringComparison.Ordinal);
            surfaces[i] = found >= 0 ? (FineSurface)found : throw new InvalidDataException($"'{letter}' is no fine surface. Known are {Letters}.");
        }
        return surfaces;
    }

    /// <summary>The fine textures that the cells need. Paint also needs metal, which shows where it is gone.</summary>
    public static IEnumerable<AssetId> TexturesOf(IReadOnlyList<FineSurface> surfaces)
    {
        ArgumentNullException.ThrowIfNull(surfaces);
        var used = surfaces.Where(static surface => surface != FineSurface.None).ToHashSet();
        if (used.Count > 0) used.Add(FineSurface.Metal);
        return used.Order().Select(TextureOf);
    }
}
