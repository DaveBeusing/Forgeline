using System.Numerics;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

public sealed record MaterialReferenceSample(string Name, Vector3 LinearAlbedo, float Roughness, float Metallic);

// Explicit parameter controls share the production BRDF; they are not replacement game assets.
public sealed class MaterialReferenceRenderer : IDisposable
{
    public static IReadOnlyList<MaterialReferenceSample> Materials { get; } = Array.AsReadOnly<MaterialReferenceSample>(
    [new("Steel",new(.56f,.57f,.58f),.35f,1), new("Painted armor",new(.12f,.18f,.08f),.45f,0),
     new("Rubber",new(.025f,.025f,.025f),.85f,0), new("Concrete",new(.5f,.5f,.47f),.9f,0),
     new("Rough terrain",new(.14f,.1f,.065f),1,0)]);

    private readonly IGraphicsPipeline _pipeline;
    private readonly SceneLightingSettings _lighting;
    public MaterialReferenceRenderer(IGraphicsDevice graphics, SceneLightingSettings? lighting = null)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        _lighting=lighting ?? SceneLightingSettings.Default;
        _lighting.Validate();
        string surfaces=string.Join(",",Materials.Select(m=>FormattableString.Invariant($"float4({m.LinearAlbedo.X},{m.LinearAlbedo.Y},{m.LinearAlbedo.Z},{m.Roughness})")));
        string metals=string.Join(",",Materials.Select(m=>m.Metallic.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _pipeline=graphics.CreateGraphicsPipeline(new(PresentationShaders.Vertex("MaterialReference.vs.hlsl","MaterialReferenceVertex.hlsl"),
            PresentationShaders.Pixel("MaterialReference.ps.hlsl","MaterialReferencePixel.hlsl",PresentationShaders.SceneDefines(graphics)+
                $"static const float4 Surfaces[5]={{{surfaces}}};\nstatic const float Metals[5]={{{metals}}};\n"))
            {VertexRootConstantCount=32,CullMode=GraphicsCullMode.None,TargetFormat=graphics.SceneOutput.Enabled ? GraphicsFrameTargetFormat.Rgba16Float:GraphicsFrameTargetFormat.Rgba8Unorm});
    }

    public void Render(IGraphicsCommandContext context, RtsCamera camera)
    {
        ArgumentNullException.ThrowIfNull(context); ArgumentNullException.ThrowIfNull(camera);
        Span<float> constants=stackalloc float[32]; constants.Clear();
        constants[0]=context.Width; constants[1]=context.Height; constants[2]=Math.Clamp(120/camera.Distance,.02f,1);
        _lighting.WriteShaderConstants(constants[4..]);
        Matrix4x4.Invert(camera.GetMatrices(context.Width,context.Height).View,out Matrix4x4 inverse);
        constants[20]=inverse.M11;constants[21]=inverse.M12;constants[22]=inverse.M13;
        constants[24]=inverse.M21;constants[25]=inverse.M22;constants[26]=inverse.M23;
        constants[28]=inverse.M31;constants[29]=inverse.M32;constants[30]=inverse.M33;
        context.SetPipeline(_pipeline); context.SetVertexConstants(constants); context.Draw(3);
    }

    public void Dispose() => _pipeline.Dispose();
}
