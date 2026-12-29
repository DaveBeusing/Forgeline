using System.Diagnostics;
using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;

namespace ForgeLine.Presentation;

// Keeps the chunks around the camera in the graphics memory. A chunk appears and disappears by blending with the next
// coarser level, which is always there. The blend is known at the corners of the chunks, so neighbors agree about it.
public sealed partial class TerrainRenderer
{
    // How large a pixel may get on the ground, in units of the size of a cell, before the mean color replaces the materials.
    private const float PixelsPerMaterial = 16;
    private const float BlendSeconds = .35f;

    // Without a budget everything is loaded at once, and nothing stays here.
    private TerrainFineTile[] _fineData;
    private long _fineDataBytes;
    private FineTile?[] _fine = [];
    private float[] _missing = [];
    private readonly List<(float Distance, int Chunk)> _wanted = [];
    private int _fineCount, _wantedCount, _capacity, _groundVersion;
    private float _materialEnd, _wantedMaterialEnd;
    private bool _blending;
    private long _followed;

    private sealed class FineTile(IGraphicsTexture surface, IGraphicsTexture control, IGraphicsTexture? work, long materialBytes)
    {
        internal readonly IGraphicsTexture Surface = surface, Control = control;
        internal readonly IGraphicsTexture? Work = work;
        internal readonly long MaterialBytes = materialBytes;
        internal long LastWanted;
        internal bool Leaving;
        internal void Dispose() { Surface.Dispose(); Control.Dispose(); Work?.Dispose(); }
    }

    private bool AllFineLoaded => _capacity >= _tiles.ChunkCount;

    private TerrainFineTile[] BuildFineTiles()
    {
        var result = new TerrainFineTile[_tiles.ChunkCount];
        // In parts, so that a cancelled match does not wait for a large map.
        const int part = 64;
        for (int first = 0; first < result.Length; first += part)
        {
            AssetPreparationScope.ThrowIfStopped();
            Parallel.For(first, Math.Min(first + part, result.Length), index => result[index] = _tiles.BuildFine(index));
        }
        return result;
    }

    private void LoadFineTiles()
    {
        _fine = new FineTile?[_tiles.ChunkCount];
        _missing = new float[(_tiles.ChunksX + 1) * (_tiles.ChunksZ + 1)];
        _capacity = _residency.Enabled ? _residency.MaximumResidentChunks : _tiles.ChunkCount;
        if (AllFineLoaded)
        {
            _wantedCount = _fine.Length;
            for (int index = 0; index < _fine.Length; index++)
            {
                AssetPreparationScope.ThrowIfStopped();
                Load(index);
            }
            _fineData = [];
            return;
        }
        Array.Fill(_missing, 1);
        foreach (TerrainFineTile tile in _fineData) _fineDataBytes += tile.Surface.Length + ControlBytes(tile) + (tile.Work?.Length ?? 0);
    }

    private static long ControlBytes(TerrainFineTile tile) => tile.Splat.Mips.Sum(static mip => (long)mip.Pixels.Length);

