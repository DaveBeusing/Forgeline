using System.Globalization;
using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>An own supply crate and what is left in it.</summary>
public readonly record struct SupplyCrateView(EntityId Crate, Vector3 Position, double Ammunition, double Fuel, double Steel, double Electronics, bool IsTaken);

/// <summary>Crates of the player, with words above them and their range while helicopters are selected.</summary>
public sealed record SupplyCrateSnapshot(IReadOnlyList<SupplyCrateView> Crates, bool ShowsRange)
{
    private static readonly Vector4 Color = new(.45f, .92f, .68f, .95f), Danger = new(.98f, .62f, .25f, .95f);

    public static SupplyCrateSnapshot Empty { get; } = new([], false);

    internal static SupplyCrateSnapshot Capture(EntityRegistry entities, InventoryStore inventories, PlayerId player, IReadOnlyList<EntityId> selected)
    {
        if (entities.GetComponentCount<SupplyCrate>() == 0) return Empty;
        var crates = new List<SupplyCrateView>();
        foreach (EntityId entity in entities.Query<SupplyCrate, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            SupplyCrate crate = entities.GetComponent<SupplyCrate>(entity);
            if (crate.Owner != player || !inventories.Contains(crate.InventoryId)) continue;
            crates.Add(new(entity, entities.GetComponent<WorldTransform>(entity).Position, Held(ResourceIds.Ammunition), Held(ResourceIds.Fuel), Held(ResourceIds.Steel), Held(ResourceIds.Electronics), crate.Captor.IsSpecified));
            double Held(ResourceId resource) => inventories.GetQuantity(crate.InventoryId, resource);
        }

        if (crates.Count == 0) return Empty;
        bool lifts = false;
        foreach (EntityId unit in selected) lifts |= entities.IsAlive(unit) && entities.HasComponent<AirLifter>(unit);
        return new(crates, lifts);
    }

    public void Draw(DebugDraw draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        foreach (SupplyCrateView crate in Crates)
        {
            draw.Label(crate.Position + Vector3.UnitY * 3, AirCargoText.Describe(crate), crate.IsTaken ? Danger : Color);
            if (ShowsRange || crate.IsTaken) draw.Circle(crate.Position + Vector3.UnitY * -.6f, crate.IsTaken ? SupplyCrate.CaptureMeters : SupplyCrate.SupplyMeters, crate.IsTaken ? Danger : Color with { W = .6f }, 64);
        }
    }
}

/// <summary>What the player reads about loads below helicopters.</summary>
internal static class AirCargoText
{
    internal static string NameOf(CargoLoad load) => load switch
    {
        CargoLoad.Fuel => "DELIVER FUEL",
        CargoLoad.Replacements => "DELIVER REPLACEMENTS",
        CargoLoad.Materials => "DELIVER STEEL",
        _ => "DELIVER AMMUNITION"
    };

    internal static string LimitOf(int keepsBack) => keepsBack switch
    {
        100 => "STOCKS KEEP 100", 200 => "STOCKS KEEP 200", 400 => "STOCKS KEEP 400", _ => "STOCKS KEEP NOTHING"
    };

    /// <summary>The next value that the stock can keep back.</summary>
    internal static int NextLimit(int keepsBack) =>
        (int)AirSupplyRules.StockLimits[(Array.IndexOf(AirSupplyRules.StockLimits, keepsBack) + 1) % AirSupplyRules.StockLimits.Length];

    internal static string Describe(in SupplyCrateView crate)
    {
        var parts = new List<string>(4);
        if (crate.IsTaken) parts.Add(HudText.Get("ENEMIES TAKE IT"));
        Add("Ammunition", crate.Ammunition);
        Add("Fuel", crate.Fuel);
        Add("Steel", crate.Steel);
        Add("Electronics", crate.Electronics);
        return string.Join(" / ", parts);

        void Add(string name, double quantity)
        {
            if (quantity >= .5) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{HudText.Get(name)} {quantity:0}"));
        }
    }
}

