using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Presentation.Tests;

/// <summary>Looks at every junction and every end of a road from above.</summary>
public sealed class RoadJunctionTests
{
    private const float Reach = 14, Step = .25f;

    [Theory]
    [InlineData(SettledBattlefields.CentralDivideKey)]
    [InlineData(SettledBattlefields.SplitBasinKey)]
    [InlineData("countryside", 5)]
    [InlineData("countryside", 17, true)]
    [InlineData("town", 17)]
    [InlineData("town", 29)]
    [InlineData("countryside", 8)]
    [InlineData("desert", 3)]
    public void RoadsMeetWithClosedBordersAndNoneEndsInTheOpen(string key, ulong seed = 0, bool river = false)
    {
        var (map, terrain) = Load(key, seed, river);
        var layout = CrossingVisualLayout.Create(map, terrain);
        var axes = RoadAxes.Of(map);
        Piece[] pieces = [.. layout.Roads.Concat(layout.Approaches).Select(Piece.Of)];
        var cells = pieces.SelectMany(piece => piece.Cells().Select(cell => (cell, piece))).ToLookup(item => item.cell, item => item.piece);

        // Where the middles of at least three pieces of road come together, or one of them ends.
        var ends = new HashSet<Vector2>();
        foreach (var street in axes.Streets) { ends.Add(street.Start); ends.Add(street.End); }
        foreach (Vector2[] road in axes.Roads?.Roads ?? []) { ends.Add(road[0]); ends.Add(road[^1]); }
        if (axes.Roads is null) ends.UnionWith(map.RoadNodes.Select(node => new Vector2(node.Position.X, node.Position.Z)));
        Assert.InRange(ends.Count, 8, 5000);
        foreach (Vector2 end in ends)
        {
            Piece[] near = [.. cells[RoadAxes.Cell(end)]];
            bool covered = false;
            for (float z = -Reach; z <= Reach; z += Step)
            for (float x = -Reach; x <= Reach; x += Step)
            {
                // Away from edges that lie exactly on the grid.
                Vector2 point = end + new Vector2(x + .037f, z + .061f);
                float road = float.MinValue, border = float.MinValue;
                foreach (Piece piece in near)
                    if (piece.TryTop(point, 0, out float top)) { if (piece.Border) border = Math.Max(border, top); else road = Math.Max(road, top); }
                if (road == float.MinValue) continue;
                covered = true;
                // The outermost centimetres of a road lie under its own border.
                bool inside = near.Any(piece => !piece.Border && piece.TryTop(point, .06f, out _));
                Assert.True(!inside || border <= road, $"{key}: a border lies on the road at {point}, {border - road} m above it.");
            }
            Assert.True(covered, $"{key}: no road at {end}.");
        }

        // Every road is closed on all sides: just outside of it lies its border or another road.
        var open = new List<Vector2>();
        foreach (Piece road in pieces.Where(piece => !piece.Border))
            foreach (Vector2 outside in road.Outline(.3f))
            {
                if (ends.All(end => Vector2.Distance(end, outside) > Reach) || map.Crossings.Any(c => Vector2.Distance(new(c.Position.X, c.Position.Z), outside) < 24)) continue;
                if (outside.X < 1 || outside.Y < 1 || outside.X > map.Metadata.WidthMeters - 1 || outside.Y > map.Metadata.HeightMeters - 1) continue;
                if (!cells[RoadAxes.Cell(outside)].Any(piece => piece.TryTop(outside, -.05f, out _))) open.Add(outside);
            }
        Assert.True(open.Count == 0, $"{key}: {open.Count} open borders, such as {string.Join(' ', open.Take(40))}.");

        // What leads to no other road goes on as a worn track.
        var tracks = TerrainInfrastructureMask.TrackGround(axes).ToArray();
        foreach (var (point, way, _) in axes.OpenEnds())
            Assert.Contains(tracks, track => track.Slot == TerrainMaterialSlot.Dirt && Vector2.Distance(track.Center, point + way * 5) < 1);
        foreach (Vector2[] road in axes.Roads?.Roads ?? [])
        {
            if (Vector2.Distance(road[0], road[^1]) > 33) continue;
            Assert.False(axes.End(road[0], Vector2.Normalize(road[1] - road[0]), 12, road).Open ^ axes.End(road[^1], Vector2.Normalize(road[^2] - road[^1]), 12, road).Open,
                $"{key}: the road at {road[0]} stops at once.");
        }
    }

