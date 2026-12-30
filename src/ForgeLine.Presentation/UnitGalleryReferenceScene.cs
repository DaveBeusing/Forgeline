using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Every unit of the game side by side on even ground, each with its wreck behind it. New units appear on their own.
/// Captures from near and from far show the detail levels.
/// </summary>
internal static class UnitGalleryReferenceScene
{
    private const float ColumnMeters = 12, WreckMeters = 11, RowMeters = 25;
    private static readonly Vector3 Target = new(312, 0, 1224);
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var match = new ConveyorReferenceScene.Session(assets);
        EntityRegistry entities = match.Match.Simulation.Entities;
        UnitDefinition[] units = [.. match.Match.Services.UnitDefinitions.Definitions.OrderBy(static unit => unit.Id)];
        // About as wide as the picture.
        int columns = Math.Min(units.Length, (int)MathF.Ceiling(MathF.Sqrt(units.Length * 3f)));
        int rows = (units.Length + columns - 1) / columns;
        for (int i = 0; i < units.Length; i++)
        {
            Vector2 place = new(Target.X + (i % columns - (columns - 1) * .5f) * ColumnMeters,
                Target.Z + (i / columns - (rows - 1) * .5f) * RowMeters + WreckMeters * .5f);
            Unit(units[i], place);
            EntityId broken = Unit(units[i], place - Vector2.UnitY * WreckMeters);
            // What a destroyed unit leaves behind in a battle.
            EntityId wreck = entities.CreateEntity();
            entities.AddComponent(wreck, entities.GetComponent<WorldTransform>(broken));
            entities.AddComponent(wreck, entities.GetComponent<VisualIdentity>(broken));
            entities.AddComponent(wreck, new UnitWreckPresentationIdentity(units[i].Id, units[i].Faction) { SourceEntity = broken });
            match.Match.Services.SpatialIndex.Remove(broken);
            entities.DestroyEntity(broken);
        }
        match.Run(3);
        PresentationSnapshot last = match.Capture();
        // Without the flash and smoke of new wrecks, which would hide them.
        PresentationSnapshot snapshot = new(last.Tick, last.TickDuration, last.SimulationEntityCount,
            [.. last.Instances.ToArray().Where(static instance => !instance.VfxFeature.IsSpecified)], last.Intelligence, last.SessionId,
            last.PlayerExperience, playerActions: last.PlayerActions, vfxMetrics: last.VfxMetrics, strategicOverlay: last.StrategicOverlay)
        { ChunkDecorations = last.ChunkDecorations, DecalMetrics = last.DecalMetrics };
        Vector3 target = match.Ground(Target);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.UnitGallery, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.UnitGallery, target, snapshot, default, fingerprint)
        {
            // An empty overlay keeps the reference selection rings away.
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };

        EntityId Unit(UnitDefinition unit, Vector2 place) => match.Match.UnitFactory.Create(unit,
            match.Ground(new(place.X, 0, place.Y)) + Vector3.UnitY * unit.Movement.HeightOffset, new PlayerId(1));
    }
}
