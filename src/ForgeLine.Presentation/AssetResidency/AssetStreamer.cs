using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.ExceptionServices;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation;

internal sealed class StreamedTexture(AssetId id, RuntimeTextureData data, int finest) : StreamedDetail
{
    private readonly long[] _bytes = [.. Enumerable.Range(finest, data.Mips.Count - finest).Select(first => TexturePlace(data, first))];
    private readonly int _texels = Math.Max(data.Mips[finest].Width, data.Mips[finest].Height);
    internal AssetId Id => id;
    /// <summary>The first stored level that the quality allows.</summary>
    internal int Finest => finest;
    internal override long Bytes(int level) => _bytes[level];
    /// <param name="size">Texels that the picture can show along the texture.</param>
    /// <param name="bias">How often this is halved.</param>
    internal override int LevelFor(float size, int bias)
    {
        float texels = size / (1 << bias);
        int level = 0;
        while (level < Levels - 1 && (_texels >> (level + 1)) >= texels) level++;
        return level;
    }

    internal static long BytesFrom(RuntimeTextureData data, int first)
    {
        long bytes = 0;
        for (int i = first; i < data.Mips.Count; i++) bytes += (long)data.Mips[i].RowPitch * (data.Format == RuntimeTextureFormat.Bc7Unorm ? (data.Mips[i].Height + 3) / 4 : data.Mips[i].Height);
        return bytes;
    }

    private const long Page = 64 * 1024, SmallPage = 4 * 1024;
    internal static long MemoryPlace(long bytes) => (bytes + Page - 1) / Page * Page;
    // Textures whose finest level fits into one page share pages.
    private static long TexturePlace(RuntimeTextureData data, int first)
    {
        long bytes = BytesFrom(data, first);
        return bytes - (first + 1 < data.Mips.Count ? BytesFrom(data, first + 1) : 0) <= Page ? (bytes + SmallPage - 1) / SmallPage * SmallPage : MemoryPlace(bytes);
    }
}

internal sealed class StreamedMesh(AssetId id, long bytes) : StreamedDetail
{
    internal AssetId Id => id;
    // A coarser model always stays, and it is counted for itself.
    internal override long Bytes(int level) => level == 0 ? bytes : 0;
    internal override int LevelFor(float size, int bias) => bias == 0 || size >= 20 * (1 << bias) ? 0 : 1;
}

/// <summary>
/// Reads finer levels on a thread of its own and hands them to the store when the graphics card has room for uploads.
/// Everything but the reading belongs to the render thread.
/// </summary>
internal sealed class AssetStreamer : IDisposable
{
    private const int MostRequests = 8;
    private const long MostRequestedBytes = 32 * 1024 * 1024;
    // Behind the loading screen several threads read, and none of them may run out of work.
    private const int MostRequestsBehindScreen = 32, MostExtraReaders = 5;
    private const long MostRequestedBytesBehindScreen = 128 * 1024 * 1024;
    private static readonly TimeSpan UploadTime = TimeSpan.FromMilliseconds(1);
    private readonly RuntimeAssetCatalog _catalog;
    private readonly IGraphicsDevice _graphics;
    private readonly AssetStreamingSettings _settings;
    private readonly List<StreamedDetail> _items = [];
    private readonly Dictionary<AssetId, StreamedTexture> _textures = [];
    private readonly Dictionary<AssetId, StreamedMesh> _meshes = [];
    // How many texels of its texture every pixel of a mesh can show.
    private readonly Dictionary<AssetId, float> _texelNeeds = [];
    // The textures of a material by its number in the table, and how often they repeat.
    private readonly Dictionary<int, (StreamedTexture?[] Textures, float Repeats)> _materials = [];
    private readonly BlockingCollection<Request> _requests = [];
    private readonly ConcurrentQueue<Result> _results = new();
    private readonly Thread _reader;
    private readonly SemaphoreSlim _arrived = new(0);
    private bool _hurries;
    private int _requested, _bias, _waiting;
    private long _requestedBytes, _plan, _loaded, _dropped, _baseBytes;
    private bool _disposed;

