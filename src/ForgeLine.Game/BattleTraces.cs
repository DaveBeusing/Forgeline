using System.Numerics;
using System.Runtime.InteropServices;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// What a battle leaves on the ground: craters, burnt earth, the tracks of vehicles and the things that lie around after a fight. Every side has a
/// list of its own with the traces that it has seen. What happens out of sight is added when somebody looks there.
/// The traces belong to the match, so they are the same after a save is loaded. They change neither movement nor cover.
/// </summary>
public sealed class BattleTraces : ISimulationSystem
{
    /// <summary>More traces than this never wait to be found by a side. The oldest one goes first.</summary>
    public const int MaximumUnseen = 512;
    /// <summary>How many shots of soldiers in one square leave something behind, and how often this can happen there.</summary>
    public const int ShotsPerLitter = 30, MaximumLitterPerSquare = 3;
    public const float FightSquareMeters = 16;
    private const int MaximumFights = 1_024;
    // A square is quiet after a minute without a shot. The next fight there counts from the start.
    private const ulong QuietTicks = 1_200, LookEvery = 8;
    private const float BurstHeightMeters = 3;
    // A piece of a track is at least this long. Longer ones than the second did not come from driving.
    private const float TrackMeters = 4, LongestTrackMeters = 30, TrackShare = .37f;

    private readonly CombatRuntime _combat;
    private readonly FactionIntelligenceStore _intelligence;
    private readonly ITerrainQuery _terrain;
    private readonly (FactionId Faction, Side Side)[] _sides;
    private readonly SortedDictionary<(int Z, int X), Fight> _fights = [];
    private readonly List<EntityId> _falling = [];
    private Dictionary<EntityId, Vector2> _driving = [], _drove = [];
    private SimulationTick? _lastTick;

    public BattleTraces(CombatRuntime combat, FactionIntelligenceStore intelligence, ITerrainQuery terrain, IEnumerable<FactionId> factions)
    {
        _combat = combat ?? throw new ArgumentNullException(nameof(combat));
        _intelligence = intelligence ?? throw new ArgumentNullException(nameof(intelligence));
        _terrain = terrain ?? throw new ArgumentNullException(nameof(terrain));
        ArgumentNullException.ThrowIfNull(factions);
        _sides = [.. factions.Distinct().OrderBy(static faction => faction.Value).Select(static faction => (faction, new Side()))];
    }

    public SimulationPhase Phase => SimulationPhase.SnapshotEvents;

    public bool HasTraces => _fights.Count > 0 || _sides.Any(static side => side.Side.Unseen.Count > 0 || side.Side.Known.Capture().Count > 0 || side.Side.Tracks.Count > 0);

    /// <summary>The traces that a side has seen.</summary>
    public GroundMarkField Of(FactionId faction)
    {
        foreach ((FactionId known, Side side) in _sides) if (known == faction) return side.Known;
        throw new ArgumentOutOfRangeException(nameof(faction));
    }

    /// <summary>The tracks of vehicles that a side has seen driving.</summary>
    public GroundTrackField TracksOf(FactionId faction)
    {
        foreach ((FactionId known, Side side) in _sides) if (known == faction) return side.Tracks;
        throw new ArgumentOutOfRangeException(nameof(faction));
    }

