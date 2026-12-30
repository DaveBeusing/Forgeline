using System.Globalization;
using System.Numerics;
using System.Resources;
using ForgeLine.Core;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>A selected own unit with a rank, and the point above it for its mark.</summary>
public readonly record struct RankView(EntityId Unit, Vector3 Top, UnitRank Rank);

/// <summary>The selected own units that have earned a rank.</summary>
public sealed record RankSnapshot(IReadOnlyList<RankView> Units)
{
    public const int MaximumMarks = 64;
    internal static readonly Vector4 Color = new(.98f, .80f, .36f, 1);
    internal static readonly Vector4 Edge = new(.05f, .05f, .04f, 1);
    /// <summary>Above the heads of standing soldiers.</summary>
    private const float LowestMarkMeters = 2.2f;
    public static RankSnapshot Empty { get; } = new([]);

    internal static RankSnapshot Capture(EntityRegistry entities, PlayerId player, IReadOnlyList<EntityId> selected)
    {
        List<RankView>? units = null;
        foreach (EntityId unit in selected)
        {
            UnitRank rank = UnitExperienceRules.RankOf(entities, unit);
            if (rank == UnitRank.None || !entities.TryGetComponent(unit, out ControllableEntity control) || control.Owner != player ||
                entities.HasComponent<Passenger>(unit) || !entities.TryGetComponent(unit, out WorldTransform pose)) continue;
            (units ??= []).Add(new(unit, pose.Position + Vector3.UnitY * (MathF.Max(LowestMarkMeters, MathF.Abs(pose.Scale.Y) * .5f)), rank));
            if (units.Count == MaximumMarks) break;
        }
        return units is null ? Empty : new(units);
    }
}

/// <summary>What the player reads about ranks and results.</summary>
public static class RankText
{
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.RankText", typeof(RankText).Assembly);

    public static string Name(UnitRank rank) => Get(rank.ToString());

    public static string Of(UnitRank rank) => Format("Rank", Name(rank));

    /// <summary>The rank, what the unit has destroyed, and how far it is on the way to the next rank.</summary>
    public static string Results(in UnitExperience experience)
    {
        UnitRank rank = experience.Rank;
        string text = Format("Results", Name(rank), experience.Destroyed, experience.DamageDealt);
        if (rank == UnitRank.Elite) return text;
        double from = UnitExperienceRules.PointsFor(rank), to = UnitExperienceRules.PointsFor(rank + 1);
        return text + Format("Next", Math.Floor((experience.Points - from) / (to - from) * 100), Name(rank + 1));
    }

    public static string Bonuses(in UnitExperience experience) =>
        Format("Bonuses", 100 * experience.PerRank.Reload * (int)experience.Rank, 100 * experience.PerRank.Recovery * (int)experience.Rank, 100 * experience.PerRank.Sight * (int)experience.Rank);

    /// <summary>One line of the report after the match.</summary>
    public static string Report(MatchDebriefUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        return Format("Report", Get(unit.Own ? "Own" : "Enemy"), unit.Name.ToUpperInvariant(), Name(unit.Rank), unit.Destroyed, unit.DamageDealt, unit.DamageSurvived) + (unit.Lost ? Get("Lost") : "");
    }

    /// <summary>The enemy commander in the report after the match.</summary>
    public static string EnemyCommander(OpponentCommanderId commander) => Get("Commander" + commander);

    private static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    private static string Format(string key, params object[] values) => string.Format(CultureInfo.InvariantCulture, Get(key), values);
}