    internal readonly record struct Request(StreamedDetail Item, int Level, long Bytes);
    private readonly record struct Result(Request Request, RuntimeTextureData? Texture, RuntimeMeshData? Mesh, Exception? Failure);

    internal AssetStreamer(IGraphicsDevice graphics, RuntimeAssetCatalog catalog, AssetStreamingSettings settings)
    {
        _graphics = graphics; _catalog = catalog; _settings = settings;
        _reader = new(() => Read(CancellationToken.None)) { IsBackground = true, Name = "ForgeLine Asset Detail", Priority = ThreadPriority.BelowNormal };
        _reader.Start();
    }

    /// <summary>The memory for everything. What always stays may not take the room that the settings keep for detail.</summary>
    private long Budget => Math.Max(_settings.BudgetBytes, _baseBytes + _settings.DetailBytes);

    /// <summary>Bytes of everything that does not follow the picture.</summary>
    internal void AddFixed(long bytes) => _baseBytes += bytes;

    /// <summary>Largest side of the level with which every texture starts.</summary>
    internal const int BaseTexels = 64;

    internal static int BaseLevel(RuntimeTextureData data, int finest)
    {
        int level = finest;
        while (level < data.Mips.Count - 1 && Math.Max(data.Mips[level].Width, data.Mips[level].Height) > BaseTexels && Usable(data, level + 1)) level++;
        return level;
    }

    /// <summary>A compressed texture can only begin with a level of whole blocks.</summary>
    internal static bool Usable(RuntimeTextureData data, int level) =>
        data.Format != RuntimeTextureFormat.Bc7Unorm || data.Mips[level].Width % 4 == 0 && data.Mips[level].Height % 4 == 0;

    internal void Add(AssetId id, RuntimeTextureData data, int finest, int level)
    {
        var item = new StreamedTexture(id, data, finest) { Levels = level - finest + 1, Resident = level - finest, Goal = level - finest };
        _textures.Add(id, item);
        if (item.Levels > 1) _items.Add(item); else _baseBytes += item.Bytes(0);
    }

    internal void Add(AssetId id, long bytes)
    {
        var item = new StreamedMesh(id, bytes) { Levels = 2, Resident = 1, Goal = 1 };
        _meshes.Add(id, item); _items.Add(item);
    }

