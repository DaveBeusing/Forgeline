using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Additional functional samples on the canonical open field. Never used as an identical performance input.</summary>
internal static class WeaponEffectsReferenceScene
{
    internal const int Version = 1;
    private static readonly JsonSerializerOptions FingerprintOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        VisualReferenceScene original = BattleReferenceScene.Create(VisualReferenceSceneKind.BattleOpenField, assets);
        PresentationSnapshot source = original.Snapshot;
        List<RenderInstance> instances = [.. source.Instances.ToArray()];
        // Initial scenario actors can be far from this authored battle. Attach examples to the nearest real visible battle actors.
        RenderInstance[] units = [.. instances.Where(x => x.UnitFeature.IsSpecified && !x.UnitFeature.IsWreck)
            .OrderBy(x => Vector3.DistanceSquared(x.Transform.Position, original.Target)).ThenBy(x => x.Entity.Index)];
        uint identity = 0xE547_0000;
        foreach (var family in new[]
        {
            (UnitIds.RifleSquad, DirectorateContent.WeaponIds.Rifle),
            (UnitIds.ScoutVehicle, DirectorateContent.WeaponIds.ScoutAutocannon),
            (UnitIds.MainBattleTank, DirectorateContent.WeaponIds.MainBattleCannon),
            (UnitIds.MobileArtillery, DirectorateContent.WeaponIds.MobileArtillery)
        })
        {
            RenderInstance unit = units.First(x => x.UnitFeature.Unit == family.Item1);
            Vector3 muzzle = MuzzlePosition(unit, assets);
            Add(VfxPresentationCatalog.ResolveMuzzle(family.Item2), muzzle, unit.Transform.Rotation);
            Add(VfxEffectKind.EjectedCasing, muzzle, unit.Transform.Rotation);
            if (family.Item1 == UnitIds.RifleSquad || family.Item1 == UnitIds.ScoutVehicle)
            {
                Vector3 forward = Vector3.Transform(Vector3.UnitZ, unit.Transform.Rotation);
                VfxEffectKind tracer = VfxPresentationCatalog.ResolveProjectile(family.Item2);
                float spacing = family.Item1 == UnitIds.RifleSquad ? 14 : 8;
                float length = family.Item1 == UnitIds.RifleSquad ? 4.5f : 3;
                for (int i = 0; i < 2; i++)
                    Add(tracer, muzzle + forward * (i * spacing + length * .5f), unit.Transform.Rotation,
                        VfxPresentationCatalog.Get(tracer).BaseScale with { Z = length });
            }
        }
        RenderInstance[] tanks = [.. units.Where(x => x.UnitFeature.Unit == UnitIds.MainBattleTank).Take(2)];
        Add(VfxEffectKind.ArmorRicochet, tanks[0].Transform.Position + Vector3.UnitY, Quaternion.Identity);
        Add(VfxEffectKind.ArmorPenetration, tanks[1].Transform.Position + Vector3.UnitY, Quaternion.Identity);
        int index = 0;
        foreach (ImpactSurface surface in Enum.GetValues<ImpactSurface>())
        {
            Vector3 position = original.Target + new Vector3((index % 4 - 1.5f) * 7, 0, (index / 4 - .5f) * 8);
            if (original.Map!.Terrain.TrySampleHeight(position.X, position.Z, out float height)) position.Y = height + .3f;
            Add(ImpactSurfaces.Effect(surface), position, Quaternion.Identity);
            index++;
        }
        var snapshot = new PresentationSnapshot(source.Tick, source.TickDuration, source.SimulationEntityCount, instances.ToArray(),
            source.Intelligence, source.SessionId, source.PlayerExperience, playerActions: source.PlayerActions,
            vfxMetrics: source.VfxMetrics, strategicOverlay: source.StrategicOverlay)
        { ChunkDecorations = source.ChunkDecorations, SettlementDamage = source.SettlementDamage, SceneryBreaks = source.SceneryBreaks,
            DecalMetrics = source.DecalMetrics, GroundMarks = source.GroundMarks };
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Version, BaseScene = original.Fingerprint, Effects = instances.Where(x => x.Entity.Index >= 0xE547_0000).ToArray() },
            FingerprintOptions)));
        return original with { Kind = VisualReferenceSceneKind.WeaponEffectsGalleryV1, Snapshot = snapshot, Fingerprint = fingerprint };

        void Add(VfxEffectKind kind, Vector3 position, Quaternion rotation, Vector3? scale = null)
        {
            EntityId entity = new(identity++, 1);
            instances.Add(new(entity, new(position, rotation, scale ?? VfxPresentationCatalog.Get(kind).BaseScale), new(1),
                RenderMaterialHandle.Default, RenderVisibilityMask.World, (uint)kind,
                VfxFeature: new(kind, ((ulong)entity.Generation << 32) | entity.Index, 1, false, source.Tick.Value - 1)));
        }
    }

    private static Vector3 MuzzlePosition(in RenderInstance unit, RuntimeAssetCatalog? assets)
    {
        Vector3 local = new(0, 1.4f, 2);
        if (assets is not null && UnitPresentationCatalog.TryGet(unit.UnitFeature.Unit, out var model) &&
            assets.TryGet(AssetId.Parse(model.MeshAssetId), out var mesh) && mesh is not null)
            foreach (var socket in mesh.Sockets)
                if (socket.Name == "weapon_muzzle") { local = new(socket.X, socket.Y, socket.Z); break; }
        return unit.Transform.Position + Vector3.Transform(local * unit.Transform.Scale, unit.Transform.Rotation);
    }
}
