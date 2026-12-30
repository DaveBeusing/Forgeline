using ForgeLine.Assets;

namespace ForgeLine.AssetCompiler;

public enum AssetCompilerDiagnosticSeverity
{
    Information,
    Warning,
    Error,
}

public sealed record AssetCompilerDiagnostic(
    string Code,
    AssetCompilerDiagnosticSeverity Severity,
    string Message,
    string? AssetId = null,
    string? SourcePath = null);

public sealed record AssetCompilationResult(
    bool Success,
    int CompiledCount,
    int SkippedCount,
    IReadOnlyList<AssetCompilerDiagnostic> Diagnostics);

public enum TextureCompressionQuality
{
    Balanced,
    Best,
    /// <summary>For large sheets of soft shapes, where a finer search costs minutes and shows no difference.</summary>
    Fast,
}

public sealed record SourceAssetDefinition
{
    public required string Id { get; init; }

    public required RuntimeAssetType Type { get; init; }

    public required string Source { get; init; }

    public RuntimeTextureUsage TextureUsage { get; init; } =
        RuntimeTextureUsage.BaseColor;

    public RuntimeTextureColorSpace TextureColorSpace { get; init; } =
        RuntimeTextureColorSpace.Srgb;

    public bool TextureGenerateMipmaps { get; init; } =
        true;

    public int? TextureMaxMipLevels { get; init; }

    public int? TextureMaxDimension { get; init; }

    /// <summary>
    /// For tiling textures: evens out brightness and color patches larger than 1/N of the
    /// texture, because such patches reveal the tiling from far away.
    /// </summary>
    public int? TextureEvenPatches { get; init; }

    /// <summary>
    /// For tiling textures: how much of the brightness and color difference to the average
    /// color stays, or how much relief a normal map keeps. Lower values calm a busy pattern.
    /// </summary>
    public float? TextureContrast { get; init; }

    /// <summary>
    /// For assets whose source is a view sheet. A mesh becomes the card of this photographed mesh. A base color texture shows the
    /// objects in this material; without it, the first material of the sheet.
    /// </summary>
    public string? ViewsOf { get; init; }

    public RuntimeTextureFormat TextureFormat { get; init; } = RuntimeTextureFormat.Rgba8Unorm;

    public TextureCompressionQuality TextureCompressionQuality { get; init; } = TextureCompressionQuality.Best;

    public ScatterAssetMetadata? Scatter { get; init; }

    public float Scale { get; init; } = 1f;

    public IReadOnlyList<string> Dependencies { get; init; } = [];

    public IReadOnlyList<string> MaterialReferences { get; init; } = [];

    public IReadOnlyList<string> TextureReferences { get; init; } = [];

    public IReadOnlyList<AssetLodReference> Lods { get; init; } = [];

    public string? CollisionReference { get; init; }

    public bool CollisionRequired { get; init; }

    public string? SkinReference { get; init; }
    public IReadOnlyList<SkinSocketSource> SkinSockets { get; init; } = [];
    public bool SkeletalAnimation { get; init; }
    public string? AnimationClip { get; init; }

    public IReadOnlyList<string> AnimationReferences { get; init; } = [];

    public IReadOnlyList<AssetSocket> Sockets { get; init; } = [];

    public IReadOnlyList<MechanicalMeshPart> MechanicalParts { get; init; } = [];
}

public sealed record MaterialSourceDefinition
{
    public string? BaseColorTexture { get; init; }

    public string? NormalTexture { get; init; }

    public string? OrmTexture { get; init; }

    public string? EmissiveTexture { get; init; }

    public float[] BaseColorFactor { get; init; } = [1f, 1f, 1f, 1f];

    public float MetallicFactor { get; init; } = 1f;

    public float RoughnessFactor { get; init; } = 1f;

    public float EmissiveMultiplier { get; init; } = 1f;

    public float[] UvScale { get; init; } = [1f, 1f];

    public float[] UvOffset { get; init; } = [0f, 0f];

    /// <summary>Leaf clusters: cut out by their alpha, visible from both sides and lit through by the sun.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Foliage { get; init; }

    /// <summary>The textures are a view sheet: cards show them, turned to the camera.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Views { get; init; }

    /// <summary>Opaque cloth that takes the color of the team where the alpha of the base color is low.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool TeamColor { get; init; }

    /// <summary>What each cell of the textures is made of, see <see cref="ForgeLine.Assets.FineSurfaces"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? FineSurfaces { get; init; }

    public IReadOnlyList<string> ReferencedTextureIds =>
        new[] { BaseColorTexture, NormalTexture, OrmTexture, EmissiveTexture }
            .Concat(FineSurfaces is null ? [] : ForgeLine.Assets.FineSurfaces.TexturesOf(ForgeLine.Assets.FineSurfaces.Parse(FineSurfaces)).Select(static id => id.Value))
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(static value => value!)
            .ToArray();
}

internal sealed record MeshImportSummary(
    int VertexCount,
    int IndexCount,
    int SectionCount,
    int MaterialCount,
    bool HasUv0,
    bool HasTangents,
    int GeneratedNormalVertexCount,
    int GeneratedUvVertexCount,
    int GeneratedTangentVertexCount,
    int FallbackSectionCount);

internal sealed record ImportedAssetPayload(
    byte[] Payload,
    AssetBounds? Bounds,
    IReadOnlyList<string> AdditionalDependencies,
    MeshImportSummary? MeshSummary = null);
