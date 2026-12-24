using ForgeLine.Graphics.RenderContracts;
using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

// Immutable initial conditions. Position and velocity evolution are evaluated by
// the vertex shader; no particle positions are read back or written by gameplay.
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GraphicsParticle(Vector4 OriginAge, Vector4 VelocityLife, Vector4 Color, Vector4 Shape)
{
    internal void Validate()
    {
        if (!Finite(OriginAge) || OriginAge.W < 0 || !Finite(VelocityLife) || VelocityLife.W is < .05f or > 15 ||
            !Finite(Color) || Color.W is < 0 or > 1 || Color.X < 0 || Color.Y < 0 || Color.Z < 0 ||
            !Finite(Shape) || Shape.X is <= 0 or > 16 || MathF.Abs(Shape.Y) > 20 || Shape.Z is < 0 or > 10)
            throw new ArgumentException("Particle initial conditions must be finite and bounded.");
    }
    private static bool Finite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
}

public sealed class GpuParticleRenderer : IDisposable
{
    private readonly IGraphicsPipeline _pipeline;
    private readonly IGraphicsBuffer _indices;
    private readonly IGraphicsBuffer[] _frames;
    private readonly int _capacity;
    private bool _disposed;

    public GpuParticleRenderer(IGraphicsDevice graphics, int capacity)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (capacity is < 1 or > 8192) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (!graphics.SupportsParticleRendering) throw new NotSupportedException("GPU particles require readable scene depth.");
        _capacity = capacity;
        graphics.ConfigureParticleDepth(true);
        _frames = new IGraphicsBuffer[graphics.Diagnostics.Surface.BufferCount];
        var compiler = new DxcShaderCompiler();
        const string shared = """
            struct Output {
                float4 Position : SV_Position; float2 Uv : TEXCOORD0;
                nointerpolation float4 Color : COLOR0;
                nointerpolation float4 Shape : TEXCOORD1;
                nointerpolation float4 DepthSettings : TEXCOORD2;
                nointerpolation float4 OutputSettings : TEXCOORD3;
            };
            """;
        var vertex = compiler.Compile(shared + """
            cbuffer Frame : register(b0) { row_major float4x4 VP; float4 Right; float4 Up; float4 DepthSettings; float4 OutputSettings; };
            struct Particle { float4 OriginAge : TEXCOORD0; float4 VelocityLife : TEXCOORD1; float4 Color : COLOR0; float4 Shape : TEXCOORD2; };
            Output VSMain(Particle p, uint vertex : SV_VertexID) {
                float2 corners[4] = { float2(-1,-1), float2(-1,1), float2(1,-1), float2(1,1) };
                float age = p.OriginAge.w; float fraction = saturate(age / p.VelocityLife.w);
                float3 position = p.OriginAge.xyz + p.VelocityLife.xyz * age;
                position.y += .5 * p.Shape.y * age * age;
                if (p.Shape.z < 1.5) position.xz += sin(age * 2 + p.Shape.w) * min(age, 3) * .3;
                float size = p.Shape.x * (p.Shape.z < 1.5 ? 1 + fraction : p.Shape.z == 3 ? .5 + 1.5 * fraction :
                    p.Shape.z >= 7 ? 1 : 1 - fraction * .3);
                float2 corner = corners[vertex];
                float3 right = Right.xyz, up = Up.xyz;
                float3 view = 0;
                bool grounded = p.Shape.z >= 7.5;
                if (grounded) {
                    // Shadows and lasting marks lie on the slope; the velocity slot holds the surface normal.
                    float3 normal = normalize(p.VelocityLife.xyz);
                    position = p.OriginAge.xyz;
                    right = normalize(cross(normal, float3(0,0,1)));
                    up = cross(right, normal);
                    // The camera in the frame of the mark lets the pixel shader project onto uneven ground.
                    float3 eye = float3(Right.w, Up.w, DepthSettings.z) - position;
                    view = float3(dot(eye, right), dot(eye, up), dot(eye, normal)) / size;
                    size *= 1.3;
                }
                Output o; o.Position = mul(float4(position + (right * corner.x + up * corner.y) * size,1), VP);
                o.Uv = corner; o.Color = p.Color;
                float fadeIn = p.Shape.z == 2 || (p.Shape.z >= 5 && p.Shape.z < 7.5) ? 1 : smoothstep(0,.08,fraction);
                o.Color.a *= fadeIn * (1-fraction) * (p.Shape.z == 2 ? 1-fraction : 1);
                if (p.Shape.z == 6) o.Color.a *= 1 - fraction;
                if (p.Shape.z == 7) o.Color.a = p.Color.a * saturate((1 - fraction) * 4);
                if (p.Shape.z == 8) { float wave = sin(fraction * 3.14159265); o.Color.a = p.Color.a * wave * wave; }
                if (p.Shape.z == 3 || p.Shape.z == 5)
                    o.Color.rgb = lerp(p.Color.rgb, p.Shape.z == 3 ? float3(.055,.045,.04) : float3(.13,.12,.11), smoothstep(.08,.65,fraction));
                if (p.Shape.z == 3) o.Color.rgb *= 1 + 1.6 * (1 - smoothstep(0,.4,fraction));
                if (p.Shape.z == 4)
                    o.Color.rgb = lerp(float3(1.1,.48,.12), float3(.22,.09,.035), fraction);
                if (p.Shape.z == 0) o.Color.rgb *= .7 + .3 * fraction;
                if (p.Shape.z > 8.5) o.Color = p.Color;
                o.Shape = p.Shape; o.DepthSettings = float4(DepthSettings.xy, fraction, 0); o.OutputSettings = OutputSettings;
                if (grounded) {
                    float3 light = float3(DepthSettings.w, 0, OutputSettings.w);
                    o.Shape.xy = float2(dot(light, right), dot(light, up));
                    o.DepthSettings.zw = view.xy; o.OutputSettings.w = view.z;
                }
                return o;
            }
            """, GraphicsShaderStage.Vertex, "VSMain", "ParticleVertex.hlsl");
        var pixel = compiler.Compile(shared + """
            float Hash(float2 cell) { return frac(sin(dot(cell, float2(127.1,311.7))) * 43758.5453); }
            float Billow(float2 p) {
                float2 cell = floor(p), part = frac(p); part = part * part * (3 - 2 * part);
                return lerp(lerp(Hash(cell), Hash(cell + float2(1,0)), part.x),
                    lerp(Hash(cell + float2(0,1)), Hash(cell + float2(1,1)), part.x), part.y);
            }
            Texture2D<float> SceneDepth : register(t15);
            float CraterHeight(float r) {
                float rim = (r - .66) / .13;
                return .3 * exp(-rim * rim) - .5 * (1 - smoothstep(.05, .62, r));
            }
            // Shadows, craters and scorch marks: projected onto the surface that the scene shows at this pixel.
            float4 Ground(Output input, float depth, float sceneZ, float particleZ) {
                clip(.999999 - depth);
                float3 eye = float3(input.DepthSettings.zw, input.OutputSettings.w);
                float3 place = eye + (float3(input.Uv * 1.3, 0) - eye) * (sceneZ / particleZ);
                float r = length(place.xy); clip(1 - r);
                // What stands on the ground, such as a unit in a crater, stays clean.
                float alpha = input.Color.a * (1 - smoothstep(.12, .28, abs(place.z)));
                if (input.Shape.z < 8.5) return float4(0, 0, 0, alpha * (1 - r * r) * (1 - r * r));
                float2 seed = input.Shape.w * float2(5.3, 2.9);
                float coarse = Billow(place.xy * 2.6 + seed), fine = Billow(place.xy * 9 + seed);
                float edge = r * (.82 + .36 * coarse);
                if (input.Shape.z > 9.5) {
                    alpha *= (1 - smoothstep(.25, .95, edge)) * (.75 + .25 * fine);
                    return float4(input.Color.rgb * (.22 + .2 * fine), alpha);
                }
                float slope = (CraterHeight(edge + .03) - CraterHeight(edge - .03)) / .06;
                float relief = -slope * dot(place.xy / max(r, .001), input.Shape.xy);
                float soil = (1 - smoothstep(.6, .98, edge + (fine - .5) * .25));
                float3 color = input.Color.rgb * max(.12, .62 + (fine - .5) * .35 + relief * .75) ;
                return float4(color, alpha * soil);
            }
            float4 PSMain(Output input) : SV_Target0 {
                float radius = dot(input.Uv,input.Uv);
                float depth = SceneDepth.Load(int3(int2(input.Position.xy),0));
                float sceneZ = input.DepthSettings.y / (depth-input.DepthSettings.x);
                float particleZ = input.DepthSettings.y / (input.Position.z-input.DepthSettings.x);
                bool grounded = input.Shape.z >= 7.5;
                float4 mark = 0;
                if (grounded) { mark = Ground(input, depth, sceneZ, particleZ); clip(mark.a-.001); }
                else { clip(1-radius); clip(depth-input.Position.z); }
                float fade = depth >= .999999 ? 1 : saturate((sceneZ-particleZ) / .8);
                float coverage = pow(saturate(1-radius), input.Shape.z == 2 ? 1 : 2);
                float3 value = input.Color.rgb;
                if (input.Shape.z < 1.5 || input.Shape.z == 3) {
                    // Ragged, slowly churning edges and a brighter crown give the puff volume.
                    float2 place = input.Uv * 1.7 + input.Shape.w * float2(5.3, 2.9) - float2(0, input.DepthSettings.z * 1.2);
                    float billow = Billow(place) * .65 + Billow(place * 2.3 + 4.1) * .35;
                    coverage = smoothstep(.12, .75, (1 - radius) * 1.15 + (billow - .5) * .9);
                    coverage *= saturate((1 - radius) * 4);
                    if (input.Shape.z < 1.5) value *= .72 + .34 * (input.Uv.y * .5 + .5) + (billow - .5) * .5;
                    else {
                        // Soot eats into the fire from its cooler patches.
                        value *= .55 + billow * .9;
                        value = lerp(value, float3(.05,.042,.038), smoothstep(.55, .95, billow + input.DepthSettings.z * .9 - .1));
                    }
                }
                if (input.Shape.z == 7) coverage = saturate((1 - radius) * 3);
                float alpha = input.Color.a * coverage * fade;
                if (grounded) { alpha = mark.a; value = mark.rgb; }
                clip(alpha-.001);
                if (input.OutputSettings.z < .5) {
                    value *= input.OutputSettings.x;
                    if (input.OutputSettings.y > .5) value = saturate((value*(2.51*value+.03))/(value*(2.43*value+.59)+.14));
                    else value = saturate(value);
                    value = lerp(1.055*pow(max(value,0),1.0/2.4)-.055,value*12.92,step(value,.0031308));
                }
                return float4(value,alpha);
            }
            """, GraphicsShaderStage.Pixel, "PSMain", "ParticlePixel.hlsl");
        IGraphicsPipeline? pipeline = null; IGraphicsBuffer? indices = null;
        try
        {
            pipeline = graphics.CreateGraphicsPipeline(new(vertex, pixel)
            {
                VertexRootConstantCount = 32, CullMode = GraphicsCullMode.None, AlphaBlendEnabled = true, SceneDepthReceiver = true,
                TargetFormat = graphics.SceneOutput.Enabled ? GraphicsFrameTargetFormat.Rgba16Float : GraphicsFrameTargetFormat.Rgba8Unorm,
                VertexElements = [new("TEXCOORD",0,GraphicsVertexElementFormat.Float4,0,0,GraphicsVertexInputRate.PerInstance,1),
                    new("TEXCOORD",1,GraphicsVertexElementFormat.Float4,16,0,GraphicsVertexInputRate.PerInstance,1),
                    new("COLOR",0,GraphicsVertexElementFormat.Float4,32,0,GraphicsVertexInputRate.PerInstance,1),
                    new("TEXCOORD",2,GraphicsVertexElementFormat.Float4,48,0,GraphicsVertexInputRate.PerInstance,1)]
            });
            ReadOnlySpan<ushort> quadIndices = [0, 1, 2, 2, 1, 3];
            indices = graphics.CreateInitializedStaticBuffer(
                new(12, StaticGraphicsBufferUsage.Index), MemoryMarshal.AsBytes(quadIndices));
            for (int i = 0; i < _frames.Length; i++) _frames[i] = graphics.CreateBuffer(new(checked((ulong)capacity * 64), GraphicsBufferMemory.Upload));
            _pipeline = pipeline; _indices = indices;
        }
        catch { foreach (var frame in _frames) frame?.Dispose(); indices?.Dispose(); pipeline?.Dispose(); throw; }
    }

    public long BufferBytes => (long)_capacity * 64 * _frames.Length + 12;

    public void Render(IGraphicsCommandContext context, ReadOnlySpan<GraphicsParticle> particles, Matrix4x4 viewProjection,
        Vector3 right, Vector3 up, float projectionA, float projectionB, float exposure, bool aces, bool linearOutput,
        Vector3 cameraPosition = default, Vector3 directionToLight = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);
        if (particles.Length > _capacity || (uint)context.FrameIndex >= (uint)_frames.Length) throw new ArgumentOutOfRangeException(nameof(particles));
        if (particles.IsEmpty) return;
        foreach (float value in MemoryMarshal.Cast<Matrix4x4,float>(MemoryMarshal.CreateReadOnlySpan(ref viewProjection,1)))
            if(!float.IsFinite(value)) throw new ArgumentException("Particle projection must be finite.",nameof(viewProjection));
        if(!float.IsFinite(projectionA) || !float.IsFinite(projectionB) || MathF.Abs(projectionB)<.000001f || !float.IsFinite(exposure) || exposure is < .25f or > 4)
            throw new ArgumentException("Particle depth and exposure must be finite and valid.");
        if(!Finite(cameraPosition) || !Finite(directionToLight)) throw new ArgumentException("Particle view position and light must be finite.");
        if(!FiniteBasis(right) || !FiniteBasis(up)) throw new ArgumentException("Particle camera basis must be finite and nonzero.");
        foreach(var particle in particles) particle.Validate();
        _frames[context.FrameIndex].SetData(particles);
        context.BeginParticlePass();
        try
        {
            context.SetPipeline(_pipeline);
            context.SetIndexBuffer(_indices, GraphicsIndexFormat.SixteenBit);
            context.SetVertexBuffer(_frames[context.FrameIndex], 64);
            Span<float> constants = stackalloc float[32];
            MemoryMarshal.Cast<Matrix4x4,float>(MemoryMarshal.CreateReadOnlySpan(ref viewProjection,1)).CopyTo(constants);
            constants[16]=right.X; constants[17]=right.Y; constants[18]=right.Z; constants[19]=cameraPosition.X;
            constants[20]=up.X; constants[21]=up.Y; constants[22]=up.Z; constants[23]=cameraPosition.Y;
            constants[24]=projectionA; constants[25]=projectionB; constants[26]=cameraPosition.Z; constants[27]=directionToLight.X;
            constants[28]=exposure; constants[29]=aces ? 1 : 0; constants[30]=linearOutput ? 1 : 0; constants[31]=directionToLight.Z;
            context.SetVertexConstants(constants);
            context.DrawIndexedInstanced(6, particles.Length);
        }
        finally { context.EndParticlePass(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        foreach (var frame in _frames) frame.Dispose();
        _indices.Dispose(); _pipeline.Dispose(); _disposed = true;
    }
    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static bool FiniteBasis(Vector3 value) => Finite(value) && value.LengthSquared() > .000001f;
}
