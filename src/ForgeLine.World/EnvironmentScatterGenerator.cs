namespace ForgeLine.World;

/// <summary>What grows at a place, from nothing to the heart of a wood.</summary>
public enum ScatterZone : byte { Bare, Open, Line, Edge, Core, Lawn, Park, Scrub }

/// <summary>Decides where woods, parks and lawns are, instead of random fields. Real places know it.</summary>
public interface IScatterZones
{
    string Sha256 { get; }
    ScatterZone At(long xMillimeters, long zMillimeters);
}

/// <summary>Cell-owned candidates with local-priority thinning. All per-call scratch is private.</summary>
public sealed class EnvironmentScatterGenerator
{
    public const int CellSizeMillimeters = 4000;
    private readonly WorldGenerationRecipe _recipe;
    private readonly EnvironmentScatterProfile _profile;
    private readonly IEnvironmentQuery _environment;
    private readonly IScatterClearance _clearance;
    private readonly IScatterZones? _zones;
    private readonly WorldGenerationRandom _random;
    private readonly int _halo;
    private readonly long _minX, _minZ, _maxX, _maxZ;
    private readonly byte[] _header;
    // Species of one family, such as the three oaks, grow in the same places.
    private readonly ushort[] _families;

    public EnvironmentScatterGenerator(WorldGenerationRecipe recipe, EnvironmentScatterProfile profile,
        IEnvironmentQuery environment, IScatterClearance clearance, IScatterZones? zones = null)
    {
        if (zones is not null && profile?.Woods is null) throw new ArgumentException("Only a profile with woods knows zones.", nameof(zones));
        _zones = zones;
        ArgumentNullException.ThrowIfNull(recipe); ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(environment); ArgumentNullException.ThrowIfNull(clearance);
        recipe.Validate();
        _recipe = recipe; _profile = profile; _environment = environment; _clearance = clearance;
        _minX = (long)recipe.Origin.X * recipe.ChunkSizeMillimeters;
        _minZ = (long)recipe.Origin.Z * recipe.ChunkSizeMillimeters;
        _maxX = ((long)recipe.Origin.X + recipe.WidthInChunks) * recipe.ChunkSizeMillimeters;
        _maxZ = ((long)recipe.Origin.Z + recipe.HeightInChunks) * recipe.ChunkSizeMillimeters;
        if (recipe.ChunkSizeMillimeters != 256_000 || recipe.SamplesPerSide != 65 ||
            _minX < -1_000_000_000 || _minZ < -1_000_000_000 || _maxX > 1_000_000_000 || _maxZ > 1_000_000_000 ||
            clearance.Sha256 is not { Length: 64 } || !clearance.Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new ArgumentException("Unsupported scatter grid, coordinates or clearance identity.");
        _random = new(recipe);
        string[] families = [.. profile.Species.Select(static s => Family(s.AssetId)).Distinct()];
        _families = [.. profile.Species.Select(s => (ushort)Array.IndexOf(families, Family(s.AssetId)))];
        static string Family(string asset) => asset.LastIndexOf('_') is > 0 and int end ? asset[..end] : asset;
        _halo = (2 * profile.Species.Max(s => s.RadiusMillimeters) + CellSizeMillimeters - 1) / CellSizeMillimeters;
        var writer = new WorldCanonicalWriter(); writer.WriteUInt32(0x31435453); // STC1.
        writer.WriteBytes(WorldGenerationFingerprint.Gameplay(recipe, []).GetCanonicalBytes());
        profile.WriteTo(writer); writer.WriteBytes(Convert.FromHexString(clearance.Sha256));
        if (zones is not null) writer.WriteBytes(Convert.FromHexString(zones.Sha256));
        _header = writer.ToArray();
    }

    public EnvironmentScatterChunk GenerateChunk(ChunkCoordinate coordinate)
    {
        if (coordinate.X < _recipe.Origin.X || coordinate.Z < _recipe.Origin.Z ||
            (long)coordinate.X >= (long)_recipe.Origin.X + _recipe.WidthInChunks ||
            (long)coordinate.Z >= (long)_recipe.Origin.Z + _recipe.HeightInChunks)
            throw new ArgumentOutOfRangeException(nameof(coordinate));
        int side = 64 + 2 * _halo;
        long cellX = (long)coordinate.X * 64 - _halo, cellZ = (long)coordinate.Z * 64 - _halo;
        var candidates = new Candidate[side * side];
        for (int z = 0; z < side; z++) for (int x = 0; x < side; x++)
            candidates[z * side + x] = CandidateAt(cellX + x, cellZ + z);
        var accepted = new List<Candidate>();
        for (int z = _halo; z < _halo + 64; z++) for (int x = _halo; x < _halo + 64; x++)
        {
            var candidate = candidates[z * side + x];
            if (!candidate.Eligible) continue;
            bool retained = true;
            for (int nz = z - _halo; nz <= z + _halo && retained; nz++)
            for (int nx = x - _halo; nx <= x + _halo; nx++)
            {
                var other = candidates[nz * side + nx];
                if (!other.Eligible || !Precedes(other, candidate)) continue;
                long dx = other.X - candidate.X, dz = other.Z - candidate.Z;
                long distance = (long)other.Radius + candidate.Radius;
                if (_profile.Woods is { } woods && other.Dense && candidate.Dense)
                    // Undergrowth also stands below the crowns.
                    distance = distance * woods.SpacingPermille / (other.Instance.Classification == ScatterClassification.Tree &&
                        candidate.Instance.Classification == ScatterClassification.Tree ? 1000 : 1800);
                if (dx * dx + dz * dz < distance * distance) { retained = false; break; }
            }
            if (retained) accepted.Add(candidate);
        }
        int chunks = _recipe.WidthInChunks * _recipe.HeightInChunks;
        int ordinal = (coordinate.Z - _recipe.Origin.Z) * _recipe.WidthInChunks + coordinate.X - _recipe.Origin.X;
        int quota = Math.Min(_profile.MaximumInstancesPerChunk,
            _profile.MaximumTotalInstances / chunks + (ordinal < _profile.MaximumTotalInstances % chunks ? 1 : 0));
        var selected = accepted.OrderBy(c => c.Priority).ThenBy(c => c.Instance.StableId).Take(quota)
            .Select(c => c.Instance).OrderBy(i => i.StableId).ToArray();
        return new(coordinate, _profile, selected, _header);
    }

    private Candidate CandidateAt(long cx, long cz)
    {
        long x = cx * CellSizeMillimeters, z = cz * CellSizeMillimeters;
        if (x < _minX || z < _minZ || x >= _maxX || z >= _maxZ) return default;
        bool cellYard = _clearance.IsYard(x + 2000, z + 2000, 0);
        ulong random = _random.At(cellYard ? WorldGenerationDomain.Props : WorldGenerationDomain.Vegetation, new(cx, cz), streamId: 0x534301);
        x += 250 + (long)(random & 65535) % 3501; z += 250 + (long)((random >> 16) & 65535) % 3501;
        if (_profile.Woods is { } grown && !cellYard) return WoodCandidate(cx, cz, x, z, random, grown);
        int cluster = Cluster(x, z);
        if ((random >> 32) % 1000 >= (ulong)(_profile.DensityPermille * (10_000L + cluster * 55_535L / 65535) / 65535)) return default;
        if (!_environment.TrySample(x, z, out var sample)) return default;
        if (!Enum.IsDefined(sample.Surface) || sample.HeightMillimeters is < -1_000_000_000 or > 1_000_000_000 ||
            sample.TemperatureMilliCelsius is < -50_000 or > 50_000 ||
            sample.Surface is EnvironmentSurface.Natural or EnvironmentSurface.Rock && sample.Weights.Sum != 65535)
            throw new InvalidOperationException("Invalid immutable environment sample.");
        if (sample.Surface == EnvironmentSurface.Water) return default;
        bool yard = _clearance.IsYard(x, z, 0);
        if (sample.Surface == EnvironmentSurface.Built && !yard) return default;
        Span<long> weights = stackalloc long[_profile.Species.Count];
        weights.Clear();
        long sum = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            var s = _profile.Species[i];
            if (yard != (s.Classification == ScatterClassification.IndustrialProp) || sample.Slope > s.MaximumSlope ||
                sample.SoilFertility < s.MinimumSoil || sample.Moisture < s.MinimumMoisture || sample.Moisture > s.MaximumMoisture ||
                sample.TemperatureMilliCelsius < s.MinimumTemperatureMilliCelsius || sample.TemperatureMilliCelsius > s.MaximumTemperatureMilliCelsius) continue;
            long w = yard ? 1000 : ((long)s.Affinity.Forest * sample.Weights.Forest + (long)s.Affinity.Meadow * sample.Weights.Meadow +
                (long)s.Affinity.DrySlope * sample.Weights.DrySlope + (long)s.Affinity.Rock * sample.Weights.Rock +
                (long)s.Affinity.WetDepression * sample.Weights.WetDepression) / 65535;
            w = w * (s.Classification == ScatterClassification.Tree ? cluster :
                s.Classification == ScatterClassification.Shrub ? 65535 - Math.Abs(cluster - 32767) : 65535 - cluster / 2) / 65535;
            weights[i] = w; sum += w;
        }
        if (sum == 0) return default;
        return Choose(cx, cz, x, z, yard, sample, weights, sum, dense: false);
    }

