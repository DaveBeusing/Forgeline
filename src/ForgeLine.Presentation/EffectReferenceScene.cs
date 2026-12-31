using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Game;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <summary>Frozen authored workload; real production/event extraction is qualified separately.</summary>
internal static class EffectReferenceScene
{
    private static readonly JsonSerializerOptions FingerprintOptions = new() { IncludeFields = true };
    public static VisualReferenceScene Create(VisualReferenceSceneKind kind, ForgeLine.World.TerrainWorld terrain,
        bool includeHiddenEnemy, RuntimeAssetCatalog? assets)
    {
        var original = VisualReferenceScene.Create(VisualReferenceSceneKind.IndustrialBase, terrain, includeHiddenEnemy, assets);
        var instances = original.Snapshot.Instances.ToArray().ToList();
        uint identity = 0xC000_0000;
        if (kind == VisualReferenceSceneKind.IndustrialEffects)
        {
            foreach (var instance in original.Snapshot.Instances)
                if (IndustrialEffectPreset.TryResolve(instance.BuildingFeature, true, out var preset))
                    Add(preset.Effect, preset.ResolveAnchor(instance.BuildingFeature, instance.Transform, assets), instance.Entity, true);
        }
        else
        {
            VfxEffectKind[] kinds = [VfxEffectKind.ExplosionBuilding, VfxEffectKind.DestructionSmokePlume,
                VfxEffectKind.DestructionDustCloud, VfxEffectKind.DestructionSparkEmission];
            for (int i = 0; i < 1024; i++)
            {
                Vector3 point = original.Target + new Vector3((i % 32 - 15.5f) * 4, 1, (i / 32 - 15.5f) * 4);
                if (terrain.TrySampleHeight(point.X, point.Z, out float height)) point.Y = height + 1;
                Add(kinds[i % kinds.Length], point, new EntityId(identity++, 1), i % kinds.Length != 0);
            }
        }
        var pool = new DecalPool();
        var scratch = new RenderInstance[pool.MaximumPublished];
        for (int i = 0; i < 64; i++)
        {
            Vector3 point = original.Target + new Vector3((i % 8 - 3.5f) * 12, 0, (i / 8 - 3.5f) * 12);
            if (terrain.TrySampleHeight(point.X, point.Z, out float height)) point.Y = height + .06f;
            DecalKind mark = i % 2 == 0 ? DecalKind.TireTrack : DecalKind.TrackedVehicle;
            pool.TrySpawn(new(mark, DecalSurface.Ground, new(point, Quaternion.Identity, new(6, 1, 6))), original.Snapshot.Tick, out _);
        }
        GroundMarkField marks = CreateLongBattle(terrain, original.Target);
        int published = pool.CopyVisibleTo(scratch, original.Snapshot.Tick, new VisibleFootprints());
        for (int i = 0; i < published; i++) instances.Add(scratch[i]);
        var source = original.Snapshot;
        var snapshot = new PresentationSnapshot(source.Tick, source.TickDuration, source.SimulationEntityCount, instances.ToArray(),
            source.Intelligence, source.SessionId, source.PlayerExperience, playerActions: source.PlayerActions,
            vfxMetrics: source.VfxMetrics, strategicOverlay: source.StrategicOverlay) { DecalMetrics = pool.Metrics, GroundMarks = marks.Capture() with { Tracks = CreateLongDrive(terrain, original.Target).Capture() } };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { version = 2, kind, original.Target, instances }, FingerprintOptions)));
        return original with { Kind = kind, Snapshot = snapshot, Fingerprint = fingerprint };

        void Add(VfxEffectKind effect, Vector3 position, EntityId owner, bool continuous)
        {
            var definition = VfxPresentationCatalog.Get(effect);
            instances.Add(new(new EntityId(identity++, 1), new(position, Quaternion.Identity, definition.BaseScale), new(1),
                RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)effect,
                VfxFeature: new(effect, ((ulong)owner.Generation << 32) | owner.Index, owner.Generation, continuous, SpawnedAtTick: original.Snapshot.Tick.Value)));
        }
    }

    /// <summary>
    /// Impacts of a 45-minute match around one contested place: about one artillery hit every three seconds,
    /// tank fire in between and 60 burnt vehicles. Fixed arithmetic keeps the scene identical in every run.
    /// </summary>
    internal static GroundMarkField CreateLongBattle(ForgeLine.World.TerrainWorld terrain, Vector3 center)
    {
        var field = new GroundMarkField();
        uint state = 0x9E37_79B9;
        for (int i = 0; i < 1_800; i++)
        {
            // Two fronts, denser toward their middle.
            float along = (Next() + Next() + Next() - 1.5f) * 260, across = (Next() + Next() - 1) * 70 + (i % 2 == 0 ? -45 : 45);
            Vector3 position = center + new Vector3((along + across) * .7071f, 0, (across - along) * .7071f);
            if (!terrain.TrySampleHeight(position.X, position.Z, out position.Y) || !terrain.TrySampleNormal(position.X, position.Z, out Vector3 normal)) continue;
            field.Add(i % 30 == 0 ? new(GroundMarkKind.Scorch, position, Vector3.Normalize(normal), 5.5f, .9f)
                : i % 2 == 0 ? new(GroundMarkKind.Crater, position, Vector3.Normalize(normal), 5, .95f)
                : new(GroundMarkKind.Scorch, position, Vector3.Normalize(normal), 2.2f, .7f));
        }
        return field;

        float Next()
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return (state & 0xFFFF) / 65535f;
        }
    }

    /// <summary>The tracks of the same match: columns that drove to the front and tanks that turned there.</summary>
    internal static GroundTrackField CreateLongDrive(ForgeLine.World.TerrainWorld terrain, Vector3 center)
    {
        var field = new GroundTrackField();
        UnitId[] units = [DirectorateContent.UnitIds.MainBattleTank, DirectorateContent.UnitIds.LightTank, DirectorateContent.UnitIds.MobileArtillery];
        for (int i = 0; i < 90; i++)
        {
            float turn = i * 2.4f;
            Vector2 place = new Vector2(center.X, center.Z) + new Vector2(MathF.Cos(turn), MathF.Sin(turn)) * (40 + i * 2.6f);
            float heading = i % 3 == 0 ? turn + 1.3f : .8f + i % 7 * .06f;
            for (int step = 0; step < 40; step++)
            {
                heading += .07f * MathF.Sin(step * .31f + i);
                Vector2 next = place + new Vector2(MathF.Cos(heading), MathF.Sin(heading)) * 4.5f;
                if (!terrain.TrySampleHeight(next.X, next.Y, out _)) break;
                field.Add(place, next, 1.25f, units[i % units.Length]);
                place = next;
            }
        }
        return field;
    }

    private sealed class VisibleFootprints : IDecalVisibility
    {
        public bool IsGroundVisible(Vector3 position) => true;
        public bool TryGetReceiver(EntityId receiver, out RenderTransform transform) { transform = default; return false; }
    }
}
