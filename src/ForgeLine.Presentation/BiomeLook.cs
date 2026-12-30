using System.Numerics;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>What takes the place of one ground material: another material of the terrain set and its color.</summary>
internal readonly record struct BiomeGround(TerrainMaterialSlot Slot, TerrainMaterialSlot Material, Vector3 Tint);

/// <summary>
/// Everything that a climate changes in the picture. The temperate look changes nothing. A look only names what it needs,
/// so that a match never loads the materials of another climate.
/// </summary>
public sealed record BiomeLook
{
    public static BiomeLook Temperate { get; } = new() { Id = BiomeProfiles.Temperate };

    // Winter, autumn and desert borrow the temperate materials until they get their own.
    private static readonly BiomeLook[] Looks =
    [
        Temperate,
        new()
        {
            Id = BiomeProfiles.Winter, Camouflage = UnitCamouflage.Winter, Dust = new(.60f, .64f, .68f),
            Ground =
            [
                new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Concrete, new(.93f, .97f, 1)), new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Gravel, new(.86f, .92f, 1)),
                new(TerrainMaterialSlot.Mud, TerrainMaterialSlot.Mud, new(.86f, .92f, 1)), new(TerrainMaterialSlot.Rock, TerrainMaterialSlot.Rock, new(.90f, .95f, 1))
            ],
            SunColor = new(.92f, .96f, 1), SkyColor = new(.95f, .98f, 1), HazeColor = new(1, 1, 1), Water = new(.030f, .060f, .072f)
        },
        new()
        {
            Id = BiomeProfiles.Autumn, AutumnFoliage = true, Dust = new(.200f, .140f, .085f),
            Ground = [new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.GrassGround, new(1, .84f, .52f)), new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Dirt, new(1, .90f, .76f))],
            SunColor = new(1, .93f, .80f), SkyColor = new(1, .97f, .92f), HazeColor = new(1, .95f, .86f), Water = new(.050f, .080f, .060f)
        },
        new()
        {
            Id = BiomeProfiles.Desert, Camouflage = UnitCamouflage.Desert, Dust = new(.46f, .34f, .20f),
            Ground =
            [
                new(TerrainMaterialSlot.GrassGround, TerrainMaterialSlot.Dirt, new(1, .90f, .70f)), new(TerrainMaterialSlot.Dirt, TerrainMaterialSlot.Gravel, new(1, .86f, .64f)),
                new(TerrainMaterialSlot.Mud, TerrainMaterialSlot.Dirt, new(.86f, .72f, .54f)), new(TerrainMaterialSlot.Rock, TerrainMaterialSlot.Rock, new(1, .86f, .68f))
            ],
            SunColor = new(1, .95f, .84f), SkyColor = new(.96f, .98f, 1), HazeColor = new(1, .92f, .78f), Water = new(.050f, .090f, .070f)
        }
    ];

    public required string Id { get; init; }

    /// <summary>Ground materials that differ from the temperate ones. Grass, crops and reeds take their color from the ground too.</summary>
    internal BiomeGround[] Ground { get; init; } = [];
    /// <summary>Draws all plants of the forest kit in their autumn colors.</summary>
    public bool AutumnFoliage { get; init; }
    /// <summary>The uniforms of all squads.</summary>
    public UnitCamouflage Camouflage { get; init; }
    /// <summary>The color of the dust that vehicles and buildings take from the ground, linear.</summary>
    public Vector3 Dust { get; init; } = new(.205f, .160f, .108f);
    /// <summary>The color of rivers, or null for the one that the map brings.</summary>
    public Vector3? Water { get; init; }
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

    public SceneLightingSettings Light(SceneLightingSettings lighting) => this == Temperate ? lighting : lighting with
    {
        DirectionalColor = lighting.DirectionalColor * SunColor, AmbientColor = lighting.AmbientColor * SkyColor,
        Horizon = lighting.Horizon * HazeColor
    };

    public GraphicsAtmosphereSettings Air(GraphicsAtmosphereSettings air) => this == Temperate ? air : air with { Color = air.Color * HazeColor };

    public SceneAtmosphereSettings Air(SceneAtmosphereSettings air) => this == Temperate ? air : air with
    {
        ColorRed = air.ColorRed * HazeColor.X, ColorGreen = air.ColorGreen * HazeColor.Y, ColorBlue = air.ColorBlue * HazeColor.Z
    };

    internal IEnumerable<TerrainMaterialDefinition> Dress(IReadOnlyList<TerrainMaterialDefinition> materials) => materials.Select(material =>
    {
        int at = Array.FindIndex(Ground, ground => ground.Slot == material.Slot);
        return at < 0 ? material : materials.Single(m => m.Slot == Ground[at].Material) with { Slot = material.Slot, Tint = Ground[at].Tint, ImpactSurface = material.ImpactSurface };
    });
}