    /// <summary>Takes one species by its weight and rejects the candidate if its whole footprint does not fit.</summary>
    private Candidate Choose(long cx, long cz, long x, long z, bool yard, in EnvironmentSample sample, ReadOnlySpan<long> weights, long sum, bool dense)
    {
        ulong variation = _random.At(yard ? WorldGenerationDomain.Props : WorldGenerationDomain.Vegetation,
            new(cx, cz), streamId: 0x534302);
        long pick = (long)(variation % (ulong)sum);
        int selected = 0;
        for (; selected < weights.Length - 1; selected++) { if (pick < weights[selected]) break; pick -= weights[selected]; }
        var species = _profile.Species[selected]; int radius = species.RadiusMillimeters;
        if (x - radius < _minX || z - radius < _minZ || x + radius >= _maxX || z + radius >= _maxZ ||
            // The edge of a real wood is known. Crowns reach over the path beside it.
            _clearance.IsBlocked(x, z, dense && _zones is not null ? Math.Min(radius, TrunkClearanceMillimeters) : radius) ||
            (yard ? !_clearance.IsYard(x, z, radius) : _clearance.OverlapsYard(x, z, radius))) return default;
        ushort scale = (ushort)(species.MinimumScalePermille + (variation >> 16) %
            (ulong)(species.MaximumScalePermille - species.MinimumScalePermille + 1));
        int height = checked(sample.HeightMillimeters + (int)((long)species.HeightMillimeters * scale * species.PivotHeightPermille / 1_000_000));
        ulong id = ((ulong)unchecked((uint)cz) << 32) | unchecked((uint)cx);
        static long Origin(long cell) => (cell >= 0 ? cell / 64 : (cell + 1) / 64 - 1) * 256_000;
        int localX = (int)(x - Origin(cx)), localZ = (int)(z - Origin(cz));
        var instance = new ScatterInstance(id, localX, height, localZ, (ushort)selected,
            (ushort)((variation >> 32) % 36000), scale, (byte)(218 + (variation >> 48) % 38), species.Classification);
        return new(true, x, z, radius, _random.At(yard ? WorldGenerationDomain.Props : WorldGenerationDomain.Vegetation,
            new(cx, cz), streamId: 0x534303), instance, dense);
    }