    public void Execute(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_lastTick == context.Tick) return;
        _lastTick = context.Tick;
        bool lost = false;
        foreach (CombatEvent item in _combat.Events)
        {
            if (item.Tick != context.Tick) continue;
            if (item.Type == CombatEventType.Impact) { if (ImpactOf(item) is { } mark) Add(mark.Kind, item.Position, mark.Radius, mark.Strength, BurstHeightMeters); }
            else if (item.Type == CombatEventType.ShotFired) Shoot(context, item);
            else if (item.Type == CombatEventType.EntityDestroyed) lost = true;
        }
        if (lost) Bury(context);
        for (int i = _falling.Count; i-- > 0;)
        {
            if (context.Entities.HasComponent<FallingWreck>(_falling[i])) continue;
            Burn(context.Entities, _falling[i]);
            _falling.RemoveAt(i);
        }
        if (context.Tick.Value % LookEvery != 0) return;
        foreach ((FactionId faction, Side side) in _sides) Look(faction, side);
        Drive(context.Entities);
    }

    /// <summary>The trace of a shell, or nothing for bullets.</summary>
    public static (GroundMarkKind Kind, float Radius, float Strength)? ImpactOf(in CombatEvent impact)
    {
        WeaponId weapon = impact.Weapon;
        if (weapon == DirectorateContent.WeaponIds.MobileArtillery) return (GroundMarkKind.Crater, 5, .95f);
        if (weapon == DirectorateContent.WeaponIds.Bomb) return (GroundMarkKind.Crater, 6.5f, 1);
        if (weapon == DirectorateContent.WeaponIds.SmallBomb) return (GroundMarkKind.Scorch, 1.8f, .7f);
        if (weapon == DirectorateContent.WeaponIds.AircraftRocket) return (GroundMarkKind.Scorch, 2.8f, .8f);
        if (weapon == DirectorateContent.WeaponIds.Mortar) return (GroundMarkKind.Crater, 2.2f, .85f);
        if (weapon == DirectorateContent.WeaponIds.HandGrenade) return (GroundMarkKind.Scorch, 1.3f, .7f);
        bool missile = weapon == DirectorateContent.WeaponIds.AntiTankMissile || weapon == DirectorateContent.WeaponIds.VehicleMissile || weapon == DirectorateContent.WeaponIds.AttackDrone;
        // Whatever hits a target digs no hole below it.
        if (missile) return impact.Target.IsValid ? (GroundMarkKind.Scorch, 2.2f, .7f) : (GroundMarkKind.Crater, 3.3f, .9f);
        return weapon == DirectorateContent.WeaponIds.MainBattleCannon || weapon == DirectorateContent.WeaponIds.LightCannon || weapon == DirectorateContent.WeaponIds.HeavyCannon
            ? (GroundMarkKind.Scorch, 2.2f, .7f) : null;
    }

    private void Shoot(SimulationContext context, in CombatEvent shot)
    {
        if (!context.Entities.IsAlive(shot.Source) || !context.Entities.TryGetComponent(shot.Source, out UnitIdentity unit) ||
            !UnitRoles.IsInfantry(unit.UnitId) || !context.Entities.TryGetComponent(shot.Source, out WorldTransform shooter)) return;
        Vector3 place = shooter.Position;
        (int, int) square = ((int)MathF.Floor(place.Z / FightSquareMeters), (int)MathF.Floor(place.X / FightSquareMeters));
        ulong tick = context.Tick.Value;
        if (!_fights.TryGetValue(square, out Fight fight))
        {
            if (_fights.Count == MaximumFights) return;
        }
        else if (tick > fight.LastTick + QuietTicks) fight = fight with { Shots = 0 };
        fight = new(fight.Shots + 1, fight.Litter, tick);
        if (fight.Shots >= ShotsPerLitter && fight.Litter < MaximumLitterPerSquare)
        {
            fight = new(0, fight.Litter + 1, tick);
            // Crews with large weapons leave crates, the others only cartridge cases and magazines.
            bool heavy = shot.Weapon == DirectorateContent.WeaponIds.MachineGun || shot.Weapon == DirectorateContent.WeaponIds.AntiTankMissile || shot.Weapon == DirectorateContent.WeaponIds.Mortar;
            Add(GroundMarkKind.Litter, place + Beside(place, (uint)fight.Litter) * 2.5f, 2.2f, .5f, variant: heavy ? (byte)1 : (byte)0);
        }
        _fights[square] = fight;
    }

    private void Bury(SimulationContext context)
    {
        foreach (EntityId wreck in context.Entities.Query<UnitWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (context.Entities.GetComponent<UnitWreckPresentationIdentity>(wreck).DestroyedTick != context.Tick.Value) continue;
            if (context.Entities.HasComponent<FallingWreck>(wreck)) _falling.Add(wreck);
            else Burn(context.Entities, wreck);
        }
        foreach (EntityId ruin in context.Entities.Query<BuildingWreckPresentationIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (context.Entities.GetComponent<BuildingWreckPresentationIdentity>(ruin).DestroyedTick != context.Tick.Value) continue;
            WorldTransform place = context.Entities.GetComponent<WorldTransform>(ruin);
            float size = MathF.Max(MathF.Abs(place.Scale.X), MathF.Abs(place.Scale.Z));
            Add(GroundMarkKind.Burnt, place.Position, Math.Clamp(size * .85f, 6, GroundMark.MaximumRadiusMeters), .9f);
        }
    }

    private void Burn(EntityRegistry entities, EntityId wreck)
    {
        if (!entities.IsAlive(wreck)) return;
        UnitId unit = entities.GetComponent<UnitWreckPresentationIdentity>(wreck).UnitId;
        Vector3 place = entities.GetComponent<WorldTransform>(wreck).Position;
        if (UnitRoles.IsInfantry(unit)) Add(GroundMarkKind.Litter, place, 2.2f, .5f, variant: 2);
        else if (UnitRoles.Of(unit).Has(UnitRole.Drone)) Add(GroundMarkKind.Burnt, place, 2.5f, .8f);
        else
        {
            Add(GroundMarkKind.Burnt, place, 6.5f, .9f);
            Add(GroundMarkKind.Litter, place + Beside(place, 7) * 5, 2.2f, .5f, variant: 3);
        }
    }

    /// <param name="height">A burst higher above the ground than this leaves nothing.</param>
    private void Add(GroundMarkKind kind, Vector3 place, float radius, float strength, float height = float.MaxValue, byte variant = 0)
    {
        if (!float.IsFinite(place.X) || !float.IsFinite(place.Z) || !_terrain.TrySampleHeight(place.X, place.Z, out float ground) || place.Y > ground + height) return;
        Vector3 normal = _terrain.TrySampleNormal(place.X, place.Z, out Vector3 sampled) && sampled.Y > 0 ? Vector3.Normalize(sampled) : Vector3.UnitY;
        if (kind == GroundMarkKind.Crater) variant = (byte)(Chance(place, 3) * GroundMark.CraterVariants);
        var mark = new GroundMark(kind, place with { Y = ground }, normal, radius, strength) { Variant = variant };
        foreach ((FactionId faction, Side side) in _sides)
        {
            if (Sees(faction, mark)) { side.Known.Add(mark); continue; }
            if (side.Unseen.Count == MaximumUnseen) side.Unseen.RemoveAt(0);
            side.Unseen.Add(mark);
        }
    }

    private void Look(FactionId faction, Side side)
    {
        int kept = 0;
        for (int i = 0; i < side.Unseen.Count; i++)
        {
            GroundMark mark = side.Unseen[i];
            if (Sees(faction, mark)) side.Known.Add(mark); else side.Unseen[kept++] = mark;
        }
        side.Unseen.RemoveRange(kept, side.Unseen.Count - kept);
    }

    private bool Sees(FactionId faction, in GroundMark mark) => Sees(faction, mark.Position);

    private bool Sees(FactionId faction, Vector3 place) =>
        _intelligence.GetTerrainState(faction, _intelligence.WorldToCell(place)) == IntelligenceState.Visible;

    // Adds a piece of track behind every vehicle that has come far enough.
    private void Drive(EntityRegistry entities)
    {
        foreach (EntityId vehicle in entities.Query<UnitIdentity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            UnitIdentity unit = entities.GetComponent<UnitIdentity>(vehicle);
            if (unit.Roles.Has(UnitRole.Infantry | UnitRole.Drone) || entities.HasComponent<AirMovementState>(vehicle)) continue;
            WorldTransform place = entities.GetComponent<WorldTransform>(vehicle);
            Vector2 now = new(place.Position.X, place.Position.Z);
            if (!_driving.TryGetValue(vehicle, out Vector2 before)) { _drove[vehicle] = now; continue; }
            float way = Vector2.DistanceSquared(before, now);
            if (way < TrackMeters * TrackMeters) { _drove[vehicle] = before; continue; }
            _drove[vehicle] = now;
            // On a bridge the vehicle is above the ground.
            if (way > LongestTrackMeters * LongestTrackMeters || !_terrain.TrySampleHeight(now.X, now.Y, out float ground) || place.Position.Y - ground > MathF.Abs(place.Scale.Y) / 2 + .6f) continue;
            bool known = entities.TryGetComponent(vehicle, out IntelligenceSignature signature);
            // Tracks end below the vehicle and not in front of it.
            Vector2 back = Vector2.Normalize(now - before) * (MathF.Abs(place.Scale.Z) * .3f);
            foreach ((FactionId faction, Side side) in _sides)
                if (known && faction == signature.Faction || Sees(faction, place.Position))
                    side.Tracks.Add(before - back, now - back, MathF.Abs(place.Scale.X) * TrackShare, unit.UnitId);
        }
        (_driving, _drove) = (_drove, _driving);
        _drove.Clear();
    }


    // A number from zero up to one that belongs to the place, the same on every computer.
    private static float Chance(Vector3 place, uint salt)
    {
        uint value = ((uint)(int)MathF.Floor(place.X * 4) * 73_856_093u) ^ ((uint)(int)MathF.Floor(place.Z * 4) * 19_349_663u) ^ salt * 83_492_791u;
        value ^= value >> 16; value *= 0x7feb352d; value ^= value >> 15; value *= 0x846ca68b; value ^= value >> 16;
        return (value >> 8) / (float)(1 << 24);
    }

    // A step to one of eight sides. Whole numbers are the same everywhere, a sine is not.
    private static Vector3 Beside(Vector3 place, uint salt)
    {
        int turn = (int)(Chance(place, salt) * 8);
        return new(turn is 0 or 1 or 7 ? 1 : turn is 3 or 4 or 5 ? -1 : 0, 0, turn is 1 or 2 or 3 ? 1 : turn is 5 or 6 or 7 ? -1 : 0);
    }

    internal readonly record struct SavedMark(ulong Faction, bool Known, GroundMark Mark);
    internal readonly record struct SavedFight(int X, int Z, Fight Fight);

    internal readonly record struct SavedTracks(ulong Faction, int X, int Z, byte[] Pieces);

    internal SavedTracks[] CaptureTracks() => [.. _sides.SelectMany(static side => side.Side.Tracks.Capture()
        .Select(chunk => new SavedTracks(side.Faction.Value, chunk.X, chunk.Z, MemoryMarshal.AsBytes(chunk.Tracks).ToArray())))];

    internal (SavedMark[] Marks, SavedFight[] Fights) CaptureAuthoritative() => (
        [.. _sides.SelectMany(static side => side.Side.Known.Capture().Chunks.SelectMany(static chunk => chunk.Marks.ToArray())
            .Select(mark => new SavedMark(side.Faction.Value, true, mark))
            .Concat(side.Side.Unseen.Select(mark => new SavedMark(side.Faction.Value, false, mark))))],
        [.. _fights.Select(static fight => new SavedFight(fight.Key.X, fight.Key.Z, fight.Value))]);

    internal readonly record struct Fight(int Shots, int Litter, ulong LastTick);

    private sealed class Side
    {
        internal GroundMarkField Known { get; } = new();
        internal GroundTrackField Tracks { get; } = new();
        internal List<GroundMark> Unseen { get; } = [];
    }
}
