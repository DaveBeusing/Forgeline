using System.Numerics;
using System.Runtime.CompilerServices;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>What takes the place of one ground material: another material of the terrain set and its color.</summary>
internal readonly record struct BiomeGround(TerrainMaterialSlot Slot, TerrainMaterialSlot Material, Vector3 Tint)
{
    /// <summary>A material that only this climate has. Without it the other one takes its place.</summary>
    internal string? Own { get; init; }
}

/// <summary>
/// Everything that a climate changes in the picture. The temperate look changes nothing. A look only names what it needs,
/// so that a match never loads the materials of another climate.
/// </summary>
public sealed record BiomeLook
{
    public static BiomeLook Temperate { get; } = new() { Id = BiomeProfiles.Temperate };

    private static readonly BiomeLook[] Looks =
    [
        Temperate,
        new()
        {
            Id = BiomeProfiles.Winter, Camouflage = UnitCamouflage.Winter, Season = ForestSeason.Winter, Dust = new(.60f, .64f, .68f),
            Ground =
            [
                new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Concrete, Vector3.One) { Own = "material.world.winter.fresh_snow" },
                new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Gravel, Vector3.One) { Own = "material.world.winter.trampled_snow" },
                new(TerrainMaterialSlot.Mud, TerrainMaterialSlot.Mud, Vector3.One) { Own = "material.world.winter.frozen_mud" }
            ],
            // Only single dry stalks look out of the snow.
            Snow = .9f, NightExposure = .55f, Traces = true, Meadow = new(0, .16f),
            SunColor = new(.92f, .96f, 1), SkyColor = new(.95f, .98f, 1), HazeColor = new(1, 1, 1), Water = new(.030f, .060f, .072f)
        },
        new()
        {
            Id = BiomeProfiles.Autumn, Season = ForestSeason.Golden, Dust = new(.200f, .140f, .085f),
            Ground =
            [
                new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.GrassGround, Vector3.One) { Own = "material.world.autumn.golden_grass" },
                new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Dirt, Vector3.One) { Own = "material.world.autumn.wet_dirt" },
                new(TerrainMaterialSlot.Concrete, TerrainMaterialSlot.Concrete, Vector3.One) { Own = "material.world.autumn.mossy_concrete" }
            ],
            // Tall dry grass with a few green tufts. On overcast days it rains, and the low sun comes with fog on the ground.
            Meadow = new(.18f, .82f), Moss = 1, Leaves = true, Harvest = true, RainyWhenOvercast = true, SunHeight = .62f, FogAtDusk = 2.4f,
            SunColor = new(1, .93f, .80f), SkyColor = new(1, .97f, .92f), HazeColor = new(1, .95f, .86f), Water = new(.050f, .080f, .060f)
        },
        new()
        {
            Id = BiomeProfiles.Desert, Camouflage = UnitCamouflage.Desert, Season = ForestSeason.Dry, Dust = new(.46f, .34f, .20f),
            Ground =
            [
                new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Dirt, Vector3.One) { Own = "material.world.desert.fine_sand" },
                new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Dirt, Vector3.One) { Own = "material.world.desert.packed_sand" },
                new(TerrainMaterialSlot.Gravel, TerrainMaterialSlot.Gravel, Vector3.One) { Own = "material.world.desert.gravel_plain" },
                new(TerrainMaterialSlot.Mud, TerrainMaterialSlot.Dirt, Vector3.One) { Own = "material.world.desert.dry_riverbed" },
                new(TerrainMaterialSlot.Rock, TerrainMaterialSlot.Rock, Vector3.One) { Own = "material.world.desert.desert_rock" }
            ],
            // Single dry tufts. The sun is warm and the open sky fills the shadows with blue.
            Meadow = new(0, .05f), RisingDust = 1.6f, NightExposure = .7f,
            SunColor = new(1, .92f, .76f), SkyColor = new(.80f, .92f, 1), HazeColor = new(1, .92f, .78f), Water = new(.050f, .090f, .070f)
        }
    ];

    public required string Id { get; init; }

    /// <summary>Ground materials that differ from the temperate ones. Grass, crops and reeds take their color from the ground too.</summary>
    internal BiomeGround[] Ground { get; init; } = [];
    /// <summary>The clothes of all plants of the forest kit.</summary>
    public ForestSeason Season { get; init; }
    /// <summary>How much snow lies on roofs, trees, walls, wrecks and vehicles, from 0 to 1.</summary>
    public float Snow { get; init; }
    /// <summary>Wheels, tracks and boots leave their way on soft ground.</summary>
    public bool Traces { get; init; }
    /// <summary>The share of the meadow that stays green, and the share that stands there dry. The rest is bare ground.</summary>
    internal Vector2 Meadow { get; init; } = Vector2.UnitX;
    /// <summary>Share of the exposure at night. Snow and sand are so pale that they would look like day under the same moon.</summary>
    internal float NightExposure { get; init; } = 1;
    /// <summary>How much moss grows on houses and walls, from 0 to 1.</summary>
    public float Moss { get; init; }
    /// <summary>How large the dust behind vehicles grows, against the temperate climate.</summary>
    internal float RisingDust { get; init; } = 1;
    /// <summary>Leaves drift through the air.</summary>
    public bool Leaves { get; init; }
    /// <summary>Pumpkins ripen on the fields, wood is stacked for the winter and camps stand on the harvested land.</summary>
    internal bool Harvest { get; init; }
    internal bool RainyWhenOvercast { get; init; }
    /// <summary>Lowers the sun of a clear day.</summary>
    internal float SunHeight { get; init; } = 1;
    /// <summary>Haze close to the ground when the sun is low, against the same haze in the temperate climate.</summary>
    internal float FogAtDusk { get; init; } = 1;
    /// <summary>The uniforms of all squads.</summary>
    public UnitCamouflage Camouflage { get; init; }
    /// <summary>The color of the dust that vehicles and buildings take from the ground, linear.</summary>
    public Vector3 Dust { get; init; } = new(.205f, .160f, .108f);
    /// <summary>The color of rivers, or null for the one that the map brings.</summary>
    public Vector3? Water { get; init; }
    /// <summary>The color of the deep water of a map. The sea keeps most of its blue in every climate.</summary>
    public Vector3? WaterOf(MapWater? water) => Water is { } color && water?.Coast is not null ? Vector3.Lerp(color, water.Course.Color, .6f) : Water;
    /// <summary>Colors of sunlight, sky light and haze against the same time of day in the temperate climate, up to 1.</summary>
    internal Vector3 SunColor { get; init; } = Vector3.One;
    internal Vector3 SkyColor { get; init; } = Vector3.One;
    internal Vector3 HazeColor { get; init; } = Vector3.One;

    /// <summary>The look of a climate. Null is the temperate one.</summary>
    public static BiomeLook For(string? biomeProfileId)
    {
        string id = BiomeProfiles.Resolve(biomeProfileId);
        return Array.Find(Looks, look => look.Id == id)!;
    }

    private static readonly ConditionalWeakTable<IGraphicsDevice, BiomeLook> Devices = new();

    /// <summary>The renderer of the ground calls this first, so the other renderers of a match load for the same climate.</summary>
    internal void Configure(IGraphicsDevice graphics) => Devices.AddOrUpdate(graphics, this);

    internal static BiomeLook Of(IGraphicsDevice graphics) => Devices.TryGetValue(graphics, out BiomeLook? look) ? look : Temperate;

    public SceneLightingSettings Light(SceneLightingSettings lighting, MatchDaylight daylight) => this == Temperate ? lighting : lighting with
    {
        DirectionToLight = daylight == MatchDaylight.ClearDay && SunHeight != 1 ? Vector3.Normalize(lighting.DirectionToLight * new Vector3(1, SunHeight, 1)) : lighting.DirectionToLight,
        // The moon is not as warm as the sun of this climate.
        DirectionalColor = daylight == MatchDaylight.Night ? lighting.DirectionalColor : lighting.DirectionalColor * SunColor,
        Exposure = daylight == MatchDaylight.Night ? lighting.Exposure * NightExposure : lighting.Exposure, AmbientColor = lighting.AmbientColor * SkyColor,
        Horizon = lighting.Horizon * HazeColor, Snow = Snow, Moss = Moss, Rain = RainyWhenOvercast && daylight == MatchDaylight.Overcast
    };

    public GraphicsAtmosphereSettings Air(GraphicsAtmosphereSettings air, MatchDaylight daylight) => this == Temperate ? air : air with
    {
        Color = air.Color * HazeColor, Density = Fog(air.Density, daylight), HeightFalloff = Fog(air.HeightFalloff, daylight)
    };

    public SceneAtmosphereSettings Air(SceneAtmosphereSettings air, MatchDaylight daylight) => this == Temperate ? air : air with
    {
        ColorRed = air.ColorRed * HazeColor.X, ColorGreen = air.ColorGreen * HazeColor.Y, ColorBlue = air.ColorBlue * HazeColor.Z,
        Density = Fog(air.Density, daylight), HeightFalloff = Fog(air.HeightFalloff, daylight)
    };

    // Denser and lower at once, so that the fog lies on the ground.
    private float Fog(float value, MatchDaylight daylight) => daylight == MatchDaylight.Dusk ? value * FogAtDusk : value;

    internal IEnumerable<TerrainMaterialDefinition> Dress(IReadOnlyList<TerrainMaterialDefinition> materials, RuntimeAssetCatalog? assets) => materials.Select(material =>
    {
        int at = Array.FindIndex(Ground, ground => ground.Slot == material.Slot);
        if (at < 0) return material;
        BiomeGround ground = Ground[at];
        TerrainMaterialDefinition dressed = materials.Single(m => m.Slot == ground.Material) with { Slot = material.Slot, Tint = ground.Tint, ImpactSurface = material.ImpactSurface };
        return ground.Own is null ? dressed : TerrainPresentationProfile.ResolveOwnMaterial(assets, dressed, ground.Own);
    });

    /// <summary>False for a material or model that only another climate uses, so that a match does not load it.</summary>
    internal bool Uses(string assetId)
    {
        foreach (BiomeLook look in Looks)
            if (look != this && (assetId.Contains(look.Mark, StringComparison.Ordinal) || assetId.Contains(look.Kit, StringComparison.Ordinal))) return false;
        return true;
    }

    // Everything that belongs to one climate has its name in the id, such as material.world.winter.fresh_snow.
    private string Mark { get => field ??= ".world." + Id.Split('.')[1] + "."; }
    // The same for models of a kit that all climates share, such as mesh.world.settlement.desert_house.
    private string Kit { get => field ??= "." + Id.Split('.')[1] + "_"; }
}
