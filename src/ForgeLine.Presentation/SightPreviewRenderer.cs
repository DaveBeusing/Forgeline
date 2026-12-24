using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>Draws one <see cref="SightPreviewSurface"/> as a tint on the ground. Blocked ground is striped, so color is not the only sign.</summary>
public sealed class SightPreviewRenderer : IDisposable
{
    private const int Stride = 36;
    private const int MaximumVertices = SightPreviewSurface.Rays * SightPreviewSurface.Rings * 6;
    private const float LiftMeters = .3f;
    private const float StripeMeters = 9;
    private readonly IGraphicsDevice _graphics;
    private readonly Dictionary<int, (IGraphicsBuffer Buffer, SightPreviewSurface Surface)> _frames = new(4);
    private IGraphicsPipeline? _pipeline;
    private Vertex[]? _vertices;
    private SightPreviewSurface? _built;
    private int _count;
    private bool _disposed;

    public SightPreviewRenderer(IGraphicsDevice graphics) => _graphics = graphics ?? throw new ArgumentNullException(nameof(graphics));

    public int LastVertexCount { get; private set; }

    public void Render(IGraphicsCommandContext context, RtsCamera camera, SightPreviewSurface? surface)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(camera);
        LastVertexCount = 0;
        if (surface is null || context.Width <= 0 || context.Height <= 0) return;
        if (!ReferenceEquals(_built, surface)) Build(surface);
        if (_count == 0) return;
        _pipeline ??= CreatePipeline(_graphics);
        if (!_frames.TryGetValue(context.FrameIndex, out var frame))
            frame.Buffer = _graphics.CreateBuffer(new((ulong)MaximumVertices * Stride, GraphicsBufferMemory.Upload));
        if (!ReferenceEquals(frame.Surface, surface))
        {
            frame.Buffer.SetData<Vertex>(_vertices.AsSpan(0, _count));
            _frames[context.FrameIndex] = (frame.Buffer, surface);
        }
        Matrix4x4 matrix = camera.GetMatrices(context.Width, context.Height).ViewProjection;
        context.SetPipeline(_pipeline);
        context.SetVertexConstants(MemoryMarshal.Cast<Matrix4x4, float>(MemoryMarshal.CreateReadOnlySpan(ref matrix, 1)));
        context.SetVertexBuffer(frame.Buffer, Stride);
        context.Draw(_count);
        LastVertexCount = _count;
    }

    private void Build(SightPreviewSurface surface)
    {
        _vertices ??= new Vertex[MaximumVertices];
        _count = 0;
        for (int ray = 0; ray < SightPreviewSurface.Rays; ray++)
            for (int ring = 0; ring < SightPreviewSurface.Rings; ring++)
            {
                SightPreviewCell cell = surface.Cell(ray, ring);
                if (cell == SightPreviewCell.OutOfRange) continue;
                Vector4 color = Color(cell);
                float striped = cell == SightPreviewCell.Blocked ? 1 : 0;
                Vertex Corner(int r, int d)
                {
                    Vector3 point = surface.Corner(r, d) + Vector3.UnitY * LiftMeters;
                    return new(point, color, new((point.X + point.Z) / StripeMeters, striped));
                }
                Vertex a = Corner(ray, ring), b = Corner(ray, ring + 1), c = Corner(ray + 1, ring + 1), d = Corner(ray + 1, ring);
                _vertices[_count++] = a; _vertices[_count++] = b; _vertices[_count++] = c;
                if (ring == 0) continue;
                _vertices[_count++] = a; _vertices[_count++] = c; _vertices[_count++] = d;
            }
        _built = surface;
    }

    internal static Vector4 Color(SightPreviewCell cell) => cell switch
    {
        SightPreviewCell.SightAndFire => new(.2f, .95f, .35f, .17f),
        SightPreviewCell.SightOnly => new(.25f, .62f, 1, .2f),
        SightPreviewCell.FireOnly => new(1, .82f, .2f, .26f),
        SightPreviewCell.Blocked => new(.95f, .2f, .16f, .34f),
        _ => default
    };

    private static IGraphicsPipeline CreatePipeline(IGraphicsDevice graphics)
    {
        const string source = """
            cbuffer Frame : register(b0) { row_major float4x4 ViewProjection; };
            struct VertexInput { float3 Position : POSITION; float4 Color : COLOR0; float2 Stripe : TEXCOORD0; };
            struct VertexOutput { float4 Position : SV_Position; float4 Color : COLOR0; float2 Stripe : TEXCOORD0; };
            VertexOutput VSMain(VertexInput input) {
                VertexOutput output;
                output.Position = mul(float4(input.Position, 1.0f), ViewProjection);
                output.Color = input.Color;
                output.Stripe = input.Stripe;
                return output;
            }
            float4 PSMain(VertexOutput input) : SV_Target0 {
                float wave = abs(frac(input.Stripe.x) - 0.5f) * 4.0f - 1.0f;
                float width = max(fwidth(input.Stripe.x) * 4.0f, 0.001f);
                float stripe = lerp(0.25f, 1.0f, smoothstep(-width, width, wave));
                return float4(input.Color.rgb, input.Color.a * lerp(1.0f, stripe, input.Stripe.y));
            }
            """;
        var compiler = new DxcShaderCompiler();
        return graphics.CreateGraphicsPipeline(new GraphicsPipelineDescription(
            compiler.Compile(source, GraphicsShaderStage.Vertex, "VSMain", "SightPreviewVertex.hlsl"),
            compiler.Compile(source, GraphicsShaderStage.Pixel, "PSMain", "SightPreviewPixel.hlsl"))
        {
            VertexElements =
            [
                new("POSITION", 0, GraphicsVertexElementFormat.Float3, 0),
                new("COLOR", 0, GraphicsVertexElementFormat.Float4, 12),
                new("TEXCOORD", 0, GraphicsVertexElementFormat.Float2, 28)
            ],
            VertexRootConstantCount = 16,
            CullMode = GraphicsCullMode.None,
            AlphaBlendEnabled = true,
            DepthEnabled = false
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var frame in _frames.Values) frame.Buffer.Dispose();
        _frames.Clear();
        _pipeline?.Dispose();
        _disposed = true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Vertex(Vector3 Position, Vector4 Color, Vector2 Stripe);
}