    private void Load(int index)
    {
        TerrainFineTile data = _fineData[index];
        long started = Stopwatch.GetTimestamp(), bytes = ControlBytes(data) + (data.Work?.Length ?? 0);
        IGraphicsTexture? surface = null, control = null;
        try
        {
            surface = _graphics.CreateTexture(TerrainTexels.Texture(data.Surface, TerrainTiles.Points));
            control = _graphics.CreateTexture(data.Splat.CreateTextureData());
            _fine[index] = new(surface, control, data.Work is { } work ? _graphics.CreateTexture(TerrainTexels.Texture(work, TerrainTiles.WorkPoints)) : null, bytes);
        }
        catch
        {
            control?.Dispose(); surface?.Dispose();
            throw;
        }
        CountSurface(data.Surface.Length);
        CountMaterial(bytes);
        _fineCount++; _uploads++;
        _uploadMilliseconds += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void Unload(int index)
    {
        FineTile tile = _fine[index]!;
        _fine[index] = null;
        tile.Dispose();
        const long surface = TerrainTiles.Points * TerrainTiles.Points * 4;
        _surfaceBytes -= surface; _surfaceEvictionBytes += surface;
        _materialBytes -= tile.MaterialBytes; _materialEvictionBytes += tile.MaterialBytes;
        _fineCount--; _evictions++;
    }

    private void FollowCamera(int maximumNewChunks)
    {
        if (AllFineLoaded) return;
        bool settle = maximumNewChunks == int.MaxValue;
        long now = Stopwatch.GetTimestamp();
        float seconds = _followed == 0 ? 0 : MathF.Min((float)Stopwatch.GetElapsedTime(_followed, now).TotalSeconds, .1f);
        _followed = now;

        FindWanted();
        // With more chunks in the picture than there is room for, the mean color begins closer to the camera.
        float end = _wanted.Count > _capacity ? _wanted[_capacity].Distance : _wantedMaterialEnd;
        _materialEnd = settle || _materialEnd == 0 ? end : float.Lerp(_materialEnd, end, 1 - MathF.Exp(-6 * seconds));
        _wantedCount = Math.Min(_wanted.Count, _capacity);

        int loaded = 0, absent = 0;
        for (int order = 0; order < _wantedCount; order++)
        {
            int index = _wanted[order].Chunk;
            if (_fine[index] is { } present)
            {
                present.LastWanted = _preparationSteps;
                if (present.Leaving) { present.Leaving = false; _blending = true; }
                continue;
            }
            if (loaded < maximumNewChunks && (_fineCount < _capacity || settle && UnloadOldest()))
            {
                Load(index);
                _fine[index]!.LastWanted = _preparationSteps;
                loaded++; _blending = true;
            }
            else absent++;
        }
        if (absent > 0) MakeRoom(Math.Min(absent, maximumNewChunks) - (_capacity - _fineCount));
        if (_blending) Blend(settle ? 1 : seconds / BlendSeconds);
    }

    // Everything next to the picture counts too: a chunk only shows its full detail once its neighbors are there.
    private void FindWanted()
    {
        _wanted.Clear();
        TerrainView view = _view!.Value;
        var margin = new Vector3(_tiles.ChunkMeters, 0, _tiles.ChunkMeters);
        for (int index = 0; index < _tiles.ChunkCount; index++)
        {
            TerrainChunk chunk = _tiles.Chunk(index);
            float distance = view.Distance(new(chunk.Bounds.Minimum.X, chunk.Bounds.Minimum.Z), _tiles.ChunkMeters);
            if (distance < _wantedMaterialEnd && _frustum.Intersects(new(chunk.Bounds.Minimum - margin, chunk.Bounds.Maximum + margin))) _wanted.Add((distance, index));
        }
        _wanted.Sort(static (a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Chunk.CompareTo(b.Chunk));
    }

    private int Oldest()
    {
        int oldest = -1;
        for (int index = 0; index < _fine.Length; index++)
            if (_fine[index] is { Leaving: false } tile && tile.LastWanted < _preparationSteps && (oldest < 0 || tile.LastWanted < _fine[oldest]!.LastWanted)) oldest = index;
        return oldest;
    }

    // Only when nothing has to stay visible: the picture is drawn after everything has settled.
    private bool UnloadOldest()
    {
        int index = Array.FindIndex(_fine, static tile => tile is { Leaving: true });
        if (index < 0) index = Oldest();
        if (index < 0) return false;
        Unload(index);
        return _blending = true;
    }

    private void MakeRoom(int count)
    {
        foreach (FineTile? tile in _fine) if (tile is { Leaving: true }) count--;
        for (; count > 0 && Oldest() is >= 0 and int index; count--)
        {
            _fine[index]!.Leaving = true;
            _blending = true;
        }
    }

    private void Blend(float step)
    {
        _blending = false;
        _groundVersion++;
        int width = _tiles.ChunksX + 1;
        for (int z = 0; z <= _tiles.ChunksZ; z++)
        for (int x = 0; x < width; x++)
        {
            bool complete = Complete(x - 1, z - 1) && Complete(x, z - 1) && Complete(x - 1, z) && Complete(x, z);
            ref float missing = ref _missing[z * width + x];
            missing = complete ? MathF.Max(0, missing - step) : MathF.Min(1, missing + step);
            _blending |= missing != (complete ? 0 : 1);
        }
        for (int index = 0; index < _fine.Length; index++)
            if (_fine[index] is { Leaving: true } && MissingAt(index % _tiles.ChunksX, index / _tiles.ChunksX) == uint.MaxValue) Unload(index);

        bool Complete(int x, int z)
        {
            if (x < 0 || z < 0 || x >= _tiles.ChunksX || z >= _tiles.ChunksZ) return true;
            return _fine[z * _tiles.ChunksX + x] is { Leaving: false };
        }
    }

    /// <summary>What the corners of a chunk still show of the next level, one byte each.</summary>
    private uint MissingAt(int x, int z)
    {
        int at = z * (_tiles.ChunksX + 1) + x, front = at + _tiles.ChunksX + 1;
        return Corner(at) | Corner(at + 1) << 8 | Corner(front) << 16 | Corner(front + 1) << 24;

        uint Corner(int index) => (uint)MathF.Round(_missing[index] * 255);
    }

    private void ReleaseFineTiles()
    {
        foreach (FineTile? tile in _fine) tile?.Dispose();
        Array.Clear(_fine);
        _fineCount = 0;
    }
}
