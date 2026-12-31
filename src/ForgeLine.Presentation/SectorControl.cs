using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public enum SectorState : byte
{
    /// <summary>Nobody of the own side is there, no enemy is known and most of the sector is out of sight.</summary>
    Unknown,
    /// <summary>Own units or buildings, or mostly in sight, and no known enemy.</summary>
    Secure,
    /// <summary>Own side and known enemies in the same sector, without a clear enemy advantage.</summary>
    Contested,
    /// <summary>Like contested, but the known enemy troops clearly outnumber the own ones.</summary>
    Threatened,
    /// <summary>Known enemies and nobody of the own side.</summary>
    Lost
}

/// <summary>What the player knows about one sector. Counts of troops do not include buildings without a weapon.</summary>
public readonly record struct SectorObservation(bool OwnPresence, int OwnTroops, bool EnemyPresence, int EnemyTroops, float VisibleShare)
{
    /// <summary>Own fighters and air defence that reach the sector, and those of the enemy that are known.</summary>
    public (int Own, int Enemy) Air { get; init; }
}

/// <summary>Who owns a sector in a Front Line match. Both sides always know this.</summary>
public enum SectorHolder : byte { Nobody, Own, Enemy }

/// <summary>The points of a Front Line match from the view of one player.</summary>
public readonly record struct FrontLineScore(int Own, int Enemy, int Goal)
{
    public string Text => HudText.Format("Goal.Points", Own, Enemy, Goal);

    internal static FrontLineScore? Create(FrontLineReadModel? match, PlayerId player)
    {
        if (match is null) return null;
        int own = 0, enemy = 0;
        for (int i = 0; i < match.Players.Count; i++)
            if (match.Players[i] == player) own = match.Points[i];
            else enemy = Math.Max(enemy, match.Points[i]);
        return new(own, enemy, match.PointGoal);
    }
}

/// <summary>The line of the minimap that says how a match with a goal of its own stands.</summary>
public static class MatchGoalText
{
    internal static string? Create(in PlayerExperienceSnapshot experience) =>
        experience.HoldTheLine is { } town ? HoldTheLine(town) : FrontLineScore.Create(experience.FrontLine, experience.Player)?.Text;

    public static string HoldTheLine(HoldTheLineReadModel match)
    {
        ArgumentNullException.ThrowIfNull(match);
        string time = FormattableString.Invariant($"{match.SecondsLeft / 60}:{match.SecondsLeft % 60:00}");
        if (match.CaptureSeconds > 0) return HudText.Format("Goal.TownFalls", HoldTheLineRules.CaptureSeconds - match.CaptureSeconds);
        string from = HudText.Get(match.Direction);
        return match.Phase switch
        {
            HoldTheLinePhase.Attack when match.Attack >= match.Attacks => HudText.Format("Goal.LastAttack", from, time),
            HoldTheLinePhase.Attack => HudText.Format("Goal.Attack", match.Attack, match.Attacks, from),
            HoldTheLinePhase.Over => HudText.Get(match.Held ? "Goal.TownHeld" : "Goal.TownLost"),
            _ => HudText.Format("Goal.NextAttack", match.Attack + 1, match.Attacks, from, time)
        };
    }
}

/// <summary><paramref name="Held"/> is true after the sector was secure with own units or buildings in it.</summary>
public readonly record struct SectorControlReadModel(string Name, Vector3 Position, SectorState State, bool Held,
    SectorObservation Observation)
{
    /// <summary>A sector that never was in own hands cannot be lost.</summary>
    public string Label => Front is { } front
        ? (front.Holder switch { SectorHolder.Own => "OURS", SectorHolder.Enemy => "ENEMY", _ => "OPEN" }) +
            (State is SectorState.Contested or SectorState.Threatened ? " / " + SectorControlRules.Label(State) : "") + (front.Points > 1 ? " / DOUBLE POINTS" : "")
        : State == SectorState.Lost && !Held ? "ENEMY HELD" : SectorControlRules.Label(State);
    /// <summary>The owner in a Front Line match and what the sector is worth. Nothing in every other match.</summary>
    public (SectorHolder Holder, int Points)? Front { get; init; }
    /// <summary>Name and state for the label in the world.</summary>
    public string Caption => $"{Name.ToUpperInvariant()} / {Label}" + (Airspace == AirspaceState.Open ? "" : " / " + AirspaceRules.Label(Airspace));
    /// <summary>Who could stop aircraft over the sector.</summary>
    public AirspaceState Airspace { get; init; }
}