public sealed partial class PresentationExtractor
{
    private const uint CargoIdentities = 0xC000_0000u, LargestCargoOwner = 0x0400_0000u;
    private const float SlingBelly = UnitFeaturePresentationMetadata.SlingMeters, LargestSwing = .24f;
    private readonly List<RenderInstance> _cargo = [];

    // Boxes hold ammunition, drums hold fuel, and steel and equipment lie on pallets.
    private static readonly (WorldVisualId Visual, Vector3 Size)[] Goods =
        [(WorldVisualId.PropCrate, new(2.2f, 1.7f, 2.2f)), (WorldVisualId.PropDrum, new(1.7f, 1.9f, 1.7f)), (WorldVisualId.PropUtilityBox, new(1.8f, 1.8f, 1.8f)), (WorldVisualId.PropPallet, new(2.4f, 1.5f, 2.4f))];

    /// <summary>The rope below a helicopter, from its belly to the load. The load hangs behind while it flies fast.</summary>
    private Vector3 SlingOf(EntityRegistry entities, EntityId entity)
    {
        if (_extraction is null || !entities.TryGetComponent(entity, out AirMovementState flight) || !entities.TryGetComponent(entity, out WorldTransform place)) return default;
        bool loaded = entities.TryGetComponent(entity, out SlungLoad load);
        bool hooksUp = entities.TryGetComponent(entity, out LiftOrder order) && order is { Task: LiftTask.Deliver, Stage: LiftStage.Boarding };
        if (!loaded && !hooksUp) return default;
        float height = Goods[(int)(hooksUp ? order.Load : load.Load)].Size.Y;
        float longest = AirSupplyRules.HoverMeters - SlingBelly - height;
        if (!loaded) longest = Math.Clamp(((long)_vfxTick.GetValueOrDefault() - (long)order.Since.Value + 1) * RopeMetersPerTick * .25f, .1f, longest);
        var speed = new Vector2(flight.Velocity.X, flight.Velocity.Z);
        float swing = LargestSwing * MathF.Min(1, speed.Length() / AirSupplyRules.LoadedSpeed);
        Vector2 back = speed.LengthSquared() > .01f ? -Vector2.Normalize(speed) * MathF.Sin(swing) : default;
        var sling = new Vector3(back.X, -MathF.Cos(swing), back.Y) * longest;
        // On the way down the load reaches the ground before the helicopter does.
        if (_extraction.Scenario.Terrain.TrySampleHeight(place.Position.X + sling.X, place.Position.Z + sling.Z, out float ground))
            sling.Y = Math.Clamp(sling.Y, -longest, MathF.Min(-.1f, -longest + MathF.Max(0, ground + height - (place.Position.Y - SlingBelly - longest))));
        return sling;
    }

