using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class SimpleInstanceRenderer
{
    // Sizes on the screen, in reference pixels, below which a plant uses its next level.
    private static readonly float[] ForestLevelPixels = [420, 165, 58];

    // Only immutable names are shared. Resource lookup and part output remain block-local.
    private readonly ConcurrentDictionary<string, string[]> _forestMeshes = new(StringComparer.Ordinal);

    /// <summary>Level between 0 and 3 and how much of the next level is already visible.</summary>
    internal static (int Level, float NextShare) SelectForestLevel(float diameter, float diameterScale, ulong stableId) =>
        SceneryDetail.Choose(ForestLevelPixels, diameter, diameterScale, stableId);

    private string[] ForestMeshNames(string asset) => _forestMeshes.GetOrAdd(asset, static name =>
    {
        var names = new string[ForestCatalog.Levels];
        names[0] = name;
        for (int level = 1; level < names.Length; level++) names[level] = name + "_lod" + level.ToString(CultureInfo.InvariantCulture);
        return names;
    });

    private sealed partial class SelectionBlock
    {
        private bool ResolveForest(in DecorationRenderMetadata decoration, float diameter, int views, ref SelectedLook look)
        {
            string[] names = Owner.ForestMeshNames(decoration.MeshAssetId!);
            Span<int> meshes = stackalloc int[ForestCatalog.Levels];
            for (int level = 0; level < meshes.Length; level++)
            {
                int mesh = FindMesh(names[level]);
                // Stumps have no fourth view and retain their last real mesh.
                meshes[level] = mesh >= 0 ? mesh : level > 0 ? meshes[level - 1] : -1;
            }
            int leaves = FindMaterial(ForestCatalog.MaterialFor(decoration.Season, card: false)), pictures = FindMaterial(ForestCatalog.MaterialFor(decoration.Season, card: true));
            // The last mesh of a stump stays one.
            if (meshes[^1] == meshes[^2]) pictures = leaves;
            if (_unresolved || meshes[0] < 0) return false;
            (int selected, float share) = SelectForestLevel(diameter, Owner._lodDiameterScale, decoration.StableId);
            look.Forest = true;
            look.ForestLevel = selected;
            look.Mesh = meshes[selected];
            look.Material = selected == ForestCatalog.CardLevel ? pictures : leaves;
            look.CardMaterial = pictures;
            if (share > 0 && meshes[selected + 1] != look.Mesh) { look.FadeMesh = meshes[selected + 1]; look.FadeShare = share; }
            look.ShadowMesh = meshes[Math.Max(selected, 2)];
            CountLod(views, selected);
            return true;
        }

        private void AddForest(in Matrix4x4 transform, in Matrix4x4 place, in SelectedLook look, in PartSource source, int mainViews)
        {
            int visible = source.Views & mainViews, shadows = source.Views & ~mainViews;
            if (visible != 0)
            {
                PartSource part = source with { Views = (byte)visible };
                // The pictures of a card do not follow the wind.
                if (look.ForestLevel == ForestCatalog.CardLevel) part.Moves = false;
                if (look.FadeMesh < 0) AddPart(transform, place, look.Mesh, -1, part);
                else
                {
                    float stays = 1 - look.FadeShare;
                    AddPart(transform, place, look.Mesh, -1, part with { Color = part.Color with { W = LevelFade.Coming(stays) } });
                    AddPart(transform, place, look.FadeMesh, -1, part with
                    {
                        Color = part.Color with { W = LevelFade.Going(stays) },
                        Material = look.ForestLevel + 1 == ForestCatalog.CardLevel ? look.CardMaterial : part.Material,
                        Moves = part.Moves && look.ForestLevel + 1 != ForestCatalog.CardLevel
                    });
                }
            }
            if (shadows != 0) AddPart(transform, place, look.ShadowMesh, -1, source with { Views = (byte)shadows, Moves = false });
        }
    }
}
