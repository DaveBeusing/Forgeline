using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

/// <summary>The model of a unit on a page of the menu.</summary>
/// <param name="Turns">False shows it from a fixed side, for players who want calm pages and for pictures.</param>
public readonly record struct UnitModelView(UnitId Unit, bool Turns = true);

/// <summary>Draws the model of a unit in one color, as on a drawing board. The menu has no scene, so the triangles are projected here and drawn from the back to the front.</summary>
internal sealed class UnitModelPicture : IDisposable
{
    internal const float StillYaw = .65f, TurnsPerSecond = .06f;
    private const float Pitch = .42f;
    private const int Stride = 24;
    private static readonly Vector3 Light = Vector3.Normalize(new(-.45f, .8f, -.55f));
    private readonly IGraphicsDevice _graphics;
    private readonly RuntimeAssetCatalog _catalog;
    private readonly Dictionary<int, IGraphicsBuffer> _buffers = new(4);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Task<Model?>? _loading;
    private UnitId _unit;
    private Model? _model;
    private Vertex[] _vertices = [];
    private (float Depth, int Triangle)[] _order = [];

    internal UnitModelPicture(IGraphicsDevice graphics, RuntimeAssetCatalog catalog) => (_graphics, _catalog) = (graphics, catalog);

    internal bool Ready(UnitId unit) => _unit == unit && _model is not null;

    /// <summary>Reads the model away from the render thread. Until it is there the page shows none.</summary>
    internal void Prepare(UnitId unit)
    {
        if (_unit != unit)
        {
            // An older read may still be running. Its result is dropped.
            _unit = unit;
            _model = null;
            _loading = Task.Run(() => Load(_catalog, unit));
        }

        if (_loading is not { IsCompleted: true } done) return;
        _loading = null;
        _model = done.IsCompletedSuccessfully ? done.Result : null;
    }

    internal void Render(IGraphicsCommandContext context, IGraphicsPipeline pipeline, FrontendRegion place, UnitModelView view)
    {
        if (place.Width <= 0 || !Ready(view.Unit)) return;
        float yaw = view.Turns ? (float)(_clock.Elapsed.TotalSeconds * TurnsPerSecond % 1) * MathF.Tau : StillYaw;
        int count = Project(_model!, yaw, place, context.Width, context.Height);
        if (count == 0) return;
        if (!_buffers.TryGetValue(context.FrameIndex, out IGraphicsBuffer? buffer) || buffer.Description.SizeInBytes < (ulong)(count * Stride))
        {
            buffer?.Dispose();
            _buffers[context.FrameIndex] = buffer = _graphics.CreateBuffer(new((ulong)(_vertices.Length * Stride), GraphicsBufferMemory.Upload));
        }

        buffer.SetData<Vertex>(_vertices.AsSpan(0, count));
        context.SetPipeline(pipeline);
        context.SetVertexBuffer(buffer, Stride);
        context.Draw(count);
    }

    internal static Model? Load(RuntimeAssetCatalog catalog, UnitId unit)
    {
        if (!UnitPresentationCatalog.TryGet(unit, out UnitPresentationDefinition? look) ||
            !DirectorateContent.CreateUnitCatalog().TryGet(unit, out UnitDefinition? definition)) return null;
        var corners = new List<Vector3>();
        Add(look.Lod1AssetId, Vector3.Zero);
        if (look.TurretMeshAssetId is { Length: > 0 } turret) Add(turret, look.TurretPivot);
        if (corners.Count == 0) return null;
        Vector3 low = corners.Aggregate(Vector3.Min), high = corners.Aggregate(Vector3.Max), middle = (low + high) / 2;
        for (int index = 0; index < corners.Count; index++) corners[index] -= middle;
        return new([.. corners], MathF.Sqrt(corners.Max(static corner => corner.X * corner.X + corner.Z * corner.Z)), (high.Y - low.Y) / 2);

        void Add(string asset, Vector3 offset)
        {
            AssetId id = AssetId.Parse(asset);
            if (!catalog.TryGet(id, out RuntimeAssetRecord? record) || record!.Type != RuntimeAssetType.Mesh) return;
            RuntimeMeshData mesh = RuntimeMeshData.FromPayload(catalog.Read(id).Payload);
            foreach (uint index in mesh.Indices)
            {
                RuntimeMeshVertex vertex = mesh.Vertices[(int)index];
                corners.Add((new Vector3(vertex.X, vertex.Y, vertex.Z) + offset) * definition.VisualScale);
            }
        }
    }

    private int Project(Model model, float yaw, FrontendRegion place, int width, int height)
    {
        int triangles = model.Corners.Length / 3, shown = 0;
        if (_vertices.Length < model.Corners.Length) (_vertices, _order) = (new Vertex[model.Corners.Length], new (float, int)[triangles]);
        Matrix4x4 view = Matrix4x4.CreateRotationY(yaw) * Matrix4x4.CreateRotationX(Pitch);
        // The circle of a whole turn has to fit, so the size stays the same while it turns.
        float across = 2 * model.Radius, upright = 2 * (model.Radius * MathF.Sin(Pitch) + model.HalfHeight * MathF.Cos(Pitch));
        float unit = MathF.Min(place.Width / across, place.Height / upright) * .9f;
        for (int triangle = 0; triangle < triangles; triangle++)
        {
            Vector3 a = At(triangle * 3), b = At(triangle * 3 + 1), c = At(triangle * 3 + 2);
            // What looks away from the viewer is never seen.
            if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) <= 0) continue;
            _order[shown++] = (a.Z + b.Z + c.Z, triangle);
        }

        Array.Sort(_order, 0, shown, Comparer<(float Depth, int Triangle)>.Default);
        int count = 0;
        for (int index = 0; index < shown; index++)
        {
            int first = _order[index].Triangle * 3;
            Vector3 a = At(first), b = At(first + 1), c = At(first + 2), normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            float bright = .28f + .72f * MathF.Max(0, Vector3.Dot(normal, Light with { Z = -Light.Z }));
            Vector4 color = new Vector4(new Vector3(.66f, .70f, .62f) * bright, 1);
            // Seen from the front, the screen counts its corners the other way round.
            Put(a); Put(c); Put(b);

            void Put(Vector3 corner) => _vertices[count++] = new(new((place.X + place.Width / 2 + corner.X * unit) / width * 2 - 1,
                1 - (place.Y + place.Height / 2 - corner.Y * unit) / height * 2), color);
        }

        return count;

        Vector3 At(int corner) => Vector3.Transform(model.Corners[corner], view);
    }

    /// <summary>The triangles on the screen, for checks without a graphics card.</summary>
    internal static (Vector2 Position, Vector4 Color)[] Triangles(Model model, float yaw, FrontendRegion place, int width, int height)
    {
        using var picture = new UnitModelPicture(null!, null!);
        int count = picture.Project(model, yaw, place, width, height);
        return [.. picture._vertices.Take(count).Select(static vertex => (vertex.Position, vertex.Color))];
    }

    public void Dispose()
    {
        foreach (IGraphicsBuffer buffer in _buffers.Values) buffer.Dispose();
        _buffers.Clear();
    }

    internal sealed record Model(Vector3[] Corners, float Radius, float HalfHeight);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Vertex(Vector2 Position, Vector4 Color);
}