/// <summary>A piece of the front line. <paramref name="TowardsEnemy"/> has length one.</summary>
public readonly record struct FrontLineSegment(Vector3 Start, Vector3 End, Vector2 TowardsEnemy);

public readonly record struct SectorBorderLine(Vector3 Start, Vector3 End);

/// <summary>A sector that recently became threatened or lost.</summary>
/// <param name="Sector">Index of the sector.</param>
/// <param name="Cause">Differs for every change, so a second sector counts as a new alert.</param>
/// <param name="Label">Text of the alert.</param>
/// <param name="Position">Middle of the known enemies in the sector at the moment of the change.</param>
public readonly record struct SectorAlert(int Sector, ulong Cause, string Label, Vector3 Position);

public static class SectorControlRules
{
    /// <summary>A sector counts as watched from this visible share and stops to at the lower one.</summary>
    public const float WatchedShare = .5f, UnwatchedShare = .4f;
    /// <summary>A sector becomes threatened when enemies outnumber own troops by this factor.</summary>
    public const float ThreatRatio = 1.5f;

    /// <summary>The state follows from what is known now. The current state only moves the thresholds, so it does not flicker.</summary>
    public static SectorState Classify(in SectorObservation sector, SectorState current)
    {
        if (!sector.EnemyPresence)
            return sector.OwnPresence || sector.VisibleShare >= (current == SectorState.Secure ? UnwatchedShare : WatchedShare)
                ? SectorState.Secure : SectorState.Unknown;
        if (!sector.OwnPresence) return SectorState.Lost;
        float limit = sector.OwnTroops * (current == SectorState.Threatened ? 1 : ThreatRatio);
        return sector.EnemyTroops > limit ? SectorState.Threatened : SectorState.Contested;
    }

    public static string Label(SectorState state) => state switch
    {
        SectorState.Secure => "SECURE", SectorState.Contested => "CONTESTED",
        SectorState.Threatened => "THREATENED", SectorState.Lost => "LOST", _ => "UNKNOWN"
    };

    public static Vector4 Color(SectorState state) => state switch
    {
        SectorState.Secure => new(.36f, .82f, .52f, 1), SectorState.Contested => new(1, .82f, .3f, 1),
        SectorState.Threatened => new(1, .55f, .18f, 1), SectorState.Lost => new(.95f, .3f, .26f, 1),
        _ => new(.66f, .7f, .72f, 1)
    };

    /// <summary>Which cells of the sector grid a state fills. Every state has its own pattern.</summary>
    public static bool Fills(SectorState state, int x, int z) => state switch
    {
        SectorState.Secure => (x & 3) == 0 && (z & 3) == 0,
        SectorState.Contested => ((x + z) & 1) == 0,
        SectorState.Threatened => ((x + z) & 3) < 2,
        SectorState.Lost => true,
        _ => false
    };
}

/// <summary>State of all sectors and the front line. Built only from own entities and own reconnaissance.</summary>
public sealed class SectorControlSnapshot
{
    internal SectorControlSnapshot(SimulationTick tick, SectorControlReadModel[] sectors, SectorBorderLine[] borders,
        FrontLineSegment[] front, byte[] cells, int columns, int rows)
    {
        Tick = tick;
        Sectors = Array.AsReadOnly(sectors);
        Borders = Array.AsReadOnly(borders);
        Front = Array.AsReadOnly(front);
        Cells = Array.AsReadOnly(cells);
        Columns = columns;
        Rows = rows;
    }

    /// <summary>The tick of the evaluation. It can be up to half a second older than the snapshot around it.</summary>
    public SimulationTick Tick { get; }
    public IReadOnlyList<SectorControlReadModel> Sectors { get; }
    public IReadOnlyList<SectorBorderLine> Borders { get; }
    public IReadOnlyList<FrontLineSegment> Front { get; }
    /// <summary>Sector index of each grid cell, row by row from the smallest X and Z.</summary>
    public IReadOnlyList<byte> Cells { get; }
    public int Columns { get; }
    public int Rows { get; }
}

