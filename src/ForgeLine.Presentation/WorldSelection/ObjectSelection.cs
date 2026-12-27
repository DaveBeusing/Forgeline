using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.WorldTables;
using ForgeLine.World;

namespace ForgeLine.Presentation.WorldSelection;

/// <summary>Who draws an object.</summary>
internal enum ObjectKind : byte
{
    /// <summary>Nobody, whatever the camera shows.</summary>
    Hidden,
    /// <summary>The processor: effects, marks on the ground and everything that changes with every picture.</summary>
    Processor,
    /// <summary>The graphics card.</summary>
    Card,
    /// <summary>The processor while the object is so large on the screen that its parts move, otherwise the graphics card.</summary>
    Near
}

/// <summary>
/// Decides for every object of the snapshot who draws it, and keeps the records from which the graphics card chooses.
/// It is only asked about objects that have changed.
/// </summary>
internal sealed class ObjectSelection(ILookSource source, VegetationRenderSettings vegetation, bool sways, float lodScale) : IObjectFollower, IDisposable
{
    private enum Pose : byte { None, Moving, Infantry, LowInfantry, Dying }
    private struct Entry
    {
        internal ObjectKind Kind;
        internal Pose Pose;
        internal bool Fixed, Unit, Still, Restless;
        internal uint Identity;
        internal RenderTransform Transform;
        internal float Reach;
        internal int Look;
    }

    private Entry[] _entries = [];
    // One bit for every instance, in the order of the snapshot.
    private ulong[] _processorBits = [], _nearBits = [];
    private bool _bitsValid, _restarted;
    private float _reach;
    private readonly List<(Vector3 Center, float Radius)> _disturbances = [];
    internal const int MostDisturbances = 256;

    internal MirroredTable<SelectionRecord> Records { get; } = new();
    internal LookTable Looks { get; } = new();
    /// <summary>Parts of all objects if each shows its largest or its smallest level, and the largest one of the units alone.</summary>
    internal long MostParts { get; private set; }
    internal long FewestParts { get; private set; }
    internal long MostUnitParts { get; private set; }
    /// <summary>Objects that the graphics card may have to draw.</summary>
    internal int CardObjects { get; private set; }
    /// <summary>Nothing is followed before the first use, so that small worlds do not pay for it.</summary>
    internal bool Active { get; private set; }
    internal ReadOnlySpan<ulong> ProcessorBits => _processorBits;
    internal ReadOnlySpan<ulong> NearBits => _nearBits;

    internal long GraphicsBytes => Records.GraphicsBytes + Looks.GraphicsBytes;

    /// <summary>Beyond this depth no object is large enough to move its parts.</summary>
    internal float NearDepth(float viewScale) => _reach * viewScale * lodScale;

    /// <summary>
    /// Places where something has gone or changed whose shadow may have been kept. Beyond the limit, or after a new start,
    /// any place may have changed.
    /// </summary>
    internal IReadOnlyList<(Vector3 Center, float Radius)> Disturbances => _disturbances;
    internal bool DisturbedEverywhere => _restarted || _disturbances.Count > MostDisturbances;
    internal void ForgetDisturbances() { _disturbances.Clear(); _restarted = false; }

    private void Disturb(in Entry entry)
    {
        if (entry.Still && _disturbances.Count <= MostDisturbances) _disturbances.Add((entry.Transform.Position, entry.Reach));
    }

    internal ObjectKind KindOf(int slot) => _entries[slot].Kind;

    /// <summary>Raises the largest size of every look to that of its objects, in the pixels of the reference display.</summary>
    /// <param name="places">The records of all slots.</param>
    /// <param name="scale">Size of an object with a radius of 1 at a distance of 1.</param>
    /// <param name="beside">Share of the size that counts for objects outside the picture.</param>
    internal void Measure(int from, int to, ReadOnlySpan<ObjectRecord> places, in ViewFrustum picture, Vector3 eye, float scale, float beside, Span<float> largest)
    {
        to = Math.Min(to, _entries.Length);
        for (int slot = from; slot < to; slot++)
        {
            ref readonly Entry entry = ref _entries[slot];
            if (entry.Kind < ObjectKind.Card) continue;
            float radius = Records[slot].Radius;
            Vector3 position = places[slot].Newer.Position;
            // The distance changes slower than the depth when the camera turns.
            float size = radius * scale / MathF.Max(Vector3.Distance(position, eye) - radius, .1f);
            ref float most = ref largest[entry.Look];
            if (size <= most) continue;
            if (!picture.Intersects(new AxisAlignedBounds(position - new Vector3(radius), position + new Vector3(radius)))) size *= beside;
            most = MathF.Max(most, size);
        }
    }

