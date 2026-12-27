using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>Rings on the water behind vehicles and around impacts. Only things that the player has been shown leave any.</summary>
internal sealed class WaterRipples(MapWater water)
{
    internal const int Maximum = 8;
    internal const float LifeSeconds = 3;
    private const float VehicleStepMeters = 2.5f;

    private readonly record struct Ripple(Vector2 Position, double Start, float Strength);

    private readonly List<Ripple> _ripples = [];
    private readonly Dictionary<EntityId, Vector2> _vehicles = [];
    private readonly HashSet<ulong> _impacts = [];
    private PresentationSnapshot? _snapshot;

    internal int Count => _ripples.Count;

    internal void Observe(PresentationSnapshot snapshot, double seconds)
    {
        _ripples.RemoveAll(ripple => seconds - ripple.Start > LifeSeconds || seconds < ripple.Start);
        if (ReferenceEquals(snapshot, _snapshot)) return;
        if (_snapshot is not null && _snapshot.SessionId != snapshot.SessionId) { _ripples.Clear(); _vehicles.Clear(); _impacts.Clear(); }
        _snapshot = snapshot;
        var impacts = new HashSet<ulong>();
        foreach (ref readonly RenderInstance instance in snapshot.Instances)
        {
            Vector3 place = instance.Transform.Position;
            if (IsImpact(instance.VfxFeature.Kind))
            {
                if (!IsWater(place)) continue;
                ulong key = instance.VfxFeature.EmitterId ^ instance.VfxFeature.SpawnedAtTick * 0x9E3779B97F4A7C15UL ^ (ulong)instance.Entity.Index << 32;
                impacts.Add(key);
                if (!_impacts.Contains(key)) Add(new(place.X, place.Z), seconds, 1);
            }
            else if (instance.UnitFeature.IsSpecified && !instance.UnitFeature.IsWreck && instance.UnitFeature.Unit != UnitIds.RifleSquad &&
                instance.UnitFeature.Unit != UnitIds.CombatEngineer)
            {
                Vector2 position = new(place.X, place.Z);
                bool known = _vehicles.TryGetValue(instance.Entity, out Vector2 last);
                if (known && Vector2.DistanceSquared(position, last) < VehicleStepMeters * VehicleStepMeters) continue;
                _vehicles[instance.Entity] = position;
                if (known && IsWater(place)) Add(position, seconds, .6f);
            }
        }
        _impacts.Clear();
        _impacts.UnionWith(impacts);
    }

    /// <summary>The newest ripples as place, age and strength. The rest of the span is empty.</summary>
    internal void Write(Span<Vector4> target, double seconds)
    {
        target.Clear();
        int count = Math.Min(target.Length, _ripples.Count);
        for (int i = 0; i < count; i++)
        {
            Ripple ripple = _ripples[^(i + 1)];
            target[i] = new(ripple.Position, (float)(seconds - ripple.Start), ripple.Strength);
        }
    }

    private bool IsWater(Vector3 place) => water.Depth(place.X, place.Z) > .05f;

    private void Add(Vector2 position, double seconds, float strength)
    {
        if (_ripples.Count == Maximum) _ripples.RemoveAt(0);
        _ripples.Add(new(position, seconds, strength));
    }

    private static bool IsImpact(VfxEffectKind kind) => kind is >= VfxEffectKind.ImpactDirt and <= VfxEffectKind.ExplosionVehicle;
}
