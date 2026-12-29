// A patch of 16 x 16 cells. The processor picks them so that their cells have about the same size on the screen, see
// TerrainPatches.cs. Heights come from the texture of the tile the patch lies in, see TerrainTiles.cs.
struct TerrainPatch
{
    uint Vertex : SV_VertexID;
    float4 Place : PATCH0;          // corner of the patch, size of a cell
    float4 Tile : PATCH1;           // corner and size of the tile, cells along its side
    uint4 Textures : PATCH2;        // surface, surface of the next level, color of this level, color of the next level
    uint4 Detail : PATCH3;          // flags, how far each corner still shows the next level, control texture, field rows
};

static const uint PatchPoints = 17;
static const uint TerrainNextIsSame = 4;      // the texture of the next level covers the same tile
static const uint TerrainCoarse = 8;          // the tile has a color instead of materials
// Share of the distance at which a level ends. The next level looks the same shortly before it begins.
static const float TerrainBlendStart = .72, TerrainBlendLength = .26;
static const uint TerrainBorder = 16;         // beyond the map: no levels, and up to four sides with a wall that hangs down

// Height in xy, slope in zw.
float TerrainHeightAt(uint surface, int2 texel, float2 scale)
{
    float2 code = Textures[NonUniformResourceIndex(surface)].Load(int3(texel, 0)).xy;
    return scale.x + dot(code, float2(65280, 255) / 65535) * scale.y;
}

float TerrainHeight(uint surface, float2 texel, int cells, float2 scale)
{
    int2 low = clamp((int2)floor(texel), 0, cells);
    float2 share = texel - low;
    float height = TerrainHeightAt(surface, low, scale);
    // Most points lie on a stored one.
    if (share.x > 0 || share.y > 0)
    {
        int2 high = min(low + 1, cells);
        height = lerp(lerp(height, TerrainHeightAt(surface, int2(high.x, low.y), scale), share.x),
            lerp(TerrainHeightAt(surface, int2(low.x, high.y), scale), TerrainHeightAt(surface, high, scale), share.x), share.y);
    }
    return height;
}

float4 TerrainCorners(uint packed)
{
    return float4(packed & 255, (packed >> 8) & 255, (packed >> 16) & 255, packed >> 24) / 255;
}

// How much of the next level shows because finer ground around it is not loaded yet.
float TerrainMissing(uint corners, float2 share)
{
    float4 c = TerrainCorners(corners);
    return lerp(lerp(c.x, c.y, share.x), lerp(c.z, c.w, share.x), share.y);
}

// Place inside the tile of the next level, which has twice the size.
float2 TerrainNextShare(uint flags, float2 share)
{
    return (flags & TerrainNextIsSame) != 0 ? share : (share + float2(flags & 1, (flags >> 1) & 1)) * .5;
}

float TerrainPointHeight(TerrainPatch patch, float2 place, float2 scale)
{
    float cells = patch.Tile.w;
    float2 share = (place - patch.Tile.xy) / patch.Tile.z;
    float height = TerrainHeight(patch.Textures.x, share * cells, (int)cells, scale);
    if (patch.Detail.y != 0 && (patch.Detail.x & TerrainCoarse) == 0)
    {
        float missing = TerrainMissing(patch.Detail.y, share);
        height = lerp(height, TerrainHeight(patch.Textures.y, TerrainNextShare(patch.Detail.x, share) * cells, (int)cells, scale), missing);
    }
    return height;
}

// The border of the country around the map: the last row of cells is a wall that closes the gap to the finer ground.
float3 TerrainBorderPoint(TerrainPatch patch, uint2 cell, float2 scale)
{
    int2 index = (int2)cell + (int2)round((patch.Place.xy - patch.Tile.xy) / patch.Place.z);
    int last = (int)patch.Tile.w;
    int2 place = index;
    if ((patch.Detail.x & 32) != 0 && index.x == last - 1) place.x = last;
    if ((patch.Detail.x & 64) != 0 && index.x == 1) place.x = 0;
    if ((patch.Detail.x & 128) != 0 && index.y == last - 1) place.y = last;
    if ((patch.Detail.x & 256) != 0 && index.y == 1) place.y = 0;
    float2 at = patch.Tile.xy + place * patch.Place.z;
    return float3(at.x, TerrainHeightAt(patch.Textures.x, index, scale), at.y);
}

// How far a place already looks like the next level.
float TerrainBlend(TerrainPatch patch, float2 place, float4 levels)
{
    float2 away = place - levels.xy;
    return saturate((sqrt(dot(away, away) + levels.z) / (levels.w * patch.Place.z) - TerrainBlendStart) / TerrainBlendLength);
}

// Levels: camera on the ground in xy, square of its height above it in z, distance per cell at which a level ends in w.
float3 TerrainPoint(TerrainPatch patch, float2 heightScale, float2 mapEnd, float4 levels)
{
    uint2 cell = uint2(patch.Vertex % PatchPoints, patch.Vertex / PatchPoints);
    if ((patch.Detail.x & TerrainBorder) != 0) return TerrainBorderPoint(patch, cell, heightScale);
    float2 place = min(patch.Place.xy + cell * patch.Place.z, mapEnd);
    float height = TerrainPointHeight(patch, place, heightScale);
    // Every second point moves onto its neighbor before the next level begins. Then both have the same points.
    float blend = TerrainBlend(patch, place, levels);
    if (blend > 0)
    {
        float2 kept = min(patch.Place.xy + (cell & ~1u) * patch.Place.z, mapEnd);
        height = lerp(height, TerrainPointHeight(patch, kept, heightScale), blend);
        place = lerp(place, kept, blend);
    }
    return float3(place.x, height, place.y);
}
