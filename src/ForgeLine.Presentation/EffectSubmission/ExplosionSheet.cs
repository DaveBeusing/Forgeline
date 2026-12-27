using System.Collections.ObjectModel;
using ForgeLine.Assets;
using ForgeLine.Graphics;

namespace ForgeLine.Presentation.EffectSubmission;

/// <summary>One kind of cloud on the sheet with its variants, which follow each other.</summary>
/// <param name="Turn">Largest angle to either side by which a picture may be turned.</param>
internal sealed record SheetClip(string Kind, int FirstFrame, int FrameCount, int Variants, float Turn, bool Lies = false, bool Stands = false)
{
    internal float KindOf(int variant) => new ParticlePicture(FirstFrame + variant * FrameCount, FrameCount, Lies, Stands).Kind;
}

/// <summary>
/// The pictures of <c>explosions.sheet.json</c>. A test compares this list with the recipe and its exports.
/// </summary>
internal static class ExplosionSheet
{
    internal static readonly SheetClip Fireball = new("fireball", 0, 24, 3, .45f, Stands: true);
    internal static readonly SheetClip Smoke = new("smoke", 72, 24, 3, MathF.PI);
    internal static readonly SheetClip Earth = new("earth", 144, 20, 3, .12f, Stands: true);
    internal static readonly SheetClip Ring = new("ring", 204, 14, 2, MathF.PI, Lies: true);
    internal static readonly SheetClip Sparks = new("sparks", 232, 12, 1, .25f, Stands: true);
    internal static readonly SheetClip Debris = new("debris", 244, 12, 1, .2f, Stands: true);
    internal static readonly ReadOnlyCollection<SheetClip> Clips = [Fireball, Smoke, Earth, Ring, Sparks, Debris];

    internal static readonly ReadOnlyCollection<string> TextureIds =
        ["texture.vfx.explosion.light_a", "texture.vfx.explosion.light_b", "texture.vfx.explosion.motion"];

    /// <summary>How strongly a fireball shines over its frames, against its brightest one.</summary>
    internal static readonly ReadOnlyCollection<float> FireBrightness =
    [
        0.726f, 0.921f, 1, 0.967f, 0.848f, 0.669f, 0.494f, 0.343f, 0.234f, 0.159f, 0.106f, 0.069f,
        0.042f, 0.024f, 0.013f, 0.006f, 0.003f, 0.001f, 0, 0, 0, 0, 0, 0
    ];

    internal static float Brightness(float share)
    {
        float place = Math.Clamp(share, 0, 1) * (FireBrightness.Count - 1);
        int low = Math.Min((int)place, FireBrightness.Count - 2);
        return FireBrightness[low] + (FireBrightness[low + 1] - FireBrightness[low]) * (place - low);
    }

    /// <summary>Reads the sheet. Without it, explosions keep their simple meshes.</summary>
    internal static GraphicsTextureData[]? Load(RuntimeAssetCatalog catalog, TextureDetailQuality detail)
    {
        var result = new GraphicsTextureData[TextureIds.Count];
        for (int i = 0; i < result.Length; i++)
        {
            AssetId id = AssetId.Parse(TextureIds[i]);
            if (!catalog.TryGet(id, out var record) || record?.Type != RuntimeAssetType.Texture) return null;
            try
            {
                RuntimeTextureData data = RuntimeTextureData.FromPayload(catalog.Read(id).Payload);
                // Low detail needs a quarter of the memory. Smaller frames than that would blur the clouds.
                RuntimeTextureMipLevel[] mips = [.. data.Mips.Skip(detail == TextureDetailQuality.Quarter && data.Mips.Count > 1 ? 1 : 0)];
                result[i] = new(new GraphicsTextureDescription(mips[0].Width, mips[0].Height,
                    data.Format == RuntimeTextureFormat.Bc7Unorm ? GraphicsTextureFormat.Bc7Unorm : GraphicsTextureFormat.Rgba8Unorm,
                    GraphicsTextureColorSpace.Linear, mips.Length) { DeferUploadWait = true },
                    mips.Select(static mip => new GraphicsTextureMipData(mip.Width, mip.Height, mip.RowPitch, mip.Pixels)));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException) { return null; }
        }
        return result;
    }
}
