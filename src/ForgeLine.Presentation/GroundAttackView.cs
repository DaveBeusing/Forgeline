using System.Globalization;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>The selected aircraft with loads, counted by what their crew hangs below the wings next.</summary>
public readonly record struct AircraftLoadSelection(int All, int Bombs, int Clusters, int Rockets)
{
    internal AircraftLoadSelection With(in AircraftPayload payload) => new(All + 1, Bombs + (payload.Wanted == AircraftLoad.Bombs ? 1 : 0),
        Clusters + (payload.Wanted == AircraftLoad.Clusters ? 1 : 0), Rockets + (payload.Wanted == AircraftLoad.Rockets ? 1 : 0));

    /// <summary>How many a load would change.</summary>
    public int NotSetTo(AircraftLoad load) => All - load switch { AircraftLoad.Bombs => Bombs, AircraftLoad.Clusters => Clusters, AircraftLoad.Rockets => Rockets, _ => All };
}

public static class GroundAttackText
{
    /// <summary>What hangs below the wings and what the gun has left, or nothing for other units.</summary>
    internal static string StatusOf(EntityRegistry entities, EntityId unit)
    {
        if (!entities.TryGetComponent(unit, out AircraftPayload payload)) return string.Empty;
        string rounds = string.Create(CultureInfo.InvariantCulture, $"{payload.Left} {NameOf(payload.Load)} / {payload.Rounds} ROUNDS");
        return payload.Wanted == payload.Load ? rounds : $"{rounds} / {payload.Wanted switch { AircraftLoad.Clusters => "SMALL BOMBS NEXT", AircraftLoad.Rockets => "ROCKETS NEXT", _ => "BOMBS NEXT" }}";
    }

    private static string NameOf(AircraftLoad load) => load switch { AircraftLoad.Clusters => "SMALL BOMBS", AircraftLoad.Rockets => "ROCKETS", _ => "BOMBS" };

    /// <summary>Whether it falls or flies from below the wings of an aircraft.</summary>
    internal static bool IsLoad(WeaponId weapon) => IsBomb(weapon) || weapon == DirectorateContent.WeaponIds.AircraftRocket;
    internal static bool IsBomb(WeaponId weapon) => weapon == DirectorateContent.WeaponIds.Bomb || weapon == DirectorateContent.WeaponIds.SmallBomb;
}