/// <summary>
/// Follows the sector states of one player over time. A new state must hold for three seconds before it is shown,
/// and the first evaluation of a match or a loaded game raises no alert.
/// </summary>
public sealed class SectorControlTracker
{
    public const float CellMeters = 64;
    /// <summary>The front is drawn only where both sides are at most this far away.</summary>
    public const float FrontReachMeters = 600;
    public const int MaximumFrontSegments = 1024;
    private const int EvaluationsPerSecond = 2, HoldSeconds = 3, AlertSeconds = 15;
    // Sensors do not look at every contact in every tick. A contact this young still counts as seen.
    private const int FreshSeconds = 5;
    private const int RememberUnitSeconds = 60;

    private readonly Dictionary<IntelligenceContactKey, SimulationTick> _gone = [];
    private readonly List<Vector2> _own = [], _enemy = [];
    private readonly List<(Vector2 Place, float Reach)> _ownAir = [], _enemyAir = [];
    private AirspaceState[] _airspace = [];
    private ulong[] _airDifferentSince = [];
    private readonly HashSet<VisibilityCellCoordinate> _visible = [];
    private SimulationSessionId _session;
    private PlayerId _player;
    private SimulationTick _evaluated;
    private BattlefieldSectors? _sectors;
    private SectorBorderLine[] _borders = [];
    private Vector3[] _positions = [];
    private byte[] _cells = [];
    private int _columns, _rows;
    private int[] _ownSeed = [], _enemySeed = [];
    private float[] _seedDistances = [];
    private SectorState[] _states = [];
    private ulong[] _differentSince = [];
    private bool[] _held = [];
    private SectorObservation[] _observations = [];
    private int[] _visibleCells = [], _knownCells = [];
    private Vector2[] _enemySum = [];
    private int[] _enemyCount = [];
    private SectorAlert? _alert;
    private SectorState _alertState;
    private ulong _alertUntil, _changes;

    public SectorControlSnapshot? Current { get; private set; }

    /// <summary>The newest change to threatened or lost, for 15 seconds or until the sector is in own hands again.</summary>
    public SectorAlert? Alert => _alert;

    internal SectorControlSnapshot Update(SimulationContext context, PresentationExtractionContext extraction,
        FactionIntelligenceSnapshot intelligence)
    {
        MatchRuntime scenario = extraction.Scenario;
        SimulationSessionId session = scenario.Simulation.SessionId;
        int rate = scenario.Simulation.Clock.TicksPerSecond;
        if (Current is not null && _session == session && _player == extraction.Player && context.Tick.Value >= _evaluated.Value &&
            context.Tick.Value - _evaluated.Value < (ulong)Math.Max(1, rate / EvaluationsPerSecond)) return Current;
        if (_sectors is null || _session != session || _player != extraction.Player)
            _sectors = BattlefieldSectors.Create(scenario.Battlefield, scenario.Terrain.WorldBounds);
        _own.Clear();
        _ownAir.Clear();
        Span<int> troops = stackalloc int[BattlefieldSectors.MaximumSectors];
        Span<bool> present = stackalloc bool[BattlefieldSectors.MaximumSectors];
        troops.Clear();
        present.Clear();
        EntityRegistry entities = context.Entities;
        foreach (EntityId entity in entities.Query<ControllableEntity, WorldTransform>(QueryIterationOrder.StableByEntityIndex))
        {
            if (entities.GetComponent<ControllableEntity>(entity).Owner != extraction.Player ||
                entities.TryGetComponent(entity, out HealthState health) && health.IsDepleted ||
                entities.TryGetComponent(entity, out Fortification fortification) && !Fortification.HasGun(fortification.Kind)) continue;
            Vector3 position = entities.GetComponent<WorldTransform>(entity).Position;
            var point = new Vector2(position.X, position.Z);
            int sector = _sectors.Find(point.X, point.Y);
            present[sector] = true;
            if (entities.HasComponent<WeaponState>(entity)) troops[sector]++;
            _own.Add(point);
            Vector2 watched = point;
            if (AirspaceRules.ReachOf(entities, entity, ref watched) is > 0 and var reach) _ownAir.Add((watched, reach));
        }
        return Update(session, extraction.Player, context.Tick, rate, _sectors, scenario.Terrain, _own, present, troops, intelligence, scenario.FrontLine?.Capture(), _ownAir);
    }