    /// <summary>Remembers how fine the texture coordinates of a mesh are.</summary>
    internal void Describe(AssetId id, RuntimeMeshData data, Vector3 lowest, Vector3 highest)
    {
        double surface = 0, covered = 0;
        for (int i = 0; i + 2 < data.Indices.Count; i += 3)
        {
            RuntimeMeshVertex a = data.Vertices[(int)data.Indices[i]], b = data.Vertices[(int)data.Indices[i + 1]], c = data.Vertices[(int)data.Indices[i + 2]];
            Vector3 first = new(b.X - a.X, b.Y - a.Y, b.Z - a.Z), second = new(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
            surface += Vector3.Cross(first, second).Length();
            covered += Math.Abs((b.U - a.U) * (double)(c.V - a.V) - (c.U - a.U) * (double)(b.V - a.V));
        }
        float length = (highest - lowest).Length(), perLength = surface > 0 ? (float)Math.Sqrt(covered / surface) : 0;
        // The corners of a card do not tell how large its picture is.
        if (ViewCard.SheetPerMeter(data) is { } sheet) perLength = sheet;
        _texelNeeds[id] = length * perLength is > 0 and float share ? Math.Min(1 / share, 64) : 1;
    }

    internal void AddMaterial(int number, ReadOnlySpan<AssetId?> textures, Vector2 scale)
    {
        var items = new StreamedTexture?[textures.Length];
        for (int i = 0; i < items.Length; i++) if (textures[i] is { } id) items[i] = _textures.GetValueOrDefault(id);
        _materials[number] = (items, Math.Max(.01f, MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Y))));
    }

    internal void Pin(int material)
    {
        if (_materials.TryGetValue(material, out var entry))
            foreach (StreamedTexture? texture in entry.Textures) if (texture is not null) texture.Pinned = true;
    }

    /// <summary>Tells that the picture shows a mesh with a material on an object of this size.</summary>
    /// <param name="material">Number in the material table, or 0.</param>
    /// <param name="mesh">The mesh that the object asks for, also if a coarser one takes its place.</param>
    /// <param name="pixels">Size of the whole object on the screen.</param>
    internal void Want(AssetId mesh, int material, float pixels)
    {
        if (!(pixels > 0)) return;
        pixels = Math.Min(pixels, 16_384);
        if (_meshes.TryGetValue(mesh, out StreamedMesh? item)) item.NextSize = MathF.Max(item.NextSize, pixels);
        if (material <= 0 || !_materials.TryGetValue(material, out var entry)) return;
        float texels = pixels * _texelNeeds.GetValueOrDefault(mesh, 1) / entry.Repeats;
        foreach (StreamedTexture? texture in entry.Textures) if (texture is not null) texture.NextSize = MathF.Max(texture.NextSize, texels);
    }

    /// <summary>Call when everything in view has been named once. Null of the callbacks may be called while a frame is recorded.</summary>
    internal void Plan(Action<StreamedMesh> dropMesh)
    {
        _bias = DetailPlan.Make(_items, Budget - _baseBytes, ++_plan);
        foreach (StreamedDetail item in _items)
            if (item is StreamedMesh mesh && mesh.Resident < mesh.Goal && mesh.Loading < 0)
            {
                dropMesh(mesh); mesh.Resident = mesh.Goal; _dropped++;
                if (mesh.Size > 0) Shapes++;
            }
        Ask();
    }

    private void Ask()
    {
        _waiting = 0;
        foreach (StreamedDetail item in _items) if (DetailPlan.Needs(item, _bias)) _waiting++;
        (int most, long mostBytes) = _hurries ? (MostRequestsBehindScreen, MostRequestedBytesBehindScreen) : (MostRequests, MostRequestedBytes);
        if (_requested >= most) return;
        long resident = ResidentBytes;
        // Finer levels that are on their way have their place already. The room of coarser ones counts when they are there.
        foreach (StreamedDetail item in _items) if (item.Loading >= 0 && item.Loading < item.Resident) resident += item.Bytes(item.Loading) - item.Bytes(item.Resident);
        // First what gives memory back, then what the picture misses, then the rest.
        for (int round = 0; round < 3; round++)
            foreach (StreamedDetail item in _items)
            {
                if (item.Loading >= 0 || item.Goal == item.Resident) continue;
                int kind = item.Goal > item.Resident ? 0 : DetailPlan.Needs(item, _bias) ? 1 : 2;
                if (kind != round) continue;
                // What the first picture does not show can wait until somebody sees the picture.
                if (_hurries && kind == 2) continue;
                long bytes = item.Bytes(item.Goal), growth = bytes - item.Bytes(item.Resident);
                // Others may have to make room first. The old level goes when the new one is there.
                if (round > 0 && resident + growth > Budget) continue;
                if (_requested >= most || _requested > 0 && _requestedBytes + bytes > mostBytes) return;
                item.Loading = item.Goal;
                _requested++; _requestedBytes += bytes;
                if (growth > 0) resident += growth;
                _requests.Add(new(item, item.Goal, bytes));
            }
    }

    /// <summary>Hands over what has arrived, as far as this frame has time for it.</summary>
    /// <param name="behindScreen">Nobody sees the picture, so the uploads may take as long as they need.</param>
    internal bool Advance(Action<StreamedTexture, RuntimeTextureData, int> showTexture, Action<StreamedMesh, RuntimeMeshData> showMesh, bool behindScreen = false)
    {
        long started = Stopwatch.GetTimestamp();
        bool changed = false;
        while ((behindScreen || _graphics.UploadBytesLeft > 0) && Stopwatch.GetElapsedTime(started) < UploadTime && _results.TryDequeue(out Result result))
        {
            (StreamedDetail item, int level, long bytes) = result.Request;
            _requested--; _requestedBytes -= bytes; item.Loading = -1;
            // The catalog has read this file once already, so something is wrong with the installation.
            if (result.Failure is { } failure) ExceptionDispatchInfo.Capture(failure).Throw();
            if (item is StreamedTexture texture) showTexture(texture, result.Texture!, texture.Finest + level);
            else showMesh((StreamedMesh)item, result.Mesh!);
            if (level < item.Resident) _loaded++; else _dropped++;
            item.Resident = level;
            if (item is StreamedMesh && item.Size > 0) Shapes++;
            changed = true;
        }
        if (changed || _requested < MostRequests) Ask();
        return changed;
    }

    /// <summary>
    /// Loads everything that the last plan misses in the picture, with more threads than during a match. Gives up
    /// after some time. Only for the time behind the loading screen.
    /// </summary>
    internal void Settle(TimeSpan limit, Action<StreamedTexture, RuntimeTextureData, int> showTexture, Action<StreamedMesh, RuntimeMeshData> showMesh)
    {
        if (Settled) return;
        long started = Stopwatch.GetTimestamp();
        using var finished = new CancellationTokenSource();
        var readers = new Thread[Math.Clamp(Environment.ProcessorCount - 2, 0, MostExtraReaders)];
        _hurries = true;
        try
        {
            for (int i = 0; i < readers.Length; i++)
                (readers[i] = new(() => Read(finished.Token)) { IsBackground = true, Name = "ForgeLine First View" }).Start();
            Ask();
            while (!Settled && Stopwatch.GetElapsedTime(started) < limit)
            {
                AssetPreparationScope.ThrowIfStopped();
                // A sleep would last much longer than most files take.
                if (!Advance(showTexture, showMesh, behindScreen: true)) _arrived.Wait(5);
            }
        }
        finally
        {
            _hurries = false;
            finished.Cancel();
            foreach (Thread reader in readers) reader?.Join();
        }
    }

    /// <summary>Another number means that something in view has another shape than before.</summary>
    internal long Shapes { get; private set; }
    internal void ShadowTextureChanged() => Shapes++;
    /// <summary>False while more models for the picture are on their way.</summary>
    internal bool ShapesSettled
    {
        get
        {
            foreach (StreamedDetail item in _items) if (item is StreamedMesh && item.Size > 0 && (item.Loading >= 0 || DetailPlan.Needs(item, _bias))) return false;
            return true;
        }
    }

    internal long ResidentBytes
    {
        get
        {
            long bytes = _baseBytes;
            foreach (StreamedDetail item in _items) bytes += item.Bytes(item.Resident);
            return bytes;
        }
    }

    /// <summary>False as long as the picture misses a level that fits into the budget.</summary>
    internal bool Settled => _plan > 0 && _waiting == 0;
    internal AssetStreamingDiagnostics Diagnostics => new(Budget, ResidentBytes, _baseBytes, _waiting, _loaded, _dropped, _bias);

    private void Read(CancellationToken finished)
    {
        try
        {
            foreach (Request request in _requests.GetConsumingEnumerable(finished))
            {
                if (Volatile.Read(ref _disposed)) return;
                try
                {
                    _results.Enqueue(request.Item is StreamedTexture texture
                        ? new(request, RuntimeTextureData.FromPayload(_catalog.Read(texture.Id).Payload), null, null)
                        : new(request, null, RuntimeMeshData.FromPayload(_catalog.Read(((StreamedMesh)request.Item).Id).Payload), null));
                }
                catch (Exception exception) { _results.Enqueue(new(request, null, null, exception)); }
                if (Volatile.Read(ref _hurries)) _arrived.Release();
            }
        }
        catch (OperationCanceledException) when (finished.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Volatile.Write(ref _disposed, true);
        _requests.CompleteAdding();
        _reader.Join();
        _requests.Dispose();
        _arrived.Dispose();
        _results.Clear(); _items.Clear(); _textures.Clear(); _meshes.Clear(); _materials.Clear();
    }
}