    private const int TrunkClearanceMillimeters = 1500;

    private Candidate WoodCandidate(long cx, long cz, long x, long z, ulong random, ScatterWoods woods)
    {
        if (!_environment.TrySample(x, z, out var sample) || sample.Surface is EnvironmentSurface.Water or EnvironmentSurface.Built ||
            _clearance.IsYard(x, z, 0)) return default;
        if (!Enum.IsDefined(sample.Surface) || sample.HeightMillimeters is < -1_000_000_000 or > 1_000_000_000 || sample.Weights.Sum != 65535)
            throw new InvalidOperationException("Invalid immutable environment sample.");
        long u = (3 * x + 4 * z) / 5, v = (4 * x - 3 * z) / 5;
        ScatterZone zone = _zones is { } known ? known.At(x, z) : RandomZone(x, z, u, v, sample, woods);
        if (zone == ScatterZone.Bare) return default;
        // Share of the cells that get a plant at all. The density of the map only thins the open land.
        long share = zone switch { ScatterZone.Core => 960, ScatterZone.Edge => 900, ScatterZone.Line => 850, ScatterZone.Scrub => 700, ScatterZone.Park => 420, ScatterZone.Lawn => 160, _ => _profile.DensityPermille * 300L / 1000 };
        if ((long)((random >> 32) % 1000) >= share) return default;

        Span<long> weights = stackalloc long[_profile.Species.Count];
        weights.Clear();
        long sum = 0;
        for (int i = 0; i < weights.Length; i++)
        {
            var s = _profile.Species[i];
            // Trees of a row stand right next to the road or field.
            if (zone == ScatterZone.Line && (s.Classification != ScatterClassification.Tree || !_clearance.IsBlocked(x, z, Math.Min(16_000, s.RadiusMillimeters + woods.LineWidthMillimeters)))) continue;
            if (s.Classification == ScatterClassification.IndustrialProp || sample.Slope > s.MaximumSlope ||
                sample.SoilFertility < s.MinimumSoil || sample.Moisture < s.MinimumMoisture || sample.Moisture > s.MaximumMoisture ||
                sample.TemperatureMilliCelsius < s.MinimumTemperatureMilliCelsius || sample.TemperatureMilliCelsius > s.MaximumTemperatureMilliCelsius) continue;
            long weight = ((long)s.Affinity.Forest * (zone == ScatterZone.Open ? sample.Weights.Forest : Math.Max(sample.Weights.Forest, (ushort)32_768)) +
                (long)s.Affinity.Meadow * sample.Weights.Meadow + (long)s.Affinity.DrySlope * sample.Weights.DrySlope +
                (long)s.Affinity.Rock * sample.Weights.Rock + (long)s.Affinity.WetDepression * sample.Weights.WetDepression) / 65535;
            if (s.Classification is ScatterClassification.Tree or ScatterClassification.Shrub)
            {
                // Each family has places where it prevails and is rare elsewhere, so a wood is mixed, but not evenly.
                long prevails = Noise(u, v, 136_000, 0x534320UL + _families[i]);
                weight = weight * (4_000 + prevails * prevails / 65_535) / 65_535;
            }
            weight = weight * ZoneShare(zone, s.Classification) / 100;
            weights[i] = weight; sum += weight;
        }
        if (sum == 0) return default;
        return Choose(cx, cz, x, z, false, sample, weights, sum, dense: zone is ScatterZone.Line or ScatterZone.Edge or ScatterZone.Core or ScatterZone.Scrub);
    }

