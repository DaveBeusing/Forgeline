using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class SimpleInstanceRenderer
{
    // Sizes on the screen, in reference pixels, below which a plant uses its next level.
    private static readonly float[] ForestLevelPixels = [420, 165, 58];
    // Around such a size both levels are drawn, and each one covers a part of the pixels.
    private const float ForestFadeBand = .1f;

    private readonly Dictionary<string, string[]> _forestMeshes = new(StringComparer.Ordinal);
    // Entries of this selection. The palettes hand out the same strings again and again.
    private readonly Dictionary<string, ForestLook?> _passForests = new(ReferenceEqualityComparer.Instance);

    /// <summary>Level between 0 and 3 and how much of the next level is already visible.</summary>
    internal static (int Level, float NextShare) SelectForestLevel(float diameter, float diameterScale)
    {
        double size = (double)diameter * diameterScale;
        for (int level = 0; level < ForestLevelPixels.Length; level++)
        {
            double upper = ForestLevelPixels[level] * (1 + ForestFadeBand), lower = ForestLevelPixels[level] * (1 - ForestFadeBand);
            if (size >= upper) return (level, 0);
            if (size > lower) return (level, (float)((upper - size) / (upper - lower)));
        }
        return (ForestLevelPixels.Length, 0);
    }

    private ForestLook? FindForest(string asset)
    {
        if (_runtimeAssets is null) return null;
        if (_passForests.TryGetValue(asset, out ForestLook? known)) return known;
        ForestLook? look = null;
        if (ForestCatalog.Find(asset) is not null)
        {
            if (!_forestMeshes.TryGetValue(asset, out string[]? names))
                _forestMeshes.Add(asset, names = [asset, .. Enumerable.Range(1, ForestCatalog.Levels - 1).Select(level => $"{asset}_lod{level}")]);
            var meshes = new int[ForestCatalog.Levels];
            // A stump has no flat view and keeps its last level.
            for (int level = 0; level < meshes.Length; level++) meshes[level] = FindMesh(names[level]) is >= 0 and int mesh ? mesh : level > 0 ? meshes[level - 1] : -1;
            if (meshes[0] >= 0) look = new(meshes, FindMaterial(ForestCatalog.SummerMaterialId), FindMaterial(ForestCatalog.AutumnMaterialId));
        }
        _passForests.Add(asset, look);
        return look;
    }

    private void ResolveForest(ForestLook forest, bool autumn, float diameter, ref SelectedLook look)
    {
        (int level, float share) = SelectForestLevel(diameter, _lodDiameterScale);
        look.Forest = true;
        look.ForestLevel = level;
        look.Mesh = forest.Meshes[level];
        look.Material = autumn ? forest.Autumn : forest.Summer;
        if (share > 0 && forest.Meshes[level + 1] != look.Mesh) { look.FadeMesh = forest.Meshes[level + 1]; look.FadeShare = share; }
        // The outline of the third level is enough for a shadow, and it costs a tenth.
        look.ShadowMesh = forest.Meshes[Math.Max(level, 2)];
    }

    private void AddForest(in Matrix4x4 transform, in SelectedLook look, in PartSource source, int mainViews)
    {
        int visible = source.Views & mainViews, shadows = source.Views & ~mainViews;
        if (visible != 0)
        {
            PartSource part = source with { Views = (byte)visible };
            if (look.FadeMesh < 0) AddPart(transform, look.Mesh, -1, part);
            else
            {
                // The shader reads a positive opacity as the share of this level and a negative one as the share of the other.
                float stays = 1 - look.FadeShare;
                AddPart(transform, look.Mesh, -1, part with { Color = part.Color with { W = stays } });
                AddPart(transform, look.FadeMesh, -1, part with { Color = part.Color with { W = -stays } });
            }
        }
        if (shadows != 0) AddPart(transform, look.ShadowMesh, -1, source with { Views = (byte)shadows, Moves = false });
    }

    private sealed record ForestLook(int[] Meshes, int Summer, int Autumn);
}
