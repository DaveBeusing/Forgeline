namespace ForgeLine.Game;

public enum MatchScenarioProfile : byte
{
    Gameplay = 1,
    Validation = 2
}

public sealed record MatchScenarioSettings
{
    public required MatchScenarioProfile Profile { get; init; }

    public required SkirmishStartingStock StartingStock { get; init; }

    public required IReadOnlyDictionary<ulong, SkirmishOpponentConfiguration> OpponentConfigurations { get; init; }

    public required float NavigationCellSizeMeters { get; init; }

    public required int NavigationSectorSizeCells { get; init; }

    public required ulong DistributionRetryDelayTicks { get; init; }

    public required uint DistributionMaximumTransportAttempts { get; init; }

    public required ulong DistributionFairnessAgingTicks { get; init; }

    /// <summary>Look of the match. Clear day is not written, so older saves and replays stay readable and unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public MatchDaylight Daylight { get; init; }

    /// <summary>How the match is won. Annihilation is not written, so older saves and replays stay readable and unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public SkirmishMatchType MatchType { get; init; }

    /// <summary>The points that win a Front Line match. Zero in every other match.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PointGoal { get; init; }

    /// <summary>
    /// In Front Line a sector counts double for Rare Elements, and not for the yard of a contested field. Older saves and
    /// replays do not have it and keep their points.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RareFieldPoints { get; init; }

    /// <summary>Size and timing of the attacks when a town is held. Standard is not written.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public OpponentDifficultyId AttackDifficulty => HoldTheLineDifficulty ?? OpponentDifficultyId.Standard;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OpponentDifficultyId? HoldTheLineDifficulty { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Daylight))
        {
            throw new InvalidOperationException("Match daylight is invalid.");
        }
        if (!Enum.IsDefined(MatchType))
        {
            throw new InvalidOperationException("Match type is invalid.");
        }
        if (MatchType == SkirmishMatchType.FrontLine ? PointGoal is < FrontLineRules.MinimumPointGoal or > FrontLineRules.MaximumPointGoal : PointGoal != 0)
        {
            throw new InvalidOperationException("The point goal does not fit the match type.");
        }
        if (RareFieldPoints && MatchType != SkirmishMatchType.FrontLine)
        {
            throw new InvalidOperationException("Points for Rare Elements do not fit the match type.");
        }
        if (HoldTheLineDifficulty is { } difficulty && (MatchType != SkirmishMatchType.HoldTheLine || !Enum.IsDefined(difficulty)))
        {
            throw new InvalidOperationException("The difficulty of the attacks does not fit the match type.");
        }
        if (!Enum.IsDefined(Profile))
        {
            throw new InvalidOperationException("Match profile is invalid.");
        }
        ArgumentNullException.ThrowIfNull(OpponentConfigurations);
        foreach (var pair in OpponentConfigurations)
        {
            if (pair.Key == 0) throw new InvalidOperationException("Opponent player must be specified.");
            pair.Value.Validate();
        }

        if (!float.IsFinite(NavigationCellSizeMeters) ||
            NavigationCellSizeMeters <= 0.0f)
        {
            throw new InvalidOperationException(
                "Match navigation cell size must be finite and greater than zero.");
        }

        if (NavigationSectorSizeCells < 1)
        {
            throw new InvalidOperationException(
                "Match navigation sector size must be at least one cell.");
        }

        if (DistributionRetryDelayTicks == 0)
        {
            throw new InvalidOperationException(
                "Match distribution retry delay must be greater than zero.");
        }

        if (DistributionMaximumTransportAttempts == 0)
        {
            throw new InvalidOperationException(
                "Match distribution attempt count must be greater than zero.");
        }

        if (DistributionFairnessAgingTicks == 0)
        {
            throw new InvalidOperationException(
                "Match distribution fairness aging must be greater than zero.");
        }
    }

}