    /// <summary>True if the processor has to draw this object because its parts move visibly.</summary>
    internal bool IsNear(in RenderInstance instance, float diameter) => SimpleInstanceRenderer.MechanicalDetailWeight(diameter,
        instance.MechanicalPose.Infantry.IsSpecified ? SkinPresentationBounds.DetailThreshold(instance) : DetailPixels(instance.BuildingFeature), lodScale) > 0;

    private const float NearPixels = 90, NearBuildingPixels = 150, LowInfantryPixels = 30;
    private static float DetailPixels(in BuildingFeaturePresentationMetadata building) =>
        building.IsSpecified && BuildingPresentationCatalog.TryGet(building.Building, out _) ? NearBuildingPixels : NearPixels;

    /// <summary>Takes over a world that the tables have already followed.</summary>
    internal void Start(RenderWorld world, ReadOnlySpan<int> slots)
    {
        Active = true;
        for (int index = 0; index < slots.Length; index++) Changed(world, index, slots[index], look: true, resized: true);
    }

    public void Changed(RenderWorld world, int instance, int slot, bool look, bool resized)
    {
        if (!Active) return;
        if (slot >= _entries.Length) Array.Resize(ref _entries, Math.Max(1024, (int)BitOperations.RoundUpToPowerOf2((uint)slot + 1)));
        ref Entry entry = ref _entries[slot];
        Pose pose = PoseOf(world, instance);
        if (!look && !resized && !entry.Fixed && pose == entry.Pose && (!entry.Still || world.CurrentSnapshot!.GetInstance(instance).Transform == entry.Transform)) return;
        _bitsValid = false;
        RenderInstance value = world.CurrentSnapshot!.GetInstance(instance);
        int before = entry.Kind >= ObjectKind.Card ? entry.Look : -1;
        ObjectKind kind = Sort(value, pose, out int next);
        // The old look is given back after the new one was taken, so that a shared one stays.
        if (before >= 0) { Count(before, -1, entry.Unit); Looks.Return(before); }
        Entry last = entry;
        Disturb(last);
        entry = new() { Kind = kind, Pose = pose, Look = next, Unit = value.UnitFeature.IsSpecified, Transform = value.Transform };
        if (next < 0) { Records.Set(slot, default); return; }
        Count(next, 1, entry.Unit);
        SelectionRecord record = Describe(value, pose, next, out entry.Fixed);
        entry.Identity = record.Identity;
        // What has moved once may move again.
        entry.Restless = last.Identity == record.Identity && (last.Restless || last.Kind != ObjectKind.Hidden && last.Transform != entry.Transform);
        entry.Still = kind == ObjectKind.Card && !entry.Unit && !entry.Restless && !value.BuildingFeature.IsConstruction && (record.Traits & SelectionTraits.CastsShadow) != 0;
        entry.Reach = record.Center.Length() + record.HalfSize.Length();
        if (entry.Still) record.Traits |= SelectionTraits.Still;
        Records.Set(slot, record);
        if (kind == ObjectKind.Near)
            _reach = MathF.Max(_reach, record.Radius / (pose == Pose.LowInfantry ? LowInfantryPixels : DetailPixels(value.BuildingFeature)));
    }

    public void PoseChanged(RenderWorld world, int instance, int slot)
    {
        if (Active && _entries[slot].Pose != PoseOf(world, instance)) Changed(world, instance, slot, look: true, resized: false);
    }

    // The tick before counts too, because the picture shows the time between both.
    private static Pose PoseOf(RenderWorld world, int instance)
    {
        InstanceMotion? motion = world.CurrentSnapshot!.GetCore(instance).Motion;
        InstanceMotion? before = world.PreviousSnapshot is { } previous && world.PreviousIndex(instance) is >= 0 and int index ? previous.GetCore(index).Motion : null;
        return motion?.IsDying == true ? Pose.Dying : motion?.IsInfantry == true ? motion.KeepsLow ? Pose.LowInfantry : Pose.Infantry : motion is not null || before is not null ? Pose.Moving : Pose.None;
    }

    private ObjectKind Sort(in RenderInstance instance, Pose pose, out int look)
    {
        look = -1;
        if ((instance.Visibility & RenderVisibilityMask.World) == 0 || !instance.Mesh.IsValid || !instance.Material.IsValid ||
            !vegetation.Includes(instance, instance.Transform.Position)) return ObjectKind.Hidden;
        bool finite = float.IsFinite(instance.Transform.Position.LengthSquared()) && float.IsFinite(instance.Transform.Scale.LengthSquared()) &&
            float.IsFinite(instance.Transform.Rotation.LengthSquared());
        if (!finite || pose == Pose.Dying || instance.VfxFeature.IsSpecified || instance.DecalFeature.IsSpecified || instance.Decoration.IsSpecified ||
            instance.WorldFeature.Kind == WorldPresentationKind.Decal || instance.ResourceField is not null || instance.BuildingFeature.IsCollapsing ||
            instance.WorldFeature.Kind == WorldPresentationKind.ResourceDeposit && !SimpleInstanceRenderer.ValidResourceTransform(instance.Transform))
            return ObjectKind.Processor;
        look = Looks.Take(instance, source);
        if (look < 0) return ObjectKind.Processor;
        return pose != Pose.None || instance.UnitFeature is { IsSpecified: true, IsWreck: false } unit && UnitPresentationCatalog.Get(unit.Unit).HasArticulatedTurret
            ? ObjectKind.Near : ObjectKind.Card;
    }