    /// <summary>Evaluates one moment. The inputs hold everything the result depends on, besides the earlier evaluations.</summary>
    internal SectorControlSnapshot Update(SimulationSessionId session, PlayerId player, SimulationTick tick, int ticksPerSecond,
        BattlefieldSectors sectors, ITerrainQuery terrain, IReadOnlyList<Vector2> own, ReadOnlySpan<bool> ownPresence,
        ReadOnlySpan<int> ownTroops, FactionIntelligenceSnapshot intelligence, FrontLineReadModel? frontLine = null,
        IReadOnlyList<(Vector2 Place, float Reach)>? ownAir = null)
    {
        bool first = _session != session || _player != player || tick.Value < _evaluated.Value || Current is null ||
            !ReferenceEquals(_sectors, sectors) || _states.Length != sectors.Sectors.Length;
        if (first) Reset(session, player, sectors, terrain);
        _evaluated = tick;
        ulong rate = (ulong)Math.Max(1, ticksPerSecond);
        Observe(tick, rate, sectors, ownPresence, ownTroops, intelligence);
        for (int i = 0; i < _airspace.Length; i++)
        {
            _observations[i] = _observations[i] with { Air = (Reaching(ownAir ?? [], sectors, i), Reaching(_enemyAir, sectors, i)) };
            AirspaceState next = AirspaceRules.Classify(_observations[i].Air.Own, _observations[i].Air.Enemy, _airspace[i]);
            if (next == _airspace[i]) _airDifferentSince[i] = tick.Value;
            else if (first || tick.Value - _airDifferentSince[i] >= HoldSeconds * rate) (_airspace[i], _airDifferentSince[i]) = (next, tick.Value);
        }

        if (_alert is { } alert && (tick.Value >= _alertUntil)) _alert = null;
        int changed = 0;
        for (int i = 0; i < _states.Length; i++)
        {
            SectorState next = SectorControlRules.Classify(_observations[i], _states[i]);
            if (next == _states[i]) _differentSince[i] = tick.Value;
            else if (first || tick.Value - _differentSince[i] >= HoldSeconds * rate)
            {
                SectorState previous = _states[i];
                _states[i] = next;
                _differentSince[i] = tick.Value;
                if (!first && _held[i] && next is SectorState.Threatened or SectorState.Lost && next > previous)
                {
                    changed++;
                    // The first sector in map order names the alert when several fall at once.
                    if (changed == 1) Raise(i, next, sectors, terrain, tick.Value + AlertSeconds * rate);
                }
            }
            if (_states[i] == SectorState.Secure && _observations[i].OwnPresence) _held[i] = true;
            else if (_states[i] == SectorState.Unknown) _held[i] = false;
        }
        if (changed > 1 && _alert is { } several)
            _alert = several with { Label = FormattableString.Invariant($"{several.Label} / {changed - 1} MORE") };
        if (_alert is { } active && _states[active.Sector] != _alertState) _alert = null;

        var rows = new SectorControlReadModel[_states.Length];
        for (int i = 0; i < rows.Length; i++)
            rows[i] = (frontLine is { } match && match.Owners.Count == rows.Length
                ? Owned(i, sectors.Sectors[i].Name, player, match)
                : new(sectors.Sectors[i].Name, _positions[i], _states[i], _held[i], _observations[i])) with { Airspace = _airspace[i] };
        FrontLineSegment[] front = rows.Length > 0 && rows[0].Front is not null
            ? CreateOwnedFront(rows, sectors, terrain) : CreateFront(own, sectors.WorldBounds, terrain);
        return Current = new(tick, rows, _borders, front, _cells, _columns, _rows);
    }

    // In a Front Line match the owner is public. What the player knows about the fight in it only shows in own sectors.
    private SectorControlReadModel Owned(int index, string name, PlayerId player, FrontLineReadModel match)
    {
        PlayerId owner = match.Owners[index];
        SectorHolder holder = !owner.IsSpecified ? SectorHolder.Nobody : owner == player ? SectorHolder.Own : SectorHolder.Enemy;
        bool fight = _states[index] is SectorState.Contested or SectorState.Threatened;
        SectorState state = fight ? _states[index] : holder switch
        {
            SectorHolder.Own => _states[index] == SectorState.Lost ? SectorState.Threatened : SectorState.Secure,
            SectorHolder.Enemy => SectorState.Lost,
            _ => SectorState.Unknown
        };
        return new(name, _positions[index], state, holder == SectorHolder.Own, _observations[index]) { Front = (holder, match.SectorPoints[index]) };
    }

