using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Assets;

namespace ForgeLine.Presentation;

/// <summary>
/// Where the shots of the soldiers leave their weapons. A shot starts with the first pose of its clip, which is always
/// the same, so every skin is read and posed once, before the match begins.
/// </summary>
internal sealed class InfantryMuzzles
{
    private const string Muzzle = "weapon_muzzle";
    private static readonly ConditionalWeakTable<RuntimeAssetCatalog, InfantryMuzzles> Known = new();
    private readonly Dictionary<string, Vector3> _places = new(StringComparer.Ordinal);

    private InfantryMuzzles(RuntimeAssetCatalog assets)
    {
        foreach (UnitPresentationDefinition unit in UnitPresentationCatalog.All)
        {
            if (assets.TryGet(AssetId.Parse(unit.MeshAssetId), out RuntimeAssetRecord? record) && record?.SkinReference is { } skin &&
                record.Sockets.Any(static socket => socket.Name == Muzzle) && !_places.ContainsKey(skin) && Find(assets, skin) is { } place)
                _places.Add(skin, place);
        }
    }

    internal static InfantryMuzzles Of(RuntimeAssetCatalog assets) => Known.GetValue(assets, static catalog => new(catalog));

    /// <summary>The place in the space of the unscaled model.</summary>
    internal Vector3 this[string skin] => _places.TryGetValue(skin, out Vector3 place) ? place
        : throw new InvalidDataException("Infantry skin has no clip for its shot.");

    private static Vector3? Find(RuntimeAssetCatalog assets, string skinId)
    {
        RuntimeAssetRecord record = assets.Get(AssetId.Parse(skinId));
        RuntimeSkinData skin = RuntimeSkinData.FromPayload(assets.Read(AssetId.Parse(skinId)).Payload);
        // A launcher is not fired from the hip: its muzzle is where the soldier holds it on his shoulder.
        string shot = skin.Joints[skin.Sockets.Single(static socket => socket.Name == Muzzle).Joint].Name.EndsWith("_launcher", StringComparison.Ordinal) ? "launcher_aim" : "fire";
        var palette = new Matrix4x4[RuntimeSkinData.MaximumJoints];
        foreach (string clipId in record.AnimationReferences)
        {
            RuntimeAnimationData clip = RuntimeAnimationData.FromPayload(assets.Read(AssetId.Parse(clipId)).Payload);
            if (clip.Name != shot) continue;
            skin.Evaluate(clip, skin.Bind(clip), 0, palette);
            return skin.SocketPosition(Muzzle, palette);
        }
        return null;
    }
}
