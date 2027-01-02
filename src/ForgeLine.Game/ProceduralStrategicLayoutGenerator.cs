using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Navigation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Offline two-player placement with bounded search and the existing qualification gates.</summary>
public static partial class ProceduralStrategicLayoutGenerator
{
    public const string GeographyProfile = "geography.strategic.two-player.v1";
    public const string RulesProfile = "rules.directorate.strategic.v1";
    /// <summary>Amounts that fit the size of the map, and contested resources in <see cref="DepositPlan">fields</see> with room for a depot and defences.</summary>
    public const string FieldRulesProfile = "rules.directorate.strategic.v2";
    public const int MaximumAttempts = 8;
    /// <summary>Flat country is a choice of the player, so generated maps need less relief than drawn ones.</summary>
    internal const float MinimumReliefMeters = 4;
    private static readonly ResourceId[] Vital = [ResourceIds.FerrousOre, ResourceIds.Volatiles, ResourceIds.Silicates];
    private static readonly double[] Quantities = [5500, 3500, 4000];
    private static readonly double[] Rates = [7.5, 5, 5.5];
    private static readonly NavigationMovementClass[] Movements =
        [NavigationMovementClass.Infantry, NavigationMovementClass.Wheeled, NavigationMovementClass.Tracked];
    private static readonly (int X, int Z)[] Offsets =
        (from z in Enumerable.Range(-8, 17) from x in Enumerable.Range(-8, 17)
         orderby x * x + z * z, z, x select (x * 16, z * 16)).ToArray();