    /// <summary>Shows a load on its rope, or next to the helicopter that hooks it up, and everything that a crate holds.</summary>
    private void CaptureCargo(EntityRegistry entities)
    {
        _cargo.Clear();
        if (_extraction is null) return;
        if (entities.GetComponentCount<AirLifter>() > 0)
            foreach (EntityId unit in entities.Query<AirLifter, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
            {
                bool hooksUp = entities.TryGetComponent(unit, out LiftOrder order) && order is { Task: LiftTask.Deliver, Stage: LiftStage.Boarding };
                bool loaded = entities.TryGetComponent(unit, out SlungLoad load);
                if (!loaded && !hooksUp || !IsVisibleToViewer(entities, unit)) continue;
                CargoLoad kind = loaded && !hooksUp ? load.Load : order.Load;
                WorldTransform hull = entities.GetComponent<WorldTransform>(unit);
                Vector3 size = Goods[(int)kind].Size, top = hull.Position - Vector3.UnitY * SlingBelly + SlingOf(entities, unit);
                if (hooksUp && _extraction.Scenario.Terrain.TrySampleHeight(hull.Position.X, hull.Position.Z, out float ground)) top = new(hull.Position.X, ground + size.Y, hull.Position.Z);
                Show(unit, 0, kind, top - Vector3.UnitY * size.Y * .5f, hull.Rotation);
            }

        if (entities.GetComponentCount<SupplyCrate>() == 0) return;
        Span<CargoLoad> loads = stackalloc CargoLoad[SupplyCrate.MaximumLoads];
        foreach (EntityId crate in entities.Query<SupplyCrate, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (!IsVisibleToViewer(entities, crate)) continue;
            Vector3 middle = entities.GetComponent<WorldTransform>(crate).Position;
            // The crate itself is the first piece. Every further load lies next to it.
            for (int piece = LoadsOf(entities.GetComponent<SupplyCrate>(crate), loads) - 1; piece > 0; piece--)
            {
                RenderTransform place = PieceOf(crate, middle, piece, loads[piece]);
                Show(crate, piece, loads[piece], place.Position, place.Rotation);
            }
        }
    }

    /// <summary>What lies there, one piece for every load that has begun.</summary>
    private int LoadsOf(in SupplyCrate crate, Span<CargoLoad> loads)
    {
        InventoryStore stock = _extraction!.Scenario.Inventories;
        if (!stock.Contains(crate.InventoryId)) return 0;
        double equipment = stock.GetQuantity(crate.InventoryId, ResourceIds.Electronics) / AirSupplyRules.ContentsOf(CargoLoad.Replacements)[1].Share;
        int count = 0;
        Pile(loads, CargoLoad.Ammunition, stock.GetQuantity(crate.InventoryId, ResourceIds.Ammunition));
        Pile(loads, CargoLoad.Fuel, stock.GetQuantity(crate.InventoryId, ResourceIds.Fuel));
        Pile(loads, CargoLoad.Replacements, equipment);
        Pile(loads, CargoLoad.Materials, stock.GetQuantity(crate.InventoryId, ResourceIds.Steel) - equipment * AirSupplyRules.ContentsOf(CargoLoad.Replacements)[0].Share);
        return count;

        void Pile(Span<CargoLoad> into, CargoLoad load, double quantity)
        {
            for (; quantity > .5 && count < into.Length; quantity -= AirSupplyRules.LoadQuantity) into[count++] = load;
        }
    }

    private RenderTransform PieceOf(EntityId crate, Vector3 middle, int piece, CargoLoad load)
    {
        Vector3 place = middle + (piece == 0 ? default : new Vector3(MathF.Sin(piece * 2.1f), 0, MathF.Cos(piece * 2.1f)) * 2.7f), size = Goods[(int)load].Size;
        place.Y = _extraction!.Scenario.Terrain.TrySampleHeight(place.X, place.Z, out float ground) ? ground : middle.Y - SupplyCrate.HalfExtents.Y;
        return new(place + Vector3.UnitY * size.Y * .5f, Quaternion.CreateFromAxisAngle(Vector3.UnitY, crate.Index * .7f + piece), size);
    }

    /// <summary>The first piece of a crate, which the player can point at.</summary>
    private void ShowCrate(EntityId entity, in SupplyCrate crate, Vector3 position, ref RenderTransform transform, ref WorldFeaturePresentationMetadata feature)
    {
        Span<CargoLoad> loads = stackalloc CargoLoad[SupplyCrate.MaximumLoads];
        CargoLoad first = LoadsOf(crate, loads) > 0 ? loads[0] : CargoLoad.Ammunition;
        transform = PieceOf(entity, position, 0, first);
        feature = new(Goods[(int)first].Visual, WorldPresentationKind.Prop, default, false);
    }

    private void Show(EntityId owner, int piece, CargoLoad load, Vector3 position, Quaternion rotation)
    {
        (WorldVisualId visual, Vector3 size) = Goods[(int)load];
        uint identity = CargoIdentities + owner.Index % LargestCargoOwner * SupplyCrate.MaximumLoads + (uint)piece;
        _cargo.Add(new(new(identity, 1), new(position, rotation, size), new(1), RenderMaterialHandle.Default, RenderVisibilityMask.World,
            WorldFeature: new(visual, WorldPresentationKind.Prop, default, false)));
    }
}