    private ScatterZone RandomZone(long x, long z, long u, long v, in EnvironmentSample sample, ScatterWoods woods)
    {
        // Large shapes with a ragged outline. Forest soil moves the outline outwards, meadow, rock and steep ground move it inwards.
        // The fields are turned against the map axes, because their own grid would show in long straight edges.
        long field = (Noise(u, v, woods.PeriodMillimeters, 0x534310) * 7L + Noise(v, u, woods.PeriodMillimeters / 3, 0x534311) * 3L +
            Noise(x, z, woods.PeriodMillimeters / 12, 0x534314) * 2L) / 12 +
            (sample.Weights.Forest - 26_000L) / 6 - (sample.Weights.Meadow + sample.Weights.Rock) / 12 - Math.Max(0, sample.Slope - 9_000) / 2;
        long depth = field - woods.Threshold;
        ScatterZone zone = depth <= 0 ? ScatterZone.Open : depth < woods.EdgeWidth ? ScatterZone.Edge : ScatterZone.Core;
        if (zone == ScatterZone.Core)
        {
            // A clearing has its own bushy edge.
            int open = Noise(u, v, woods.ClearingPeriodMillimeters, 0x534312) - woods.ClearingThreshold;
            if (open > 0) zone = open > woods.EdgeWidth / 2 ? ScatterZone.Open : ScatterZone.Edge;
        }
        if (zone == ScatterZone.Open && woods.LineWidthMillimeters > 0 && Noise(u, v, woods.PeriodMillimeters / 2, 0x534313) > woods.LineThreshold) zone = ScatterZone.Line;
        return zone;
    }

