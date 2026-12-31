using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation.Vehicles;

/// <param name="Place">Below the rotor, on the ground.</param>
/// <param name="Radius">Radius of the rotor in metres.</param>
/// <param name="Strength">1 right above the ground, 0 so high that nothing moves.</param>
internal readonly record struct DownwashSource(EntityId Aircraft, Vector2 Place, float Radius, float Strength);

/// <summary>
/// The air that a rotor presses down. It spreads over the ground, bends the grass and carries dust, snow or spray away.
/// It follows from the snapshot of the player alone, so it never shows an aircraft that the player does not see.
/// </summary>
internal sealed class Downwash(ITerrainQuery? terrain)
{
    /// <summary>So many fit into the constants of the grass. The strongest ones near the view count.</summary>
    internal const int MaximumSources = 6;
    /// <summary>Height above the ground, in radii of the rotor, from which nothing reaches it.</summary>
    internal const float ReachRadii = 8;
    private const float ViewMeters = 420;

    private readonly DownwashSource[] _now = new DownwashSource[MaximumSources], _before = new DownwashSource[MaximumSources], _shown = new DownwashSource[MaximumSources];
    private PresentationSnapshot? _snapshot;
    private SimulationTick _tick;
    private int _count, _countBefore;
    private double _since, _step;

    /// <summary>The sources in the moment of the picture. Between two ticks they glide like the aircraft above them.</summary>
    internal ReadOnlySpan<DownwashSource> Update(PresentationSnapshot? snapshot, Vector3 view, double seconds)
    {
        if (snapshot is null || terrain is null) { _snapshot = null; _count = 0; return default; }
        if (!ReferenceEquals(snapshot, _snapshot))
        {
            bool follows = _snapshot is not null && _snapshot.SessionId == snapshot.SessionId && snapshot.Tick > _tick;
            _now.CopyTo(_before, 0);
            _countBefore = follows ? _count : 0;
            _step = follows ? (snapshot.Tick.Value - _tick.Value) * snapshot.TickDuration.TotalSeconds : 0;
            (_snapshot, _tick, _since) = (snapshot, snapshot.Tick, seconds);
            Collect(snapshot, view);
        }
        float share = _step > 0 ? (float)Math.Clamp((seconds - _since) / _step, 0, 1) : 1;
        for (int i = 0; i < _count; i++)
        {
            _shown[i] = _now[i];
            if (share >= 1) continue;
            int earlier = _before.AsSpan(0, _countBefore).IndexOfAircraft(_now[i].Aircraft);
            if (earlier < 0) continue;
            _shown[i] = _now[i] with { Place = Vector2.Lerp(_before[earlier].Place, _now[i].Place, share), Strength = _before[earlier].Strength + (_now[i].Strength - _before[earlier].Strength) * share };
        }
        return _shown.AsSpan(0, _count);
    }

    private void Collect(PresentationSnapshot snapshot, Vector3 view)
    {
        _count = 0;
        foreach (ref readonly InstanceCore instance in snapshot.Instances.Cores)
        {
            if (instance.UnitFeature is not { IsSpecified: true, IsWreck: false } feature || !AircraftTraits.TryGet(feature.Unit, out AircraftTraits traits) || traits.HasWings ||
                instance.Motion?.Aircraft.Now is not { Rotor: > 0 } body) continue;
            Vector3 place = instance.Transform.Position;
            var at = new Vector2(place.X, place.Z);
            if (Vector2.DistanceSquared(at, new(view.X, view.Z)) > ViewMeters * ViewMeters || !terrain!.TrySampleHeight(place.X, place.Z, out float ground)) continue;
            float strength = StrengthAt(place.Y - traits.Lift - ground, traits.RotorMeters, body.Rotor);
            if (strength <= .01f) continue;
            int slot = _count < MaximumSources ? _count++ : -1;
            if (slot < 0)
            {
                for (int i = 0; i < MaximumSources; i++) if (_now[i].Strength < strength && (slot < 0 || _now[i].Strength < _now[slot].Strength)) slot = i;
                if (slot < 0) continue;
            }
            _now[slot] = new(instance.Entity, at, traits.RotorMeters, strength);
        }
    }

    internal static float StrengthAt(float height, float radius, float rotor)
    {
        float near = Math.Clamp(1 - height / (radius * ReachRadii), 0, 1);
        return near * near * rotor * rotor;
    }
}

internal static class DownwashSources
{
    internal static int IndexOfAircraft(this ReadOnlySpan<DownwashSource> sources, EntityId aircraft)
    {
        for (int i = 0; i < sources.Length; i++) if (sources[i].Aircraft == aircraft) return i;
        return -1;
    }

    internal static int IndexOfAircraft(this Span<DownwashSource> sources, EntityId aircraft) => IndexOfAircraft((ReadOnlySpan<DownwashSource>)sources, aircraft);
}
