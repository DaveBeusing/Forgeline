using ForgeLine.AssetCompiler;
using ForgeLine.Assets;
using Xunit;

[assembly: AssemblyFixture(typeof(ForgeLine.Assets.Tests.ProductionAssetFixture))]

namespace ForgeLine.Assets.Tests;

/// <summary>Compile immutable repository art once, then isolate each test's runtime files.</summary>
public sealed class ProductionAssetFixture : IDisposable
{
    private static readonly Lazy<(string Root, AssetCompilationResult Result, IReadOnlyList<ProductionSourceAsset> Sources)> Fixture = new(Build);

    public void Dispose()
    {
        if (Fixture.IsValueCreated && Directory.Exists(Fixture.Value.Root))
            Directory.Delete(Fixture.Value.Root, recursive: true);
    }

    public static AssetCompilationResult CompileTo(string runtimeRoot)
    {
        var fixture = Fixture.Value;
        if (!fixture.Result.Success) return fixture.Result;
        CopyFiles(fixture.Root, runtimeRoot);
        return fixture.Result;
    }

    private static void CopyFiles(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string destination = Path.Combine(to, Path.GetRelativePath(from, source));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
        }
    }

    public static void AssertCatalog(RuntimeAssetCatalog catalog, AssetCompilationResult result) =>
        ProductionAssetCatalogContract.AssertMatches(Fixture.Value.Sources, catalog.Manifest, result);

    private static (string Root, AssetCompilationResult Result, IReadOnlyList<ProductionSourceAsset> Sources) Build()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "ForgeLine.sln")))
            repository = repository.Parent;
        if (repository is null) throw new InvalidOperationException("Cannot locate production source assets.");
        string root = Path.Combine(Path.GetTempPath(), "forgeline-production-fixture-" + Guid.NewGuid().ToString("N"));
        string sourceRoot = Path.Combine(repository.FullName, "assets", "source");
        IReadOnlyList<ProductionSourceAsset> sources = ProductionAssetCatalogContract.ReadSources(sourceRoot);
        // CI passes the catalog that the same run has just compiled. The compiler checks every record against its
        // source and payload hash and rebuilds what differs. Without a seed, everything is compiled here.
        string? seed = Environment.GetEnvironmentVariable("FORGELINE_PRODUCTION_ASSET_SEED");
        if (!string.IsNullOrWhiteSpace(seed)) CopyFiles(Path.GetFullPath(seed, repository.FullName), root);
        var result = AssetPipelineCompiler.Compile(sourceRoot, root, clean: string.IsNullOrWhiteSpace(seed));
        return (root, result, sources);
    }
}