    // The front of a Front Line match runs around the own sectors.
    private static FrontLineSegment[] CreateOwnedFront(SectorControlReadModel[] rows, BattlefieldSectors sectors, ITerrainQuery terrain)
    {
        var front = new List<FrontLineSegment>();
        foreach (BattlefieldSectorBorder border in sectors.Borders)
        {
            bool first = rows[border.First].Front?.Holder == SectorHolder.Own, second = rows[border.Second].Front?.Holder == SectorHolder.Own;
            if (first == second) continue;
            Vector2 away = Vector2.Normalize(sectors.Sectors[border.Second].Center - sectors.Sectors[border.First].Center);
            if (second) away = -away;
            int parts = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(border.Start, border.End) / 32));
            Vector3 from = Ground(terrain, border.Start, 1);
            for (int part = 1; part <= parts && front.Count < MaximumFrontSegments; part++)
            {
                Vector3 to = Ground(terrain, Vector2.Lerp(border.Start, border.End, part / (float)parts), 1);
                front.Add(new(from, to, away));
                from = to;
            }
        }
        return [.. front];
    }

    private void Raise(int sector, SectorState state, BattlefieldSectors sectors, ITerrainQuery terrain, ulong until)
    {
        Vector2 point = _enemyCount[sector] > 0 ? _enemySum[sector] / _enemyCount[sector] : sectors.Sectors[sector].Center;
        _alert = new(sector, ++_changes, $"SECTOR {SectorControlRules.Label(state)} / {sectors.Sectors[sector].Name.ToUpperInvariant()}", Ground(terrain, point, 0));
        _alertState = state;
        _alertUntil = until;
    }

    private void Reset(SimulationSessionId session, PlayerId player, BattlefieldSectors sectors, ITerrainQuery terrain)
    {
        _session = session;
        _player = player;
        _sectors = sectors;
        _alert = null;
        _gone.Clear();
        int count = sectors.Sectors.Length;
        _states = new SectorState[count];
        _differentSince = new ulong[count];
        _held = new bool[count];
        _airspace = new AirspaceState[count];
        _airDifferentSince = new ulong[count];
        _observations = new SectorObservation[count];
        _visibleCells = new int[count];
        _knownCells = new int[count];
        _enemySum = new Vector2[count];
        _enemyCount = new int[count];
        _positions = new Vector3[count];
        for (int i = 0; i < count; i++) _positions[i] = Ground(terrain, sectors.Sectors[i].Center, 2);

        AxisAlignedBounds bounds = sectors.WorldBounds;
        _columns = Math.Max(1, (int)MathF.Ceiling((bounds.Maximum.X - bounds.Minimum.X) / CellMeters));
        _rows = Math.Max(1, (int)MathF.Ceiling((bounds.Maximum.Z - bounds.Minimum.Z) / CellMeters));
        _cells = new byte[_columns * _rows];
        for (int z = 0; z < _rows; z++)
            for (int x = 0; x < _columns; x++)
            {
                Vector2 center = Center(bounds, x, z);
                _cells[z * _columns + x] = (byte)sectors.Find(center.X, center.Y);
            }
        _ownSeed = new int[_cells.Length];
        _enemySeed = new int[_cells.Length];
        _seedDistances = new float[_cells.Length];

        var borders = new List<SectorBorderLine>();
        foreach (BattlefieldSectorBorder border in sectors.Borders)
        {
            int parts = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(border.Start, border.End) / 32));
            Vector3 from = Ground(terrain, border.Start, .6f);
            for (int part = 1; part <= parts; part++)
            {
                Vector3 to = Ground(terrain, Vector2.Lerp(border.Start, border.End, part / (float)parts), .6f);
                borders.Add(new(from, to));
                from = to;
            }
        }
        _borders = [.. borders];
    }

    private void Observe(SimulationTick tick, ulong rate, BattlefieldSectors sectors, ReadOnlySpan<bool> ownPresence,
        ReadOnlySpan<int> ownTroops, FactionIntelligenceSnapshot intelligence)
    {
        Array.Clear(_visibleCells);
        Array.Clear(_knownCells);
        Array.Clear(_enemySum);
        Array.Clear(_enemyCount);
        _visible.Clear();
        _enemy.Clear();
        _enemyAir.Clear();
        AxisAlignedBounds bounds = sectors.WorldBounds;
        float size = intelligence.CellSizeMeters;
        foreach (VisibilityCellSnapshot cell in intelligence.Cells)
        {
            int sector = SectorAt(bounds, new((cell.Cell.X + .5f) * size, (cell.Cell.Z + .5f) * size));
            _knownCells[sector]++;
            if (cell.State != IntelligenceState.Visible) continue;
            _visibleCells[sector]++;
        }

        // Only a contact that was not seen for a while needs to know which cells are in sight.
        bool visibleKnown = false;
        bool IsVisible(VisibilityCellCoordinate wanted)
        {
            if (!visibleKnown)
                foreach (VisibilityCellSnapshot cell in intelligence.Cells)
                    if (cell.State == IntelligenceState.Visible) _visible.Add(cell.Cell);
            visibleKnown = true;
            return _visible.Contains(wanted);
        }

        Span<int> troops = stackalloc int[_states.Length];
        troops.Clear();
        foreach (IntelligenceContact contact in intelligence.Contacts)
        {
            if (BattlefieldContactIdentity.IsScenery(contact.IdentityKey)) continue;
            bool building = BattlefieldContactIdentity.IsBuilding(contact.IdentityKey);
            if (contact.LastSeenTick.Value > tick.Value) continue;
            ulong age = tick.Value - contact.LastSeenTick.Value;
            var point = new Vector2(contact.LastKnownPosition.X, contact.LastKnownPosition.Z);
            if (age > FreshSeconds * rate)
            {
                // The place is in sight and the enemy is not there: it left or it was destroyed.
                if (IsVisible(new((int)MathF.Floor(point.X / size), (int)MathF.Floor(point.Y / size))))
                    _gone[contact.ContactKey] = contact.LastSeenTick;
                if (_gone.TryGetValue(contact.ContactKey, out SimulationTick seen) && seen == contact.LastSeenTick ||
                    !building && age > RememberUnitSeconds * rate) continue;
            }
            int sector = sectors.Find(point.X, point.Y);
            _enemy.Add(point);
            if (AirspaceRules.ReachOf(contact, age, rate) is > 0 and var reach) _enemyAir.Add((point, reach));
            _enemySum[sector] += point;
            _enemyCount[sector]++;
            if (!building || BattlefieldContactIdentity.IsGunPosition(contact.IdentityKey)) troops[sector]++;
        }

        for (int i = 0; i < _states.Length; i++)
            _observations[i] = new(ownPresence[i], ownTroops[i], _enemyCount[i] > 0, troops[i],
                _knownCells[i] == 0 ? 0 : _visibleCells[i] / (float)_knownCells[i]);
    }

    /// <summary>Everybody who stands in the sector or reaches its middle.</summary>
    private static int Reaching(IReadOnlyList<(Vector2 Place, float Reach)> units, BattlefieldSectors sectors, int sector)
    {
        int count = 0;
        for (int i = 0; i < units.Count; i++)
            if (Vector2.DistanceSquared(units[i].Place, sectors.Sectors[sector].Center) <= units[i].Reach * units[i].Reach || sectors.Find(units[i].Place.X, units[i].Place.Y) == sector) count++;
        return count;
    }

    private int SectorAt(in AxisAlignedBounds bounds, Vector2 point)
    {
        int x = Math.Clamp((int)((point.X - bounds.Minimum.X) / CellMeters), 0, _columns - 1);
        int z = Math.Clamp((int)((point.Y - bounds.Minimum.Z) / CellMeters), 0, _rows - 1);
        return _cells[z * _columns + x];
    }

    // The front is the line with the same distance to the nearest own and the nearest known enemy position.
    private FrontLineSegment[] CreateFront(IReadOnlyList<Vector2> own, in AxisAlignedBounds bounds, ITerrainQuery terrain)
    {
        if (own.Count == 0 || _enemy.Count == 0) return [];
        Spread(own, _ownSeed, bounds);
        Spread(_enemy, _enemySeed, bounds);
        var front = new List<FrontLineSegment>();
        Span<Vector2> corner = stackalloc Vector2[4], crossing = stackalloc Vector2[4];
        Span<float> lead = stackalloc float[4];
        for (int z = 0; z + 1 < _rows && front.Count < MaximumFrontSegments; z++)
            for (int x = 0; x + 1 < _columns && front.Count < MaximumFrontSegments; x++)
            {
                bool near = false;
                for (int i = 0; i < 4; i++)
                {
                    int cx = x + (i is 1 or 2 ? 1 : 0), cz = z + (i >= 2 ? 1 : 0), cell = cz * _columns + cx;
                    corner[i] = Center(bounds, cx, cz);
                    float ownDistance = Vector2.Distance(corner[i], own[_ownSeed[cell]]);
                    float enemyDistance = Vector2.Distance(corner[i], _enemy[_enemySeed[cell]]);
                    // Positive on the enemy side.
                    lead[i] = ownDistance - enemyDistance;
                    near |= ownDistance <= FrontReachMeters && enemyDistance <= FrontReachMeters;
                }
                if (!near) continue;
                int crossings = 0;
                for (int i = 0; i < 4; i++)
                {
                    int next = (i + 1) & 3;
                    if (lead[i] > 0 == lead[next] > 0) continue;
                    crossing[crossings++] = Vector2.Lerp(corner[i], corner[next], lead[i] / (lead[i] - lead[next]));
                }
                var uphill = new Vector2(lead[1] + lead[2] - lead[0] - lead[3], lead[2] + lead[3] - lead[0] - lead[1]);
                for (int i = 0; i + 1 < crossings; i += 2)
                {
                    Vector2 a = crossing[i], b = crossing[i + 1];
                    if (Vector2.DistanceSquared(a, b) < 1) continue;
                    Vector2 side = Vector2.Normalize(new(a.Y - b.Y, b.X - a.X));
                    if (Vector2.Dot(side, uphill) < 0) side = -side;
                    Vector2 middle = (a + b) * .5f;
                    Vector3 center = Ground(terrain, middle, 1);
                    front.Add(new(Ground(terrain, a, 1), center, side));
                    front.Add(new(center, Ground(terrain, b, 1), side));
                }
            }
        return [.. front];
    }

    /// <summary>Gives every cell the index of the (nearly) nearest point, passed on from neighbour to neighbour.</summary>
    private void Spread(IReadOnlyList<Vector2> points, int[] seeds, in AxisAlignedBounds bounds)
    {
        Array.Fill(seeds, -1);
        AxisAlignedBounds area = bounds;
        Vector2[] places = [.. points];
        float[] distances = _seedDistances;
        void Offer(int x, int z, int seed)
        {
            int cell = z * _columns + x, held = seeds[cell];
            if (seed < 0 || seed == held) return;
            float distance = Vector2.DistanceSquared(places[seed], Center(area, x, z));
            if (held >= 0 && !(distance < distances[cell])) return;
            seeds[cell] = seed;
            distances[cell] = distance;
        }
        for (int i = 0; i < points.Count; i++)
            Offer(Math.Clamp((int)((points[i].X - bounds.Minimum.X) / CellMeters), 0, _columns - 1),
                Math.Clamp((int)((points[i].Y - bounds.Minimum.Z) / CellMeters), 0, _rows - 1), i);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int z = 0; z < _rows; z++)
            {
                for (int x = 0; x < _columns; x++)
                {
                    if (x > 0) Offer(x, z, seeds[z * _columns + x - 1]);
                    if (z == 0) continue;
                    for (int dx = -1; dx <= 1; dx++)
                        if (x + dx >= 0 && x + dx < _columns) Offer(x, z, seeds[(z - 1) * _columns + x + dx]);
                }
                for (int x = _columns - 2; x >= 0; x--) Offer(x, z, seeds[z * _columns + x + 1]);
            }
            for (int z = _rows - 2; z >= 0; z--)
            {
                for (int x = 0; x < _columns; x++)
                {
                    if (x > 0) Offer(x, z, seeds[z * _columns + x - 1]);
                    for (int dx = -1; dx <= 1; dx++)
                        if (x + dx >= 0 && x + dx < _columns) Offer(x, z, seeds[(z + 1) * _columns + x + dx]);
                }
                for (int x = _columns - 2; x >= 0; x--) Offer(x, z, seeds[z * _columns + x + 1]);
            }
        }
    }

    private static Vector2 Center(in AxisAlignedBounds bounds, int x, int z) =>
        new(bounds.Minimum.X + (x + .5f) * CellMeters, bounds.Minimum.Z + (z + .5f) * CellMeters);

    private static Vector3 Ground(ITerrainQuery terrain, Vector2 point, float above) =>
        new(point.X, (terrain.TrySampleHeight(point.X, point.Y, out float height) ? height : 0) + above, point.Y);
}
