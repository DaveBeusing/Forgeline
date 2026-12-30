using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;

namespace ForgeLine.Presentation.Squads;

/// <summary>
/// Soldiers who lie on the battlefield: those whom a living squad has lost, and all of a destroyed one. They stay for a while
/// and then sink into the ground. The simulation knows none of them.
/// </summary>
internal sealed class FallenSoldiers
{
    /// <summary>No more than this lie on the map at the same time.</summary>
    internal const int Maximum = 200;
    internal const double FallSeconds = 1.1, Seconds = 45, SinkSeconds = 2;
    // From this number on the oldest make room, so that they are gone before the limit is reached.
    private const int Crowded = 180;
    private const uint FirstIdentity = 0xD900_0000u;
    private const float SinkMeters = .6f;

    private sealed class Entry
    {
        internal required double Since { get; init; }
        internal required double Until { get; set; }
        internal required int Bodies { get; init; }
        /// <summary>The wreck that shows the soldiers of a destroyed squad. Everybody else has his own instance.</summary>
        internal EntityId Wreck { get; init; }
        internal RenderInstance Instance { get; init; }
        internal SquadSoldiers? Soldiers { get; init; }
        internal int Soldier { get; init; }
    }

    private readonly List<Entry> _fallen = [];
    private uint _next;

    /// <summary>Off, they disappear as soon as they have fallen.</summary>
    internal bool Stay { get; set; } = true;
    internal int Count { get; private set; }
    internal void Clear() { _fallen.Clear(); Count = 0; }

    /// <summary>Finds out who of a squad is missing since the last tick. A squad that is seen for the first time has lost nobody.</summary>
    internal void Compare(InstanceDraft squad, SquadSoldiers now, MechanicalPoseHistory history, EntityId entity, SquadHit hit, SquadSurroundings? surroundings)
    {
        if (!history.TryGetSoldiersBefore(entity, out SquadSoldiers before, out Vector3 position, out Quaternion rotation)) return;
        for (int i = 0; i < SquadSoldiers.Count; i++)
        {
            if (!before[i].IsPresent || now[i].IsPresent || before[i].Post != 0) continue;
            // The soldier whom a medic treated goes back to his squad.
            if (i > 0 && SquadSoldiers.CrewOf(squad.UnitFeature.Unit) == 1) continue;
            // The same tick can be shown more than once.
            int soldier = i;
            if (_fallen.Exists(known => known.Instance.DebugIdentity == entity.Index && known.Soldier == soldier && known.Since == history.Seconds)) continue;
            // Indices are never reused within a session, so interpolation cannot mix two of them.
            var place = new RenderTransform(position, rotation, squad.Transform.Scale);
            Vector3 feet = position - new Vector3(0, squad.Transform.Scale.Y * .5f, 0);
            Add(new()
            {
                Since = history.Seconds, Until = EndOf(history.Seconds), Bodies = 1, Soldier = i,
                Instance = new(new EntityId(FirstIdentity + _next++ % 0x0100_0000u, 1), place, squad.Mesh, squad.Material, squad.Visibility, entity.Index,
                    new(squad.Selectable.Owner, ControllableEntityCategory.None), UnitFeature: squad.UnitFeature with { DamageState = UnitPresentationDamageState.Intact }),
                Soldiers = SquadMovement.Alone(i, hit.Fell(before[i], feet, SquadMovement.YawOf(rotation), surroundings))
            });
        }
    }

    /// <summary>The soldiers of a squad that was just destroyed stay with its wreck.</summary>
    internal void AddWreck(EntityId wreck, SquadSoldiers soldiers, double seconds)
    {
        if (_fallen.Exists(known => known.Wreck == wreck)) return;
        int bodies = 0;
        foreach (Soldier soldier in soldiers.All) if (soldier.IsPresent) bodies++;
        Add(new() { Since = seconds, Until = EndOf(seconds), Bodies = bodies, Wreck = wreck });
    }

    /// <summary>Metres that the soldiers of a destroyed squad have sunk, or null if they are gone. What they carried stays.</summary>
    internal float? SunkOf(EntityId wreck, double seconds)
    {
        foreach (Entry entry in _fallen) if (entry.Wreck == wreck) return seconds < entry.Until ? Sunk(entry, seconds) : null;
        return null;
    }

    internal void AddTo(InstanceListBuilder instances, double seconds, Func<Vector3, bool> isVisible)
    {
        Remove(entry => seconds < entry.Since || seconds >= entry.Until);
        foreach (Entry entry in _fallen)
        {
            if (entry.Soldiers is null || !isVisible(entry.Instance.Transform.Position)) continue;
            SquadSoldiers soldiers = SquadMovement.Lying(entry.Soldiers, Math.Min(1, (seconds - entry.Since) / FallSeconds), Sunk(entry, seconds));
            instances.Add(entry.Instance with
            {
                MechanicalPose = new MechanicalPose(true, 0, 0, seconds, -1, 0, 0) { Infantry = soldiers[entry.Soldier].Pose with { Action = InfantryAction.Death, Soldiers = soldiers } }
            });
        }
    }

    private void Add(Entry entry)
    {
        _fallen.Add(entry); Count += entry.Bodies;
        // The oldest ones come first in the list.
        int remaining = Count;
        foreach (Entry old in _fallen)
        {
            if (remaining <= Crowded) break;
            old.Until = Math.Min(old.Until, Math.Max(entry.Since, old.Since + FallSeconds) + SinkSeconds); remaining -= old.Bodies;
        }
        while (Count > Maximum) { Count -= _fallen[0].Bodies; _fallen.RemoveAt(0); }
    }

    private void Remove(Predicate<Entry> gone) { _fallen.RemoveAll(gone); Count = 0; foreach (Entry entry in _fallen) Count += entry.Bodies; }
    private double EndOf(double since) => since + (Stay ? Seconds : FallSeconds + SinkSeconds);
    private static float Sunk(Entry entry, double seconds) => (float)Math.Clamp((seconds - entry.Until + SinkSeconds) / SinkSeconds, 0, 1) * SinkMeters;
}
