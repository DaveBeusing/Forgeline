using System.Numerics;
using System.Runtime.InteropServices;

namespace ForgeLine.Graphics;

internal sealed partial class D3D12GraphicsDevice
{
    private const int AirFrameValues = 31, AirWords = (AirFrameValues + GraphicsAirFrame.MaximumClouds * 2) * 4;
    // The slices reach from a part of the camera distance to a multiple of it. Between the camera and the first one is only empty air.
    private const float AirNearest = .15f, AirFarthest = 8, AirFarthestMeters = 6000;
    private const float KeptAir = .92f;
    // The first picture after a jump has nothing to build on.
    private const int FirstSamples = 4;
    private AirResources? _air;
    private AirCamera? _earlierAir;
    private bool _airLit;
    private int _airFrames;
    private float _airNearest, _airPerDoubling;
    private readonly float[] _shadowFrame = new float[ShadowFrameWords];
    private readonly float[] _localLightHeader = new float[GraphicsLocalLightFrame.HeaderBytes / 4];

    internal readonly record struct AirSize(int Width, int Height, int Slices, int Columns)
    {
        internal static AirSize Of(AirLightQuality quality) => quality == AirLightQuality.High ? new(192, 108, 96, 12) : new(160, 90, 64, 8);
        internal int TextureWidth => Width * Columns;
        internal int TextureHeight => Height * ((Slices + Columns - 1) / Columns);
    }

    // What turns a place relative to the camera into a place in the picture and its distance.
    private readonly record struct AirCamera(Matrix4x4 Rows, Vector3 Position, float Distance, ulong Scene, float Nearest, float PerDoubling)
    {
        internal Vector3 Forward => Vector3.Normalize(new(Rows.M13, Rows.M23, Rows.M33));

        internal bool IsCutFrom(in AirCamera earlier) => Scene != earlier.Scene || Distance / earlier.Distance is > 1.5f or < 1 / 1.5f ||
            Vector3.Distance(Position, earlier.Position) > MathF.Min(Distance, earlier.Distance) * .5f || Vector3.Dot(Forward, earlier.Forward) < .9f;
    }

    private sealed record AirResources(AirSize Size, IGraphicsWritableTexture[] Cells, IGraphicsWritableTexture Sum, IGraphicsBuffer[] Frames,
        IGraphicsComputePipeline Light, IGraphicsComputePipeline Add)
    {
        internal int Newest;
        internal void Dispose()
        {
            foreach (IDisposable resource in (ReadOnlySpan<IDisposable>)[.. Cells, Sum, .. Frames, Light, Add]) resource.Dispose();
        }
    }

    /// <summary>The finish asks for the air as soon as the settings do, even while shadows are still missing.</summary>
    private bool ShowsAir => FinishesInSteps && _atmosphere.LightsAir;
    internal bool LightsAir => ShowsAir && _directionalShadows.Enabled && !RecordsFrameEvidence;
    /// <summary>The finished air of the newest frame, for tests.</summary>
    internal IGraphicsWritableTexture? AirSum => _air?.Sum;
    private long AirBytes => _air is null ? 0 : GraphicsAirFrame.BytesFor(_atmosphere.Air);

    private void CreateAirResources()
    {
        if (!ShowsAir) return;
        AirSize size = AirSize.Of(_atmosphere.Air);
        var texture = new GraphicsWritableTextureDescription(size.TextureWidth, size.TextureHeight, GraphicsWritableTextureFormat.Rgba16Float);
        var frames = new IGraphicsBuffer[_configuration.BufferCount];
        for (int i = 0; i < frames.Length; i++) frames[i] = CreateBuffer(new(AirWords * 4, GraphicsBufferMemory.Upload));
        _air = new(size, [CreateWritableTexture(texture), CreateWritableTexture(texture)], CreateWritableTexture(texture), frames,
            AirVolumeShaders.CreateLight(this), AirVolumeShaders.CreateSum(this));
        _earlierAir = null;
    }

    private void ReleaseAirResources() { _air?.Dispose(); _air = null; _earlierAir = null; }

