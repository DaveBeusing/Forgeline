using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Measures the place of a new building: its sides in metres, its front and the way to the next road.</summary>
public static class PlacementSurvey
{
    private const BuildingCapability UsesRoad = BuildingCapability.Command | BuildingCapability.Extraction | BuildingCapability.Storage |
        BuildingCapability.Processing | BuildingCapability.Distribution | BuildingCapability.Supply | BuildingCapability.UnitProduction;
    private const float DashMeters = 6;
    private static readonly BuildingDefinitionCatalog Buildings = InitialBuildingDefinitions.CreateCatalog();

    /// <summary>The end of the road that the building would be connected to, as the simulation chooses it.</summary>
    public static Vector3? NearestRoad(IReadOnlyList<BattlefieldRoadNodeDefinition> roads, Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(roads);
        Vector3? nearest = null;
        float best = (float)RoadAccessSystem.DefaultAccessDistanceMeters;
        for (int i = 0; i < roads.Count; i++)
        {
            float distance = Vector2.Distance(new(roads[i].Position.X, roads[i].Position.Z), new(position.X, position.Z));
            if (distance > best || (nearest is not null && distance == best)) continue;
            best = distance;
            nearest = roads[i].Position;
        }
        return nearest;
    }

    internal static BuildingDefinition? Definition(BuildingId id) => Buildings.TryGet(id, out BuildingDefinition? building) ? building : null;

    public static bool NeedsRoad(BuildingCapability capabilities) => (capabilities & UsesRoad) != 0;

    /// <param name="unit">The size of a small mark at the place that the camera looks at, in metres.</param>
    public static void Draw(DebugDraw draw, in BuildingPlacementPreview preview,
        IReadOnlyList<BattlefieldRoadNodeDefinition> roads, ITerrainQuery terrain, RtsCamera camera, float unit)
    {
        ArgumentNullException.ThrowIfNull(draw);
        ArgumentNullException.ThrowIfNull(roads);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(camera);
        if (!draw.Enabled || !(unit > 0)) return;
        BuildingDefinition? building = Definition(preview.BuildingId);
        BuildingCapability capabilities = building?.Capabilities ?? BuildingCapability.None;
        AxisAlignedBounds body = preview.Bounds, reserved = preview.GridEnvelope ?? body;
        Vector3 middle = body.Center;
        Vector3 place = preview.GroundPosition;
        float ground = place.Y + .15f, gap = unit * 1.5f;
        Vector4 ink = ForgeLineUiPalette.TextPrimary;

        // The two sides that face the camera are measured, so the building never hides the numbers.
        bool west = camera.Position.X < middle.X, north = camera.Position.Z < middle.Z;
        float z = north ? reserved.Minimum.Z - gap : reserved.Maximum.Z + gap, x = west ? reserved.Minimum.X - gap : reserved.Maximum.X + gap;
        Measure(new(body.Minimum.X, ground, z), new(body.Maximum.X, ground, z), Vector3.UnitZ, north ? -1 : 1);
        Measure(new(x, ground, body.Minimum.Z), new(x, ground, body.Maximum.Z), Vector3.UnitX, west ? -1 : 1);

        // A building with a loading lane has its own gates there.
        if (preview.LoadingCorridor is null && capabilities != BuildingCapability.None)
        {
            Vector3 front = Vector3.Transform(Vector3.UnitZ, BuildingFootprint.GetRotation(preview.Orientation)), side = Vector3.Cross(Vector3.UnitY, front);
            Vector3 door = middle + front * (MathF.Abs(front.X) * body.Extents.X + MathF.Abs(front.Z) * body.Extents.Z);
            door.Y = ground;
            float size = unit * 1.2f;
            draw.Line(door + side * size, door + front * size, ink);
            draw.Line(door - side * size, door + front * size, ink);
            draw.Label(door + front * size * 1.5f, HudText.Get("Placement.Entrance"), ink);
        }

        if (!NeedsRoad(capabilities)) return;
        if (NearestRoad(roads, place) is not { } road)
        {
            draw.Label(middle with { Y = ground }, HudText.Get("Placement.NoRoad"), RtsSelectionVisualStyle.Queued);
            return;
        }
        Vector3 way = (road - place) with { Y = 0 };
        float length = way.Length(), step = MathF.Max(DashMeters, unit * 3);
        if (length < 1) return;
        way /= length;
        for (float at = MathF.Max(body.Extents.X, body.Extents.Z); at < length; at += step * 2)
            draw.Line(Ground(at), Ground(MathF.Min(at + step, length)), ForgeLineUiPalette.Ready);
        Span<char> number = stackalloc char[16];
        int written = ReadoutFormat.Distance(number, length, HudText.Language);
        draw.Label(Ground(MathF.Min(length, MathF.Max(body.Extents.X, body.Extents.Z) + unit * 8)), $"{HudText.Get("Placement.Road")} {number[..written]}", ForgeLineUiPalette.Ready);

        Vector3 Ground(float at)
        {
            Vector3 point = place + way * at;
            return point with { Y = (terrain.TrySampleHeight(point.X, point.Z, out float height) ? height : point.Y) + .4f };
        }

        void Measure(Vector3 from, Vector3 to, Vector3 tick, float outside)
        {
            draw.Line(from, to, ink);
            draw.Line(from - tick * unit * .5f, from + tick * unit * .5f, ink);
            draw.Line(to - tick * unit * .5f, to + tick * unit * .5f, ink);
            draw.Label((from + to) / 2 + tick * (outside * unit * 3), string.Create(HudText.Numbers, $"{Vector3.Distance(from, to):0.#} m"), ink);
        }
    }
}
