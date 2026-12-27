using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using ForgeLine.Assets;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// The same units of both sides on four grounds, to check how well they stand out without a selection ring.
/// They stand in a real match on Central Divide, so owner marks and symbols are the ones a player sees.
/// </summary>
internal static class UnitContrastReferenceScene
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IncludeFields = true };

    /// <summary>One line per side and ground, in this order.</summary>
    internal static readonly UnitId[] Units =
        [UnitIds.MainBattleTank, UnitIds.ScoutVehicle, UnitIds.MobileArtillery, UnitIds.CargoTruck, UnitIds.RifleSquad];

    internal static readonly TerrainMaterialSlot[] Grounds =
        [TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Rock, TerrainMaterialSlot.Concrete];

    private static readonly Vector2 Field = new(56, 34);
    private static readonly Vector3 Target = new(312, 0, 1224);
    private const float UnitSpacing = 10, SideSpacing = 13;

    internal static VisualReferenceScene Create(RuntimeAssetCatalog? assets)
    {
        using var match = new ConveyorReferenceScene.Session(assets);
        var definitions = match.Match.Services.UnitDefinitions;
        for (int ground = 0; ground < Grounds.Length; ground++)
        for (int side = 0; side < 2; side++)
        for (int unit = 0; unit < Units.Length; unit++)
        {
            UnitDefinition definition = definitions[Units[unit]];
            Vector2 middle = Center(ground);
            Vector3 position = match.Ground(new(middle.X + (unit - (Units.Length - 1) * .5f) * UnitSpacing, 0,
                middle.Y + (side - .5f) * SideSpacing));
            match.Match.UnitFactory.Create(definition, position + Vector3.UnitY * definition.Movement.HeightOffset,
                new PlayerId((ulong)side + 1));
        }
        // Long enough for the units to see each other, too short for a fight.
        match.Run(3);
        PresentationSnapshot snapshot = match.Capture();
        Vector3 target = match.Ground(Target);
        string fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            kind = VisualReferenceSceneKind.UnitContrast, version = 1, target, instances = snapshot.Instances.ToArray()
        }, JsonOptions)));
        return new(VisualReferenceSceneKind.UnitContrast, target, snapshot, default, fingerprint)
        {
            // An empty overlay keeps the reference selection rings away.
            Overlay = new(new DebugDraw { Enabled = true }, default, StrategicOverlayMode.None)
        };
    }

    /// <summary>Lays the four grounds side by side under the units.</summary>
    internal static TerrainPresentationProfile TerrainProfile(TerrainPresentationProfile original) =>
        new(original.Materials, Grounds.Select((slot, index) =>
            new TerrainBlendRegion(slot, Center(index), Field * .5f, 2, Strength: 1)).ToArray());

    /// <summary>Compares the vehicles in a finished picture with the ground below them. Squads are too thin for it.</summary>
    internal static UnitContrast[] Measure(PresentationSnapshot snapshot, ReadOnlySpan<byte> rgba, RtsCamera camera, int width, int height)
    {
        var units = new List<(string, AxisAlignedBounds)>();
        foreach (RenderInstance instance in snapshot.Instances)
        {
            if (!instance.UnitFeature.IsSpecified || instance.UnitFeature.Unit == UnitIds.RifleSquad) continue;
            Vector2 place = new(instance.Transform.Position.X, instance.Transform.Position.Z);
            for (int ground = 0; ground < Grounds.Length; ground++)
            {
                Vector2 distance = Vector2.Abs(place - Center(ground));
                if (distance.X <= Field.X / 2 && distance.Y <= Field.Y / 2)
                    units.Add((Grounds[ground].ToString(), PresentationBounds.ResolveAxisAlignedBounds(instance)));
            }
        }
        // The resource bar with its messages, and the map.
        return UnitContrastMeasurement.Measure(rgba, width, height, camera.GetMatrices(width, height).ViewProjection, units,
            [(width * 35 / 100, 0, width, height * 12 / 100), (width * 87 / 100, height * 78 / 100, width, height)]);
    }

    private static Vector2 Center(int ground) => new(Target.X + (ground % 2 - .5f) * Field.X, Target.Z + (ground / 2 - .5f) * Field.Y);
}