    [Fact]
    public void ResourcesLeaveTheRoadFree()
    {
        var map = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey).Battlefield;
        var terrain = ScenarioRegistry.Default.Resolve(SettledBattlefields.CentralDivideKey).CreateTerrain(map);
        var roads = RoadAxes.Of(map);
        int before = 0, after = 0;
        foreach (var deposit in map.Resources)
        {
            var bounds = new AxisAlignedBounds(deposit.Center - deposit.HalfExtents, deposit.Center + deposit.HalfExtents);
            var identity = new ResourceDepositFieldIdentity(map.Metadata.Key, deposit.Key);
            before += ResourceDepositFieldComposition.Create(identity, deposit.ResourceId, bounds, terrain, 24, null).Length;
            var field = ResourceDepositFieldComposition.Create(identity, deposit.ResourceId, bounds, terrain, 24, null, roads);
            Assert.NotEmpty(field);
            Assert.All(field, cluster => Assert.False(roads.Covers(new(cluster.Transform.Position.X, cluster.Transform.Position.Z), cluster.Transform.Scale.X * .4f)));
            after += field.Length;
        }
        Assert.InRange(after, before / 2, before - 1);
    }

    [Fact]
    public void ArmiesStandBesideRocks()
    {
        var recipe = new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.TownProfile };
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = 585 } } },
            new string('a', 64), TestContext.Current.CancellationToken);
        using MatchRuntime match = MatchRuntime.Create(CentralDivideScenario.CreateHeadless(MatchScenarioProfile.Gameplay, 1, composition: package.CreateComposition()) with
        {
            Participants = CentralDivideScenario.CreateDefaultParticipants(false, false)
        }, TestContext.Current.CancellationToken);
        var scenery = new ChunkDecorationSnapshot(package.GenerateDecorations(TestContext.Current.CancellationToken));
        (Vector2 Position, float Radius)[] rocks = [.. scenery.Chunks.SelectMany(chunk => chunk.Instances.Where(item => item.Classification == ScatterClassification.Rock)
            .Select(item => chunk.Transform(item))).Select(rock => (new Vector2(rock.PositionMeters.X, rock.PositionMeters.Z), MathF.Max(rock.SizeMeters.X, rock.SizeMeters.Z) * .5f))
            .Where(rock => rock.Item2 > .6f)];
        // Where the rocks lie closest together.
        Vector2 target = rocks.Select(rock => rock.Position).Where(p => p.X is > 500 and < 2500 && p.Y is > 500 and < 2500)
            .MaxBy(p => rocks.Count(rock => Vector2.Distance(rock.Position, p) < 100));
        Assert.True(Hits(null) > 0);
        Assert.Equal(0, Hits(scenery));

        int Hits(ChunkDecorationSnapshot? known)
        {
            var ground = new BattleGround(match, target, 1, known);
            return Enumerable.Range(0, 80).Select(i => ground.Scatter(i % 2 == 0, 105, 85, 5)).Count(place => rocks.Any(rock =>
                Vector2.Distance(rock.Position, new(place.X, place.Z)) < rock.Radius + 5));
        }
    }

    private static (BattlefieldDefinition, TerrainWorld) Load(string key, ulong seed, bool river)
    {
        if (seed == 0)
        {
            MatchComposition composition = ScenarioRegistry.Default.Resolve(key);
            return (composition.Battlefield, composition.CreateTerrain(composition.Battlefield));
        }
        var recipe = new GeneratedMapRecipe { SettlementProfileId = key switch { "town" => SettlementGenerator.TownProfile, "desert" => SettlementGenerator.DesertProfile, _ => SettlementGenerator.CountrysideProfile } };
        if (key == "desert") recipe = recipe with { BiomeProfileId = BiomeProfiles.Desert };
        recipe = recipe with { Terrain = recipe.Terrain with { Generation = recipe.Terrain.Generation with { Seed = seed } } };
        if (river) recipe = recipe.WithRivers(1);
        GeneratedMapPackage package = GeneratedMapCompiler.Compile(recipe, new string('a', 64), TestContext.Current.CancellationToken);
        return (package.Definition, package.CreateTerrain());
    }

    private readonly record struct Piece(bool Border, Matrix4x4 World, Matrix4x4 ToLocal, float HalfX, float Top, Vector2 Size)
    {
        internal static Piece Of(RenderInstance item)
        {
            bool border = item.InfrastructureFeature.Kind == InfrastructurePresentationKind.RoadShoulder;
            Matrix4x4 world = InfrastructurePresentationCatalog.AdjustWorldTransform(item.InfrastructureFeature, item.Transform.ToMatrix());
            Assert.True(Matrix4x4.Invert(world, out Matrix4x4 inverse));
            return new(border, world, inverse, border ? .08f : .5f, border ? -.43f : -.42f, new(item.Transform.Scale.X, item.Transform.Scale.Z));
        }

        /// <summary>The height of the top at a point that lies inside by at least the given margin.</summary>
        internal bool TryTop(Vector2 point, float margin, out float height)
        {
            Vector3 top = Vector3.Transform(new(0, Top, 0), World), normal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, World));
            height = top.Y - (normal.X * (point.X - top.X) + normal.Z * (point.Y - top.Z)) / normal.Y;
            Vector3 local = Vector3.Transform(new(point.X, height, point.Y), ToLocal);
            return MathF.Abs(local.X) <= HalfX - margin / Size.X && MathF.Abs(local.Z) <= .5f - margin / Size.Y;
        }

        internal IEnumerable<Vector2> Outline(float distance)
        {
            for (float along = -.5f; along <= .5f; along += Math.Min(.25f, 2 / Size.Y))
                foreach (float side in new[] { -1f, 1f }) yield return At(side * (HalfX + distance / Size.X), along);
            for (float across = -.5f; across <= .5f; across += .125f)
                foreach (float end in new[] { -1f, 1f }) yield return At(across, end * (.5f + distance / Size.Y));
        }

        internal HashSet<(int, int)> Cells()
        {
            var result = new HashSet<(int, int)>();
            for (int i = -4; i <= 4; i++)
            {
                Vector2 point = At(0, i * .125f);
                for (int z = -1; z <= 1; z++) for (int x = -1; x <= 1; x++) result.Add(RoadAxes.Cell(point + new Vector2(x, z) * 24));
            }
            return result;
        }

        private Vector2 At(float x, float z)
        {
            Vector3 point = Vector3.Transform(new(x, Top, z), World);
            return new(point.X, point.Z);
        }
    }
}