    private static long ZoneShare(ScatterZone zone, ScatterClassification kind) => (zone, kind) switch
    {
        (ScatterZone.Core, ScatterClassification.Tree) => 100, (ScatterZone.Core, ScatterClassification.Shrub) => 16, (ScatterZone.Core, _) => 6,
        (ScatterZone.Edge, ScatterClassification.Tree) => 45, (ScatterZone.Edge, ScatterClassification.Shrub) => 320, (ScatterZone.Edge, _) => 20,
        (ScatterZone.Park, ScatterClassification.Tree) => 8, (ScatterZone.Park, ScatterClassification.Shrub) => 14,
        (ScatterZone.Lawn, ScatterClassification.Tree) => 0, (ScatterZone.Lawn, ScatterClassification.Shrub) => 1,
        (ScatterZone.Scrub, ScatterClassification.Tree) => 2, (ScatterZone.Scrub, ScatterClassification.Shrub) => 320, (ScatterZone.Scrub, _) => 40,
        (ScatterZone.Open, ScatterClassification.Tree) => 5, (ScatterZone.Open, ScatterClassification.Shrub) => 30,
        _ => 100
    };

    private int Cluster(long x, long z) => Noise(x, z, _profile.ClusterPeriodMillimeters, 0x534304);

    /// <summary>Smooth random field from 0 to 65535.</summary>
    private int Noise(long x, long z, int period, ulong stream)
    {
        static (long Cell, long T) Split(long value, int divisor)
        {
            long cell = value / divisor, rem = value % divisor;
            if (rem < 0) { cell--; rem += divisor; }
            long t = rem * 65535 / divisor;
            return (cell, t * t * (3 * 65535 - 2 * t) / (65535L * 65535));
        }
        var a = Split(x, period); var b = Split(z, period);
        long At(long px, long pz) => (long)(_random.At(WorldGenerationDomain.Vegetation, new(px, pz), streamId: stream) >> 48);
        static long Lerp(long l, long r, long t) => (l * (65535 - t) + r * t) / 65535;
        int noise = (int)Lerp(Lerp(At(a.Cell, b.Cell), At(a.Cell + 1, b.Cell), a.T),
            Lerp(At(a.Cell, b.Cell + 1), At(a.Cell + 1, b.Cell + 1), a.T), b.T);
        return (int)Math.Clamp((noise - 12000) * 65535L / 45000, 0, 65535);
    }

    private static bool Precedes(Candidate a, Candidate b)
    {
        static int Layer(ScatterClassification c) => c switch
        { ScatterClassification.Tree => 0, ScatterClassification.Rock or ScatterClassification.IndustrialProp => 1, ScatterClassification.Shrub => 2, _ => 3 };
        int comparison = Layer(a.Instance.Classification).CompareTo(Layer(b.Instance.Classification));
        return comparison < 0 || comparison == 0 && (a.Priority < b.Priority ||
            a.Priority == b.Priority && a.Instance.StableId < b.Instance.StableId);
    }

    private readonly record struct Candidate(bool Eligible, long X, long Z, int Radius, ulong Priority, ScatterInstance Instance, bool Dense = false);
}