    private SelectionRecord Describe(in RenderInstance instance, Pose pose, int look, out bool fixedBox)
    {
        bool unit = instance.UnitFeature.IsSpecified, plant = instance.WorldFeature.Kind == WorldPresentationKind.Vegetation;
        Vector3 half = PresentationBounds.ResolveLocalHalfExtents(instance);
        var record = new SelectionRecord
        {
            Look = (uint)look + 1, Radius = half.Length(), HalfSize = half, Traits = SelectionTraits.Turns,
            Identity = instance.Entity.IsValid ? instance.Entity.Index * 16777619u ^ instance.Entity.Generation : instance.DebugIdentity ^ 0x5bd1e995u,
            Owner = unit && !instance.UnitFeature.IsWreck ? (uint)instance.Selectable.Owner.Value : 0
        };
        fixedBox = instance.ConveyorFeature.IsSpecified || plant && sways && VegetationVisualMotion.Applies(instance);
        if (fixedBox)
        {
            AxisAlignedBounds box = plant ? VegetationVisualMotion.CullingBounds(instance) : PresentationBounds.ResolveAxisAlignedBounds(instance);
            record.Center = (box.Minimum + box.Maximum) / 2 - instance.Transform.Position;
            record.HalfSize = (box.Maximum - box.Minimum) / 2;
            record.Traits = SelectionTraits.None;
        }
        else if (pose is Pose.Infantry or Pose.LowInfantry)
        {
            record.HalfSize = new(SkinPresentationBounds.Radius(instance));
            record.Traits = pose == Pose.LowInfantry ? SelectionTraits.KeepsLow : SelectionTraits.None;
        }
        if (unit) record.Traits |= SelectionTraits.Unit;
        if (plant)
        {
            record.Traits |= SelectionTraits.Plant | SelectionTraits.Scenery;
            record.Rank = (float)VegetationRenderSettings.Rank(instance);
        }
        if (instance.InfrastructureFeature.CastsShadow) record.Traits |= SelectionTraits.CastsShadow;
        if (instance.Entity.IsValid && (unit || instance.BuildingFeature.IsSpecified || pose != Pose.None)) record.Traits |= SelectionTraits.Moves;
        return record;
    }

    private void Count(int look, int change, bool unit)
    {
        (int most, int fewest) = Looks.PartsOf(look);
        CardObjects += change; MostParts += change * most; FewestParts += change * fewest;
        if (unit) MostUnitParts += change * most;
    }

    public void Removed(int slot)
    {
        if (!Active || slot >= _entries.Length) return;
        _bitsValid = false;
        ref Entry entry = ref _entries[slot];
        Disturb(entry);
        if (entry.Kind >= ObjectKind.Card) { Count(entry.Look, -1, entry.Unit); Looks.Return(entry.Look); }
        entry = default;
        if (slot < Records.Capacity) Records.Set(slot, default);
    }

    /// <summary>Call after the tables have followed the snapshot.</summary>
    internal void Order(ReadOnlySpan<int> slots)
    {
        if (_bitsValid) return;
        _bitsValid = true;
        int words = (slots.Length + 63) / 64;
        if (_processorBits.Length < words)
        {
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)words);
            _processorBits = new ulong[capacity]; _nearBits = new ulong[capacity];
        }
        Array.Clear(_processorBits); Array.Clear(_nearBits);
        Entry[] entries = _entries;
        for (int index = 0; index < slots.Length; index++)
        {
            ObjectKind kind = entries[slots[index]].Kind;
            if (kind == ObjectKind.Processor) _processorBits[index >> 6] |= 1UL << index;
            else if (kind == ObjectKind.Near) _nearBits[index >> 6] |= 1UL << index;
        }
    }

    internal void Upload(IGraphicsCommandContext context, UploadArena arena, TableChanges changes)
    {
        Records.Upload(context, arena, changes);
        Looks.Upload(context, arena, changes);
    }

    public void Reset()
    {
        _entries = []; _processorBits = []; _nearBits = [];
        _bitsValid = false; _reach = 0; _disturbances.Clear(); _restarted = true;
        MostParts = FewestParts = MostUnitParts = 0; CardObjects = 0;
        Active = false;
        Records.Reset(); Looks.Reset();
        source.Forget();
    }

    public void Dispose() => Reset();
}
