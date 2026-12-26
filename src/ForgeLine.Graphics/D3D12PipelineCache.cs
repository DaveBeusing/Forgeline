using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SharpGen.Runtime;
using Vortice.Direct3D12;

namespace ForgeLine.Graphics;

/// <summary>
/// Keeps finished pipelines in a file, so that the driver translates each shader only once per computer. The file belongs
/// to one adapter, driver and set of shaders. Safe to use from several threads.
/// </summary>
internal sealed unsafe class D3D12PipelineCache : IDisposable
{
    private const int KeptFiles = 4;
    private readonly Lock _writing = new();
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly string _path;
    private ID3D12PipelineLibrary? _library;
    // The library reads from these bytes for as long as it lives.
    private void* _content;
    private int _loaded;
    private bool _changed;

    private D3D12PipelineCache(string path) => _path = path;

    /// <summary>Pipelines taken from the file.</summary>
    internal int LoadedCount => Volatile.Read(ref _loaded);

    /// <summary>Null when the driver offers no library. A file that cannot be used is replaced.</summary>
    internal static D3D12PipelineCache? Open(ID3D12Device device, string directory, string identity)
    {
        using ID3D12Device1? extended = device.QueryInterfaceOrNull<ID3D12Device1>();
        if (extended is null) return null;
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
        var cache = new D3D12PipelineCache(Path.Combine(directory, name + ".pipelines"));
        ReadOnlySpan<byte> stored = Read(cache._path);
        if (!stored.IsEmpty && cache.TryCreateLibrary(extended, stored)) return cache;
        if (cache.TryCreateLibrary(extended, default)) return cache;
        cache.Dispose();
        return null;
    }

    internal ID3D12PipelineState Create(ID3D12Device device, string name, GraphicsPipelineStateDescription description) =>
        Create(name, library => library.LoadGraphicsPipeline(name, description), () => device.CreateGraphicsPipelineState(description));

    internal ID3D12PipelineState Create(ID3D12Device device, string name, ComputePipelineStateDescription description) =>
        Create(name, library => library.LoadComputePipeline(name, description), () => device.CreateComputePipelineState(description));

    private ID3D12PipelineState Create(string name, Func<ID3D12PipelineLibrary, ID3D12PipelineState> load, Func<ID3D12PipelineState> create)
    {
        if (_library is not { } library) return create();
        try
        {
            ID3D12PipelineState loaded = load(library);
            Interlocked.Increment(ref _loaded);
            return loaded;
        }
        catch (SharpGenException) { }
        ID3D12PipelineState created = create();
        lock (_writing)
        {
            if (_names.Add(name))
            {
                try
                {
                    library.StorePipeline(name, created);
                    _changed = true;
                }
                catch (SharpGenException) { }
            }
        }
        return created;
    }

    /// <summary>Writes new pipelines to the file. Failing to do so only costs time at the next start.</summary>
    internal void Save()
    {
        byte[] content;
        lock (_writing)
        {
            if (!_changed || _library is null) return;
            _changed = false;
            try
            {
                content = new byte[checked((int)(nuint)_library.SerializedSize)];
                fixed (byte* target = content) _library.Serialize((nint)target, new PointerUSize((nuint)content.Length));
            }
            catch (SharpGenException) { return; }
        }
        try
        {
            string directory = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(directory);
            // Two running games never see a half-written file.
            string temporary = $"{_path}.{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}.tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(SHA256.HashData(content));
                stream.Write(content);
            }
            File.Move(temporary, _path, overwrite: true);
            foreach (FileInfo old in new DirectoryInfo(directory).GetFiles("*.pipelines")
                .OrderByDescending(static file => file.LastWriteTimeUtc).Skip(KeptFiles)) old.Delete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[graphics:pipeline-cache-not-saved] {exception.Message}");
        }
    }

    public void Dispose()
    {
        _library?.Dispose();
        _library = null;
        NativeMemory.Free(_content);
        _content = null;
    }

    private bool TryCreateLibrary(ID3D12Device1 device, ReadOnlySpan<byte> content)
    {
        if (!content.IsEmpty)
        {
            _content = NativeMemory.Alloc((nuint)content.Length);
            content.CopyTo(new Span<byte>(_content, content.Length));
        }
        try
        {
            if (device.CreatePipelineLibrary(new Span<byte>(_content, content.Length), out ID3D12PipelineLibrary? library).Success)
            {
                _library = library;
                return true;
            }
        }
        catch (SharpGenException) { }
        NativeMemory.Free(_content);
        _content = null;
        return false;
    }

    private static ReadOnlySpan<byte> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            ReadOnlySpan<byte> file = File.ReadAllBytes(path);
            if (file.Length <= SHA256.HashSizeInBytes) return default;
            ReadOnlySpan<byte> content = file[SHA256.HashSizeInBytes..];
            return SHA256.HashData(content).AsSpan().SequenceEqual(file[..SHA256.HashSizeInBytes]) ? content : default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }
}