    public static ProceduralStrategicLayoutResult Generate(TerrainWorld terrain, WorldGenerationRecipe recipe,
        int maximumAttempts = MaximumAttempts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumAttempts, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumAttempts, MaximumAttempts);
        cancellationToken.ThrowIfCancellationRequested();
        var attempts = new List<StrategicLayoutAttempt>();
        string? invalid = ValidateInput(terrain, recipe);
        if (invalid is not null)
            return new(null, [new(0, "InvalidInput", invalid)]);
        var random = new WorldGenerationRandom(recipe);
        // A river takes away much of the room, so more tries fail. Maps without a river keep their number of tries and with it their result.
        int tries = IsWatered(recipe.GeographyProfileId) ? maximumAttempts * 2 : maximumAttempts;
        DepositPlan? plan = recipe.RulesProfileId == FieldRulesProfile ? DepositPlan.For(terrain.WorldBounds.Maximum.X) : null;
        if (plan is not null) tries = maximumAttempts * 4;
        for (int attempt = 0; attempt < tries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                int rivers = RiversOf(recipe.GeographyProfileId);
                var water = HasCoast(recipe.GeographyProfileId) ? CoastPlanner.Create(terrain, random, attempt) : rivers == 0 ? null : RiverPlanner.Create(terrain, random, rivers, attempt);
                var ground = water?.Terrain ?? terrain;
                bool corners = HasCornerStarts(recipe.GeographyProfileId);
                var map = water is null && !IsTurned(recipe.GeographyProfileId) ? Place(terrain, random, plan, recipe.GeographyProfileId == LargeGeographyProfile, attempt, cancellationToken)
                    : Connect(ground, WithFields(PlaceTurned(ground, random, plan, water ?? new([], ground, [], []), corners, attempt, cancellationToken), ground, plan, water, cancellationToken), MaximumLargeRoadNodes, cancellationToken, water);
                BattlefieldValidator.ValidateDefinition(map);
                var geography = BattlefieldOperationalGeographyValidator.Validate(map, ground, minimumReliefMeters: MinimumReliefMeters);
                var audit = StrategicMapAudit.Analyze(map, ground, cancellationToken: cancellationToken);
                // Generated layouts have no implicit warning exceptions or asymmetry waivers.
                if (FindUnaccepted(map, audit) is { } first)
                    throw new LayoutRejectedException("AuditRejected", first.Id + ": " + first.Message);
                if (FindRiverFault(map, ground, audit) is { } fault) throw new LayoutRejectedException("RiverRejected", fault);
                if (FindCoastFault(map, ground) is { } blocked) throw new LayoutRejectedException("CoastRejected", blocked);
                if (plan is not null && FindFieldFault(map, audit) is { } unfair) throw new LayoutRejectedException("FieldRejected", unfair);
                var mask = Reserve(map, ground);
                var fingerprint = Fingerprint(recipe, ground, map, mask);
                return new(new(map, ground, mask, fingerprint, audit, geography, attempt + 1), attempts);
            }
            catch (LayoutRejectedException error)
            {
                attempts.Add(new(attempt + 1, error.Code, error.Message));
            }
            catch (InvalidOperationException error)
            {
                attempts.Add(new(attempt + 1, "QualificationRejected", error.Message[..Math.Min(1024, error.Message.Length)]));
            }
        }
        return new(null, attempts);
    }

    private static string? ValidateInput(TerrainWorld terrain, WorldGenerationRecipe recipe)
    {
        if (recipe.GetValidationError() is { } error) return error.Code + ": " + error.Message;
        bool turned = IsTurned(recipe.GeographyProfileId);
        bool large = recipe.GeographyProfileId == LargeGeographyProfile || turned && recipe.WidthInChunks > StandardSideInChunks;
        if (!large && !turned && recipe.GeographyProfileId != GeographyProfile || recipe.RulesProfileId is not (RulesProfile or FieldRulesProfile))
            return "Unavailable strategic geography or rules profile.";
        if (HasCoast(recipe.GeographyProfileId) && recipe.RulesProfileId != FieldRulesProfile) return "A map with a coast needs resource fields.";
        var bounds = terrain.WorldBounds;
        float size = recipe.ChunkSizeMillimeters / 1000f;
        if (recipe.Origin != new ChunkCoordinate(0, 0) || bounds.Minimum.X != 0 || bounds.Minimum.Z != 0 ||
            bounds.Maximum.X != recipe.WidthInChunks * size || bounds.Maximum.Z != recipe.HeightInChunks * size ||
            size != terrain.Settings.ChunkSizeMeters || recipe.SamplesPerSide != terrain.Settings.HeightSamplesPerSide ||
            !large && (bounds.Maximum.X is < 2048 or > 4096 || bounds.Maximum.Z is < 2048 or > 4096) ||
            large && (bounds.Maximum.X is <= 4096 or > 8192 || bounds.Maximum.Z is <= 4096 or > 8192) ||
            size % 16 != 0 || terrain.Chunks.Count != recipe.WidthInChunks * recipe.HeightInChunks ||
            terrain.Chunks.Any(c => c.Heightfield.SamplesPerSide != recipe.SamplesPerSide))
            return large ? "Version 2 requires a complete zero-origin rectangle above 4096 and up to 8192 m matching the recipe and a 16 m navigation lattice."
                : "Version 1 requires a complete zero-origin 2048..4096 m rectangle matching the recipe and a 16 m navigation lattice.";
        return null;
    }

    private static BattlefieldDefinition Place(TerrainWorld terrain, WorldGenerationRandom random, DepositPlan? plan, bool large, int attempt,
        CancellationToken cancellationToken)
    {
        var placement = large ? PlaceLarge(terrain, random, plan, attempt, cancellationToken) : PlaceStandard(terrain, random, plan, attempt, cancellationToken);
        return Connect(terrain, WithFields(placement, terrain, plan, null, cancellationToken), large || plan is not null ? MaximumLargeRoadNodes : 2048, cancellationToken);
    }

    /// <summary>Starts, deposits and sites before the roads. A corridor names a site on each side by its index.</summary>
    private sealed record Placement(BattlefieldStartPosition[] Starts, List<BattlefieldResourceDepositDefinition> Resources,
        List<BattlefieldSiteDefinition> Sites, (int West, int East)[] Corridors);

    private static Placement PlaceStandard(TerrainWorld terrain, WorldGenerationRandom random, DepositPlan? plan, int attempt,
        CancellationToken cancellationToken)
    {
        float width = terrain.WorldBounds.Maximum.X;
        float height = terrain.WorldBounds.Maximum.Z;
        ulong draw = random.At(WorldGenerationDomain.Geography, new(0, 0), (ulong)attempt, 1);
        // Maps with fields try more places for the bases, and keep the same one for both sides.
        float shift = plan is null ? ((int)(draw % 9) - 4) * 16 : ((int)(draw % 25) - 12) * 16;
        float inward = plan is null ? 0 : (int)(draw / 25 % 9) * 16 - 64;
        var used = new List<AxisAlignedBounds>();
        Vector3 Position(float x, float z, float radius, string label) => Nearest(x, z, radius, Offsets) ??
            throw new LayoutRejectedException("PlacementExhausted", label + ": no clear low-slope footprint in 289 candidates.");
        Vector3? Nearest(float x, float z, float radius, (int X, int Z)[] offsets)
        {
            foreach (var offset in offsets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                float px = MathF.Floor((x + offset.X) / 16) * 16 + 8;
                float pz = MathF.Floor((z + offset.Z) / 16) * 16 + 8;
                var area = Bounds(px, pz, radius);
                if (area.Minimum.X < 16 || area.Minimum.Z < 16 || area.Maximum.X >= width - 16 ||
                    area.Maximum.Z >= height - 16 || used.Any(b => Overlap(b, area)) || !IsSuitableConstructionFootprint(terrain, area)) continue;
                if (!terrain.TrySampleHeight(px, pz, out float y)) continue;
                used.Add(area);
                return new Vector3(px, y, pz);
            }
            return null;
        }
        Vector3 Deposit(int side, Vector3 yard, int type) => new(yard.X + (side == 0 ? 224 : -224), 0, yard.Z + (type - 1) * 160);
        // A yard that has its three deposits close by.
        (Vector3 Yard, Vector3[] Deposits) Base(int side, float x, float z)
        {
            foreach (var offset in WideOffsets)
            {
                int before = used.Count;
                if (Nearest(x + offset.X, z + offset.Z, 128, [(0, 0)]) is { } yard)
                {
                    Vector3[] found = [.. Enumerable.Range(0, 3).Select(type => Deposit(side, yard, type)).Select(at => Nearest(at.X, at.Z, 48, CloseOffsets)).OfType<Vector3>()];
                    if (found.Length == 3) return (yard, found);
                }
                used.RemoveRange(before, used.Count - before);
            }
            throw new LayoutRejectedException("PlacementExhausted", "start: no clear yard with three deposits.");
        }
        var starts = new BattlefieldStartPosition[2];
        var resources = new List<BattlefieldResourceDepositDefinition>();
        var sites = new List<BattlefieldSiteDefinition>();
        for (int side = 0; side < 2; side++)
        {
            float x = side == 0 ? width * .17f : width * .83f;
            x += side == 0 ? inward : -inward;
            (Vector3 Yard, Vector3[] Deposits)? home = plan is null ? null : Base(side, x, height * .5f + shift);
            var p = home?.Yard ?? Position(x, height * .5f + shift, 128, "start");
            float coreX = p.X + (side == 0 ? 48 : -48);
            terrain.TrySampleHeight(coreX, p.Z, out float coreY);
            starts[side] = new(new PlayerId((ulong)side + 1), p, new(coreX, coreY, p.Z), Bounds(p.X, p.Z, 128));
            for (int type = 0; type < 3; type++)
            {
                var wish = Deposit(side, p, type);
                var center = home?.Deposits[type] ?? Position(wish.X, wish.Z, 48, "local resource");
                resources.Add(new(Key("local", side, type), Vital[type], center, new(42, 4, 42),
                    plan?.Quantity(type) ?? Quantities[type], Rates[type], false));
            }
            for (int kind = 0; kind < 3; kind++)
            {
                float siteX = width * (side == 0 ? .3f : .7f);
                float siteZ = height * (kind == 0 ? .25f : kind == 1 ? .75f : .5f) + shift;
                var center = Position(siteX, siteZ, 96, "strategic site");
                string key = Key("site", side, kind);
                sites.Add(new(key, key, (BattlefieldSiteKind)(kind + 1), center, Bounds(center.X, center.Z, 96)));
            }
        }
        for (int row = 0; row < (plan is null ? 2 : 0); row++)
            for (int type = 0; type < 3; type++)
            {
                var center = Position(width * .5f + (type - 1) * 176,
                    height * (row == 0 ? .25f : .75f) + shift, 48, "contested resource");
                resources.Add(new(Key("contested", row, type), Vital[type], center, new(42, 4, 42),
                    Quantities[type] * 2, Rates[type] * 1.3, true));
            }
        return new(starts, resources, sites, [(0, 3), (1, 4)]);
    }

    /// <summary>Draws the roads between the starts and sites, and refuses a layout without independent ways.</summary>
    private static BattlefieldDefinition Connect(TerrainWorld terrain, Placement placement, int maximumRoadNodes, CancellationToken cancellationToken,
        RiverPlan? water = null)
    {
        var (starts, resources, sites, corridors) = placement;
        float width = terrain.WorldBounds.Maximum.X;
        float height = terrain.WorldBounds.Maximum.Z;
        AxisAlignedBounds[] obstacles = [.. resources.Select(r => DepositObstacle(r)), .. water?.Blockers ?? []];
        BattlefieldCrossingDefinition[] crossings = [.. water?.Crossings.Select(c => ToDefinition(c, terrain, water.Rivers.Length)) ?? []];
        // Roads never touch the water outside of their crossings.
        var world = NavigationWorld.Build(terrain, [.. obstacles, .. crossings.Select(c => c.PassageBounds)],
            new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });
        var finder = new HierarchicalPathfinder(world, maximumFallbackExpandedNodes: world.Grid.CellCount);
        var nodes = new Dictionary<NavigationCellCoordinate, BattlefieldRoadNodeDefinition>();
        var edges = new Dictionary<string, BattlefieldRoadEdgeDefinition>(StringComparer.Ordinal);
        world.Grid.TryWorldToCell(starts[0].Position, out var westStart);
        world.Grid.TryWorldToCell(starts[1].Position, out var eastStart);
        string Node(NavigationCellCoordinate cell)
        {
            if (!nodes.TryGetValue(cell, out var node))
            {
                string key = cell == westStart ? "west.start" : cell == eastStart ? "east.start" : Key("road", cell.X, cell.Z);
                node = new(key, world.Grid.GetCellCenter(cell));
                nodes.Add(cell, node);
            }
            return node.Key;
        }
        List<string> Route(Vector3 from, Vector3 to)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NavigationPath? path = null;
            foreach (var movement in Movements)
            {
                var result = finder.FindPath(from, to, NavigationCapabilities.For(movement), projectBlockedEndpoints: false);
                if (!result.Succeeded) throw new LayoutRejectedException("RouteRejected", movement + ": " + result.FailureReason);
                if (movement == NavigationMovementClass.Wheeled) path = result.Path;
            }
            var keys = new List<string>();
            var cells = ExpandRoadCells(path!.RefinedCells, world.Grid);
            for (int i = 0; i < cells.Count; i++)
            {
                string current = Node(cells[i]);
                if (i == 0) continue;
                string previous = Node(cells[i - 1]);
                string key = string.CompareOrdinal(previous, current) < 0 ? previous + ".to." + current : current + ".to." + previous;
                edges.TryAdd(key, new(key, previous, current, Vector3.Distance(nodes[cells[i - 1]].Position,
                    nodes[cells[i]].Position), 120));
                keys.Add(key);
            }
            if (nodes.Count > maximumRoadNodes || edges.Count > 8192)
                throw new LayoutRejectedException("TopologyBudget", "Road graph exceeds bounded map topology.");
            return keys;
        }
        // A field gets a road to the nearest one that its own bank has.
        void Spur(Vector3 field)
        {
            var tried = new List<Vector3>();
            foreach (var node in nodes.Values.OrderBy(n => Vector3.DistanceSquared(n.Position, field)).ThenBy(n => n.Key, StringComparer.Ordinal).ToArray())
            {
                if (tried.Exists(other => Vector3.Distance(other, node.Position) < 256)) continue;
                try { Route(field, node.Position); return; }
                catch (LayoutRejectedException error) when (error.Code == "RouteRejected" && tried.Count < 8) { tried.Add(node.Position); }
            }
        }
        // Separated waypoints create cycles. All cell intersections share one actual node.
        var cuts = new List<string>();
        List<string> Corridor(Vector3 west, Vector3 east, int row)
        {
            if (water is null) return Route(west, east);
            var keys = new List<string>();
            var from = west;
            foreach (var crossing in water.Crossings.Where(c => c.Row == row).OrderBy(c => c.X))
            {
                var near = new Vector3(crossing.X - RiverPlanner.HalfCrossing, 0, crossing.Z);
                var far = near with { X = crossing.X + RiverPlanner.HalfCrossing };
                keys.AddRange(Route(from, near));
                world.Grid.TryWorldToCell(near, out var nearCell);
                world.Grid.TryWorldToCell(far, out var farCell);
                string source = Node(nearCell), destination = Node(farCell), key = EdgeKey(crossing);
                edges.Add(key, new(key, source, destination, Vector3.Distance(nodes[nearCell].Position, nodes[farCell].Position), 120));
                keys.Add(key);
                from = far;
            }
            keys.AddRange(Route(from, east));
            return keys;
        }
        for (int row = 0; row < corridors.Length; row++)
        {
            var (westSite, eastSite) = corridors[row];
            var west = sites[westSite].Position;
            var east = sites[eastSite].Position;
            Route(starts[0].Position, west);
            var corridor = Corridor(west, east, row);
            cuts.Add(corridor.OrderBy(key => MathF.Abs(nodes.Values.First(n => n.Key == edges[key].SourceNodeKey).Position.X - width / 2))
                .ThenBy(key => key, StringComparer.Ordinal).First());
            Route(east, starts[1].Position);
        }
        foreach (var site in sites)
            if (!IsField(site)) Route(starts[site.Position.X < width / 2 ? 0 : 1].Position, site.Position);
        foreach (var site in sites)
            if (IsField(site)) Spur(site.Position);
        // A harbour needs trucks.
        foreach (var place in water?.Coast?.Places ?? [])
            if (place.Shore == CoastShore.Harbour) Spur(place.Position with { Z = water!.Coast!.ToZ(water.Coast.ReachAt(place.Position.X) + 72) });
        ValidateAlternatives(terrain, starts, nodes.Values.ToArray(), edges.Values.ToArray(), obstacles, cuts, cancellationToken);
        // Junctions are shared road cells. No invented bridge/ford is declared on arbitrary landforms.
        var visual = new BattlefieldTerrainVisualDefinition("strategic.production.v1",
            BattlefieldTerrainControlEncoding.RgbaFourLayer, 4, 33,
            ["material.world.terrain.grass_ground", "material.world.terrain.dirt", "material.world.terrain.rock", "material.world.terrain.gravel"]);
        return new(new("battlefield.generated.strategic", "Generated Strategic Battlefield", width, height, 2), starts,
            resources.ToArray(), [], sites.ToArray(), nodes.Values.OrderBy(n => n.Key, StringComparer.Ordinal).ToArray(),
            edges.Values.OrderBy(e => e.Key, StringComparer.Ordinal).ToArray(), crossings,
            starts.Select(s => new BattlefieldObjectiveDefinition(Key("objective", (int)s.Player.Value, 0), s.Player, s.CommandCorePosition)).ToArray(),
            obstacles, visual) { Rivers = water?.Rivers ?? [], Coast = water?.Coast };
    }

    /// <summary>Checks the 16 m footprint lattice against the six-degree placement limit.</summary>
    public static bool IsSuitableConstructionFootprint(ITerrainQuery terrain, AxisAlignedBounds area)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        if (!float.IsFinite(area.Minimum.X) || !float.IsFinite(area.Minimum.Z) ||
            !float.IsFinite(area.Maximum.X) || !float.IsFinite(area.Maximum.Z) ||
            area.Maximum.X <= area.Minimum.X || area.Maximum.Z <= area.Minimum.Z ||
            area.Minimum.X < terrain.WorldBounds.Minimum.X || area.Minimum.Z < terrain.WorldBounds.Minimum.Z ||
            area.Maximum.X >= terrain.WorldBounds.Maximum.X || area.Maximum.Z >= terrain.WorldBounds.Maximum.Z ||
            area.Maximum.X - area.Minimum.X > 256 || area.Maximum.Z - area.Minimum.Z > 256)
            return false;
        for (float z = area.Minimum.Z; z <= area.Maximum.Z; z += 16)
            for (float x = area.Minimum.X; x <= area.Maximum.X; x += 16)
                if (!terrain.TrySampleHeight(x, z, out float h) || !float.IsFinite(h) ||
                    !terrain.TrySampleNormal(x, z, out var normal) || !float.IsFinite(normal.Y) || normal.Y < .9945219f)
                    return false; // six-degree placement policy; gameplay still owns actual building validation.
        return true;
    }

    private static List<NavigationCellCoordinate> ExpandRoadCells(IReadOnlyList<NavigationCellCoordinate> compressed,
        NavigationGrid grid)
    {
        var result = new List<NavigationCellCoordinate>();
        var capabilities = NavigationCapabilities.For(NavigationMovementClass.Wheeled);
        void Add(NavigationCellCoordinate cell)
        {
            if (!grid.IsTraversable(cell, capabilities))
                throw new LayoutRejectedException("RoadRasterRejected", "A road raster cell is not traversable.");
            if (result.Count >= grid.CellCount)
                throw new LayoutRejectedException("RoadRasterBudget", "Road raster exceeds the navigation cell budget.");
            result.Add(cell);
        }
        if (compressed.Count == 0)
            throw new LayoutRejectedException("RoadRasterRejected", "Navigation returned an empty route.");
        Add(compressed[0]);
        for (int i = 1; i < compressed.Count; i++)
        {
            var from = compressed[i - 1];
            var to = compressed[i];
            int dx = to.X - from.X;
            int dz = to.Z - from.Z;
            if (dx != 0 && dz != 0 && Math.Abs(dx) != Math.Abs(dz))
                throw new LayoutRejectedException("RoadRasterRejected", "Unsupported non-collinear compressed route segment.");
            int length = Math.Max(Math.Abs(dx), Math.Abs(dz));
            for (int step = 0; step < length; step++)
            {
                // LocalPathSearch compresses collinear eight-neighbor steps. Expand them without another search.
                // Orthogonal road links turn diagonal intersections into real shared lattice nodes.
                var next = new NavigationCellCoordinate(from.X + Math.Sign(dx), from.Z + Math.Sign(dz));
                if (dx != 0 && dz != 0) Add(new(next.X, from.Z));
                Add(next);
                from = next;
            }
        }
        return result;
    }

    private static void ValidateAlternatives(TerrainWorld terrain, BattlefieldStartPosition[] starts,
        BattlefieldRoadNodeDefinition[] nodes, BattlefieldRoadEdgeDefinition[] edges, AxisAlignedBounds[] obstacles,
        List<string> cuts, CancellationToken cancellationToken)
    {
        var byKey = nodes.ToDictionary(n => n.Key, StringComparer.Ordinal);
        var cutEdges = cuts.Select(key => edges.First(e => e.Key == key)).ToArray();
        var rows = cutEdges.Select(edge => byKey[edge.SourceNodeKey].Position.Z).Order().ToArray();
        if (cutEdges.Length < 2 || Enumerable.Range(1, rows.Length - 1).Any(i => rows[i] - rows[i - 1] < terrain.WorldBounds.Maximum.Z / (cutEdges.Length + 2)))
            throw new LayoutRejectedException("NoIndependentCorridors", "Northern and southern road corridors do not remain separated.");
        var links = edges.SelectMany(edge => new[] { (From: edge.SourceNodeKey, To: edge.DestinationNodeKey, edge.Key), (From: edge.DestinationNodeKey, To: edge.SourceNodeKey, edge.Key) })
            .ToLookup(link => link.From, StringComparer.Ordinal);
        foreach (var cut in cutEdges)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var visited = new HashSet<string>(StringComparer.Ordinal) { "west.start" };
            var queue = new Queue<string>();
            queue.Enqueue("west.start");
            while (queue.TryDequeue(out var current))
                foreach (var link in links[current])
                    if (link.Key != cut.Key && visited.Add(link.To)) queue.Enqueue(link.To);
            if (!visited.Contains("east.start"))
                throw new LayoutRejectedException("NoAlternateRoad", "Removing a central corridor edge disconnects the logistics graph.");
            var point = byKey[cut.SourceNodeKey].Position;
            var alternate = NavigationWorld.Build(terrain, obstacles.Append(Bounds(point.X, point.Z, 8)),
                new NavigationGridSettings { CellSizeMeters = 16, StaticObstacleClearanceMeters = .5f });
            var finder = new HierarchicalPathfinder(alternate, maximumFallbackExpandedNodes: alternate.Grid.CellCount);
            foreach (var movement in Movements)
                if (!finder.FindPath(starts[0].Position, starts[1].Position, NavigationCapabilities.For(movement),
                    projectBlockedEndpoints: false).Succeeded)
                    throw new LayoutRejectedException("NoAlternateNavigation", "A central corridor cut disconnects " + movement + ".");
        }
    }

    private static StrategicReservationMask Reserve(BattlefieldDefinition map, TerrainWorld terrain)
    {
        var grid = NavigationWorld.Build(terrain, map.StaticNavigationObstacles,
            new NavigationGridSettings { CellSizeMeters = 16 }).Grid;
        var cells = new StrategicReservation[grid.CellCount];
        var areas = map.Starts.Select(s => (s.BuildArea, StrategicReservation.Construction))
            .Concat(map.Sites.Select(s => (s.BuildArea, StrategicReservation.Construction)))
            .Concat(map.Resources.Select(r => (Bounds(r.Center.X, r.Center.Z, 114), StrategicReservation.Resource | StrategicReservation.Construction)))
            .Concat(map.RoadNodes.Select(n => (Bounds(n.Position.X, n.Position.Z, 16), StrategicReservation.Traffic)))
            .Concat(map.Crossings.Select(c => (c.PassageBounds, StrategicReservation.Traffic)))
            .ToArray();
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                var coordinate = new NavigationCellCoordinate(x, z);
                var bounds = grid.GetCellBounds(coordinate);
                StrategicReservation flags = grid.IsTraversable(coordinate, NavigationCapabilities.For(NavigationMovementClass.Wheeled))
                    ? StrategicReservation.None : StrategicReservation.Obstacle;
                foreach (var area in areas)
                    if (Overlap(bounds, area.Item1)) flags |= area.Item2;
                // Nothing grows on the beach and in shallow water.
                if (map.Coast?.Inland(bounds.Center.X, bounds.Center.Z) is < 28) flags |= StrategicReservation.Obstacle;
                cells[z * grid.Width + x] = flags;
            }
        return new(grid.Width, grid.Height, cells);
    }

    private static WorldGenerationFingerprint Fingerprint(WorldGenerationRecipe recipe, TerrainWorld terrain,
        BattlefieldDefinition map, StrategicReservationMask mask)
    {
        var writer = new WorldCanonicalWriter();
        // Payload schema 1: exact finite IEEE-754 bits in little endian, ordered arrays with counts.
        void Float(float v) => writer.WriteInt32(BitConverter.SingleToInt32Bits(v));
        void Point(Vector3 p) { Float(p.X); Float(p.Y); Float(p.Z); }
        void Area(AxisAlignedBounds b) { Point(b.Minimum); Point(b.Maximum); }
        void Double(double v) => writer.WriteInt64(BitConverter.DoubleToInt64Bits(v));
        writer.WriteInt32(map.MapRevision); Float(map.Metadata.WidthMeters); Float(map.Metadata.HeightMeters);
        writer.WriteInt32(map.Starts.Count);
        foreach (var s in map.Starts) { writer.WriteUInt64(s.Player.Value); Point(s.Position); Point(s.CommandCorePosition); Area(s.BuildArea); }
        writer.WriteInt32(map.Resources.Count);
        foreach (var r in map.Resources)
        { writer.WriteIdentifier(r.Key); writer.WriteUInt32(r.ResourceId.Value); Point(r.Center); Point(r.HalfExtents); Double(r.TotalQuantity); Double(r.ExtractionRatePerSecond); writer.WriteUInt32(r.Contested ? 1u : 0u); }
        writer.WriteInt32(map.Sites.Count);
        foreach (var s in map.Sites) { writer.WriteIdentifier(s.Key); writer.WriteUInt32((uint)s.Kind); Point(s.Position); Area(s.BuildArea); }
        writer.WriteInt32(map.RoadNodes.Count);
        foreach (var n in map.RoadNodes) { writer.WriteIdentifier(n.Key); Point(n.Position); }
        writer.WriteInt32(map.RoadEdges.Count);
        foreach (var e in map.RoadEdges)
        { writer.WriteIdentifier(e.Key); writer.WriteIdentifier(e.SourceNodeKey); writer.WriteIdentifier(e.DestinationNodeKey); Double(e.BaseCost); Double(e.CapacityPerSecond); }
        writer.WriteInt32(map.StaticNavigationObstacles.Count);
        foreach (var b in map.StaticNavigationObstacles) Area(b);
        if (map.Rivers.Count > 0)
        {
            writer.WriteInt32(map.Crossings.Count);
            foreach (var c in map.Crossings)
            { writer.WriteIdentifier(c.Key); Point(c.Position); Area(c.PassageBounds); writer.WriteIdentifier(c.LogisticsEdgeKey); writer.WriteUInt32(c.RestorationTicks); }
            writer.WriteInt32(map.Rivers.Count);
            foreach (var river in map.Rivers)
            {
                writer.WriteIdentifier(river.Key); writer.WriteInt32(river.Points.Count);
                foreach (var p in river.Points) { Float(p.X); Float(p.Z); Float(p.WidthMeters); Float(p.DepthMeters); }
            }
        }
        // The ground already contains the bed and the shore.
        if (map.Coast is { } coast)
        {
            writer.WriteIdentifier(coast.Key); Float(coast.LevelMeters); writer.WriteUInt32(coast.South ? 1u : 0u);
            writer.WriteInt32(coast.Stretches.Count);
            foreach (var stretch in coast.Stretches) { writer.WriteUInt32((uint)stretch.Shore); Float(stretch.FromMeters); Float(stretch.ToMeters); }
        }
        writer.WriteInt32(mask.Width); writer.WriteInt32(mask.Height);
        for (int z = 0; z < mask.Height; z++) for (int x = 0; x < mask.Width; x++) writer.WriteUInt32((uint)mask.GetCell(x, z));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] bytes = new byte[4];
        foreach (var chunk in terrain.Chunks)
        {
            foreach (int value in new[] { chunk.Coordinate.X, chunk.Coordinate.Z, chunk.Heightfield.SamplesPerSide })
            { BinaryPrimitives.WriteInt32LittleEndian(bytes, value); hash.AppendData(bytes); }
            for (int z = 0; z < chunk.Heightfield.SamplesPerSide; z++)
                for (int x = 0; x < chunk.Heightfield.SamplesPerSide; x++)
                { BinaryPrimitives.WriteInt32LittleEndian(bytes, BitConverter.SingleToInt32Bits(chunk.Heightfield.GetHeight(x, z))); hash.AppendData(bytes); }
        }
        writer.WriteBytes(hash.GetHashAndReset());
        byte[] payload = writer.ToArray();
        var records = new List<WorldGenerationContent>();
        for (int start = 0; start < payload.Length; start += WorldGenerationContent.MaximumPayloadBytes)
            records.Add(new(new(0, 0), 0x534c0001, 1, (ulong)records.Count,
                payload.AsSpan(start, Math.Min(WorldGenerationContent.MaximumPayloadBytes, payload.Length - start))));
        return WorldGenerationFingerprint.Gameplay(recipe, records);
    }

    private static string Key(string kind, int x, int z) =>
        string.Create(CultureInfo.InvariantCulture, $"{kind}.{x}.{z}");
    /// <summary>Nobody drives across a deposit.</summary>
    internal static AxisAlignedBounds DepositObstacle(in BattlefieldResourceDepositDefinition deposit) => Bounds(deposit.Center.X, deposit.Center.Z, 44);
    private static AxisAlignedBounds Bounds(float x, float z, float radius) =>
        new(new(x - radius, -64, z - radius), new(x + radius, 128, z + radius));
    private static bool Overlap(AxisAlignedBounds a, AxisAlignedBounds b) =>
        a.Minimum.X <= b.Maximum.X && a.Maximum.X >= b.Minimum.X && a.Minimum.Z <= b.Maximum.Z && a.Maximum.Z >= b.Minimum.Z;

    private sealed class LayoutRejectedException(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }
}