    internal void LightAir(D3D12GraphicsCommandContext context, GraphicsAirFrame frame)
    {
        ValidateRecording();
        frame.Validate();
        if (!LightsAir || !_shadowRecorded || _shadowRecording || _worldDrawRecorded || _airLit || _passState.Current != GraphicsFramePass.World)
            throw new InvalidOperationException("Lit air follows the shadow pass and the local lights, and precedes all world draws.");
        float strength = frame.Strength;
        // High above the map there is nothing to see, so it costs nothing either.
        if (strength <= 0) { _earlierAir = null; return; }
        AirResources use = _air!;
        AirSize size = use.Size;
        _airNearest = MathF.Max(.5f, frame.CameraDistance * AirNearest);
        _airPerDoubling = size.Slices / MathF.Log2(MathF.Min(AirFarthestMeters, frame.CameraDistance * AirFarthest) / _airNearest);
        Matrix4x4 m = frame.ViewProjection;
        var rows = new Matrix4x4(m.M11, m.M12, m.M14, 0, m.M21, m.M22, m.M24, 0, m.M31, m.M32, m.M34, 0, 0, 0, 0, 1);
        var camera = new AirCamera(rows, frame.CameraPosition, frame.CameraDistance, frame.Scene, _airNearest, _airPerDoubling);
        // Captures of the same moment have to be equal, so they neither use earlier frames nor leave a trace.
        bool lasting = MayUseEarlierFrames;
        AirCamera? earlier = lasting && _earlierAir is { } last && !camera.IsCutFrom(last) ? last : null;

        Span<float> values = stackalloc float[AirWords];
        WriteAirFrame(values, frame, strength, camera, earlier, lasting ? _airFrames : 0);
        IGraphicsBuffer constants = use.Frames[_frameIndex];
        constants.SetData<float>(values);
        RecordCaptureInput(MemoryMarshal.AsBytes(values));
        MarkTiming(GraphicsTimingPass.Composition);
        int older = use.Newest, newer = 1 - older;
        context.SetComputePipeline(use.Light);
        context.SetComputeBuffer(0, constants);
        context.SetComputeBuffer(1, _localLightCount > 0 ? _boundLocalLights! : constants);
        context.SetComputeTarget(0, DeclaredTarget(GameFrameTarget.Shadows), _shadowDescriptor);
        context.SetComputeTexture(1, use.Cells[older]);
        context.SetComputeWritableTexture(0, use.Cells[newer]);
        Dispatch(context, size.TextureWidth, size.TextureHeight);
        context.SetComputePipeline(use.Add);
        context.SetComputeBuffer(0, constants);
        context.SetComputeTexture(0, use.Cells[newer]);
        context.SetComputeWritableTexture(0, use.Sum);
        Dispatch(context, size.Width, size.Height);
        MarkTiming(GraphicsTimingPass.Other);
        _airLit = true;
        if (!lasting) return;
        use.Newest = newer;
        _earlierAir = camera;
        _airFrames++;
    }

    // The layout is described by the numbers in AirLight.cs.hlsl and AirSum.cs.hlsl.
    private void WriteAirFrame(Span<float> values, GraphicsAirFrame frame, float strength, in AirCamera camera, AirCamera? earlier, int number)
    {
        values.Clear();
        if (!Matrix4x4.Invert(camera.Rows, out Matrix4x4 rays)) throw new ArgumentException("Lit air needs a perspective camera.");
        Vector3 right = new(rays.M11, rays.M12, rays.M13), up = new(rays.M21, rays.M22, rays.M23), ahead = new(rays.M31, rays.M32, rays.M33);
        Vector2 shift = GraphicsTemporalView.ShiftOf(number);
        Put(values, 0, ahead - right + up, _airNearest);
        Put(values, 1, right * 2, _airPerDoubling);
        Put(values, 2, up * -2, earlier.HasValue ? 1 : FirstSamples);
        Put(values, 3, frame.CameraPosition, frame.Seconds % 3600);
        Put(values, 4, Vector3.Normalize(frame.DirectionToSun), frame.SmallLights);
        _clouds.CopyTo(values[120..]);
        Put(values, 5, frame.SunColor, frame.HazeContrast);
        Put(values, 6, frame.SkyColor, earlier.HasValue ? KeptAir : 0);
        Put(values, 7, new(_atmosphere.Density * strength, _atmosphere.BaseHeight, _atmosphere.Quality == AtmosphereQuality.Height ? _atmosphere.HeightFalloff : 0), 0);
        ReadOnlySpan<GraphicsAirCloud> clouds = frame.Clouds;
        Put(values, 8, new(frame.LowFogDensity * strength, frame.LowFogHeight, frame.LowFogFalloff), clouds.Length);
        AirSize size = _air!.Size;
        ReadOnlySpan<int> sizes = [size.Width, size.Height, size.Slices, size.Columns];
        MemoryMarshal.Cast<int, float>(sizes).CopyTo(values[36..]);
        AirCamera before = earlier ?? camera;
        Put(values, 10, new(before.Rows.M11, before.Rows.M21, before.Rows.M31), before.Nearest);
        Put(values, 11, new(before.Rows.M12, before.Rows.M22, before.Rows.M32), before.PerDoubling);
        Put(values, 12, new(before.Rows.M13, before.Rows.M23, before.Rows.M33), frame.MostCover);
        Put(values, 13, camera.Position - before.Position, frame.MostLight);
        // Eight even steps through the depth of a cell in an order that never leaves a gap for long.
        Put(values, 14, new(shift.X + .5f, shift.Y + .5f, (number * 5 & 7) / 8f), 0);
        _shadowFrame.CopyTo(values[60..]);
        if (_localLightCount > 0) _localLightHeader.CopyTo(values[100..]);
        for (int i = 0; i < clouds.Length; i++)
        {
            Put(values, AirFrameValues + i * 2, clouds[i].Center, 1 / (clouds[i].Radius * clouds[i].Radius));
            values[(AirFrameValues + i * 2 + 1) * 4] = clouds[i].Density * strength;
        }

        static void Put(Span<float> values, int place, Vector3 first, float last)
        {
            first.CopyTo(values[(place * 4)..]);
            values[place * 4 + 3] = last;
        }
    }

    private void WriteAirRange(Span<float> values)
    {
        AirSize size = _air!.Size;
        (values[0], values[1], values[2], values[3]) = (_airNearest, _airPerDoubling, _airLit ? 1 : 0, 0);
        ReadOnlySpan<int> sizes = [size.Width, size.Height, size.Slices, size.Columns];
        MemoryMarshal.Cast<int, float>(sizes).CopyTo(values[4..]);
    }
}
