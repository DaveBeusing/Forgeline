using System.Text.RegularExpressions;
using ForgeLine.Graphics;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class PipelineCatalogTests
{
    private static readonly Lazy<IReadOnlyList<GraphicsPipelineDescription>[]> All = new(() =>
        [.. PipelineCatalog.DescribeAll().Select(static describe => describe())]);

    [Fact]
    public void ProceduralAndSheetParticleVariantsAreBothInTheOfflineCatalog()
    {
        var recorder = new GraphicsPipelineRecorder(new(true, 1, false), GraphicsAtmosphereSettings.Default, default, default);
        using var procedural = GpuParticleRenderer.CreatePipeline(recorder);
        using var sheet = GpuParticleRenderer.CreatePipeline(recorder, hasSheet: true);
        Assert.Equal(0, procedural.Description.PixelTextureCount);
        Assert.Equal(3, sheet.Description.PixelTextureCount);
        Assert.True(procedural.Description.SceneDepthReceiver && sheet.Description.SceneDepthReceiver);
        Assert.Equal(33, procedural.Description.VertexRootConstantCount + procedural.Description.PixelTextureCount + 1);
        Assert.Equal(36, sheet.Description.VertexRootConstantCount + sheet.Description.PixelTextureCount + 1);
        string plainHash = Hash(procedural.Description.PixelShader), sheetHash = Hash(sheet.Description.PixelShader);
        Assert.NotEqual(plainHash, sheetHash);
        var known = All.Value.SelectMany(static pipelines => pipelines).Select(pipeline => Hash(pipeline.PixelShader)).ToHashSet();
        Assert.Contains(plainHash, known);
        Assert.Contains(sheetHash, known);

        static string Hash(GraphicsShaderBytecode shader) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(shader.Data.Span));
    }

    [Fact]
    public void EveryShaderFileBelongsToAPipelineOfTheCatalog()
    {
        string[] used = [.. All.Value.SelectMany(static pipelines => pipelines)
            .SelectMany(static pipeline => new[] { pipeline.VertexShader.SourceName, pipeline.PixelShader.SourceName }).Distinct(),
            .. PipelineCatalog.DescribeCompute().Select(static pipeline => pipeline.Shader.SourceName)];
        string source = string.Concat(SourceFiles().Select(File.ReadAllText));
        foreach (System.Reflection.Assembly assembly in (System.Reflection.Assembly[])[typeof(PipelineCatalog).Assembly, typeof(GraphicsShaders).Assembly])
        foreach (string file in assembly.GetManifestResourceNames().Where(static name => name.StartsWith("Shaders/", StringComparison.Ordinal) && name.EndsWith(".hlsl", StringComparison.Ordinal))
            .Select(static name => name["Shaders/".Length..]))
        {
            // Material spheres are only for inspection.
            if (file.StartsWith("MaterialReference", StringComparison.Ordinal) || file.StartsWith("SceneComposite", StringComparison.Ordinal)) continue;
            if (file.EndsWith(".cs.hlsl", StringComparison.Ordinal))
            {
                Assert.True(used.Contains(file), $"{file} is missing from PipelineCatalog.");
                continue;
            }
            Match use = Regex.Match(source, $"\"{Regex.Escape(file)}\"[^\"]*\"(?<name>\\w+\\.hlsl)\"|\"{Regex.Escape(file)}\"[^\"]*\"\\w+\", \"(?<name>\\w+\\.hlsl)\"");
            Assert.True(use.Success, $"{file} is not used.");
            Assert.True(used.Contains(use.Groups["name"].Value), $"{file} is missing from PipelineCatalog.");
        }
        Assert.Contains("SceneCompositePixel.hlsl", used);
    }

    [Fact]
    public void EveryPlaceThatCreatesAPipelineIsKnown()
    {
        // A new place needs an entry in PipelineCatalog. Otherwise its shaders are compiled while someone plays.
        string[] known =
        [
            "AmbientOcclusionShaders.cs", "CloudRenderer.cs", "D3D12SceneBackground.cs", "DebugDrawRenderer.cs", "DecalMaterialPipeline.cs", "DirectionalShadowCasterPipeline.cs", "FlatColorPipeline.cs", "FoliageMaterialPipeline.cs",
            "FrontendMenuBackground.cs", "GpuParticleRenderer.cs", "GroundCoverPipeline.cs", "InstanceMaterialPipeline.cs", "InstanceMotionPipeline.cs", "MaterialReferenceRenderer.cs",
            "SceneCompositeShader.cs", "SceneFinishShaders.cs", "SceneReflectionShader.cs", "SightPreviewRenderer.cs", "SmokeLayerShader.cs", "StudioVideoPipeline.cs", "TemporalBlendShader.cs", "TerrainMaterialPipeline.cs",
            "UiSkinBatch.cs", "UiTextBatch.cs", "UnitHighlightPipeline.cs", "ViewCardPipeline.cs", "WaterRenderer.cs"
        ];
        string[] found = [.. SourceFiles().Where(static path => Regex.IsMatch(File.ReadAllText(path), @"\bgraphics\s*\.CreateGraphicsPipeline\(") &&
            !Path.GetFileName(path).Contains("Capture", StringComparison.Ordinal)).Select(static path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];
        Assert.Equal(known, found);
        // Compiling elsewhere would bypass the package.
        Assert.Empty(SourceFiles().Where(static path => File.ReadAllText(path).Contains("new DxcShaderCompiler()", StringComparison.Ordinal))
            .Select(Path.GetFileName).Except(["GraphicsShaders.cs"]));
    }

    [Theory]
    [InlineData(RenderQuality.Low)]
    [InlineData(RenderQuality.Medium)]
    [InlineData(RenderQuality.High)]
    [InlineData(RenderQuality.Ultra)]
    public void TheGroundCoverOfAMatchUsesAShaderOfTheCatalog(RenderQuality quality)
    {
        RenderQualityProfile profile = new RenderQualitySettings { Quality = quality }.Resolve(true, false, 1920, 1080, 3);
        var device = new GraphicsPipelineRecorder(new(profile.LinearScene, 1, true, profile.ResolutionScale),
            GraphicsAtmosphereSettings.Default with { Quality = profile.Atmosphere }, profile.Shadows, profile.LocalLights,
            profile.AmbientOcclusion, sceneReflections: profile.Reflections);
        // As the renderer asks for it: it knows nothing about marks.
        using IGraphicsPipeline used = GroundCoverPipeline.Create(device, profile.Environment);
        Assert.Contains(PipelineCatalog.Describe(device, profile.TerrainDetail, profile.Environment), pipeline =>
            pipeline.PixelShader.SourceName == "GroundCoverPixel.hlsl" && pipeline.LocalLightReceiver == used.Description.LocalLightReceiver &&
            pipeline.PixelShader.Data.Span.SequenceEqual(used.Description.PixelShader.Data.Span));
    }

    [Theory]
    [InlineData(RenderQuality.Low)]
    [InlineData(RenderQuality.Medium)]
    [InlineData(RenderQuality.High)]
    [InlineData(RenderQuality.Ultra)]
    public void ThePresetsOnlyUseShadersOfTheCatalog(RenderQuality quality)
    {
        var packaged = All.Value.SelectMany(static pipelines => pipelines)
            .SelectMany(static pipeline => new[] { pipeline.VertexShader, pipeline.PixelShader }).Select(Hash).ToHashSet();
        RenderQualityProfile profile = new RenderQualitySettings { Quality = quality }.Resolve(true, false, 2560, 1440, 3);
        var device = new GraphicsPipelineRecorder(new(profile.LinearScene, 1.4f, true, profile.ResolutionScale),
            GraphicsAtmosphereSettings.Default with { Quality = profile.Atmosphere, Density = 0.002f }, profile.Shadows, profile.LocalLights,
            profile.AmbientOcclusion, sceneReflections: profile.Reflections);
        if (profile.Reflections) SceneReflectionShader.CreateCopy(device);
        SceneCompositeShader.CreatePipeline(device);
        SceneFinishShaders.CreateOutput(device);
        if (profile.LinearScene) SceneBackgroundShader.CreatePipeline(device);
        if (profile.AmbientOcclusion.Enabled)
        {
            AmbientOcclusionShaders.CreateSearch(device);
            AmbientOcclusionShaders.CreateSmoothing(device);
        }
        IReadOnlyList<GraphicsPipelineDescription> match = PipelineCatalog.Describe(device, profile.TerrainDetail, new() { Daylight = .3f });
        Assert.All(match.Concat(device.Descriptions), pipeline =>
        {
            Assert.Contains(Hash(pipeline.VertexShader), packaged);
            Assert.Contains(Hash(pipeline.PixelShader), packaged);
        });

        static string Hash(GraphicsShaderBytecode shader) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(shader.Data.Span));
    }

    private static IEnumerable<string> SourceFiles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "ForgeLine.sln"))) directory = directory.Parent;
        return ((string[])["ForgeLine.Graphics", "ForgeLine.Presentation", "ForgeLine.Client"])
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(directory.FullName, "src", project), "*.cs", SearchOption.AllDirectories))
            .Where(static path => !path.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal) && !path.Replace('\\', '/').Contains("/bin/", StringComparison.Ordinal));
    }
}
