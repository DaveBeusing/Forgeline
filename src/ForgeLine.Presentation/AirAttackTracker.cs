using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Presentation;

/// <param name="Cause">Differs for every wave, so a new one counts as a new alert.</param>
public readonly record struct AirAttackAlert(ulong Cause, string Label, Vector3 Position);

/// <summary>
/// Warns about known enemies in the air and says from where they come. It only reads the knowledge of the own side,
/// so nothing that is still hidden can cause a warning.
/// </summary>
public sealed class AirAttackTracker
{
    /// <summary>A contact counts this long after it was last seen or heard.</summary>
    public const int FreshSeconds = 2;
    /// <summary>After this time without a contact the next one is a new wave.</summary>
    public const int PauseSeconds = 15;

    private static readonly string[] Directions =
        ["NORTH", "NORTHEAST", "EAST", "SOUTHEAST", "SOUTH", "SOUTHWEST", "WEST", "NORTHWEST"];

    private SimulationSessionId _session;
    private PlayerId _player;
    private SimulationTick _tick, _lastSeen;
    private ulong _waves;

    /// <param name="home">The own Command Core. Without it the warning has no direction.</param>
    public AirAttackAlert? Update(SimulationSessionId session, PlayerId player, FactionIntelligenceSnapshot intelligence,
        Vector3? home, int ticksPerSecond)
    {
        ArgumentNullException.ThrowIfNull(intelligence);
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerSecond, 1);
        if (session != _session || player != _player || intelligence.Tick < _tick) _waves = 0;
        (_session, _player, _tick) = (session, player, intelligence.Tick);

        IntelligenceContact? nearest = null;
        float distance = float.PositiveInfinity;
        for (int index = 0; index < intelligence.Contacts.Count; index++)
        {
            IntelligenceContact contact = intelligence.Contacts[index];
            if (!contact.IsAir || _tick.Value - contact.LastSeenTick.Value > (ulong)(FreshSeconds * ticksPerSecond)) continue;
            float away = home is { } core ? Horizontal(contact.LastKnownPosition - core).LengthSquared() : 0;
            if (away >= distance) continue;
            distance = away;
            nearest = contact;
        }

        if (nearest is not { } enemy) return null;
        if (_waves == 0 || _tick.Value - _lastSeen.Value > (ulong)(PauseSeconds * ticksPerSecond)) _waves++;
        _lastSeen = _tick;
        string label = home is { } from ? $"AIR ATTACK / {Direction(Horizontal(enemy.LastKnownPosition - from))}" : "AIR ATTACK";
        return new AirAttackAlert(_waves, label, enemy.LastKnownPosition);
    }

    /// <summary>Uses the same north as the names of places such as North Bridge: towards smaller Z.</summary>
    public static string Direction(Vector2 way)
    {
        float turns = MathF.Atan2(way.X, -way.Y) / MathF.Tau;
        return Directions[((int)MathF.Round(turns * Directions.Length) + Directions.Length) % Directions.Length];
    }

    private static Vector2 Horizontal(Vector3 value) => new(value.X, value.Z);
}
