using ForgeLine.Game;

namespace ForgeLine.UI;

public readonly record struct NewGameConfiguration(string MapName, string FactionName, ulong Seed, MatchDaylight Daylight = MatchDaylight.ClearDay)
{
    /// <summary>The commander of the opponent. Nothing means that the seed draws one.</summary>
    public OpponentCommanderId? Commander { get; init; }
    /// <summary>The points that win a Front Line match. Zero means Annihilation.</summary>
    public int PointGoal { get; init; }
    /// <summary>The size and timing of the attacks when a town is held. Nothing in every other match.</summary>
    public OpponentDifficultyId? HoldTheLine { get; init; }
}

public sealed record NewGameScenarioOption(string Key, string DisplayName, bool Available, string? Error = null, string Description = "");

/// <param name="Climates">Each climate with the key of the match that has it.</param>
/// <param name="Minutes">How long a match usually takes.</param>
/// <param name="Credit">Who made the data of the place.</param>
public sealed record NewGamePlaceOption(string Id, string DisplayName, string Country, (int From, int To) Minutes, string Credit,
    IReadOnlyList<(string BiomeProfileId, string Key)> Climates, bool Available = true, string? Error = null);

public sealed class NewGameModel
{
    public const string PrototypeMapName = "Central Divide";
    public const string DirectorateFactionName = "Directorate";
    public const ulong DefaultSeed = 17;
    private NewGameScenarioOption[] _scenarios;
    private int _selected;

    public NewGameModel(IReadOnlyList<NewGameScenarioOption>? scenarios = null, IReadOnlyList<NewGamePlaceOption>? places = null)
    {
        Places = places ?? [];
        _scenarios = Copy(scenarios ?? [new("central-divide.directorate.v1", PrototypeMapName, true)]);
        Configuration = new(SelectedScenario.DisplayName, DirectorateFactionName, DefaultSeed);
        FocusedRow = SeedRow;
    }

    public NewGameConfiguration Configuration { get; private set; }
    public IReadOnlyList<NewGameScenarioOption> Scenarios => Array.AsReadOnly(_scenarios);
    public NewGameScenarioOption SelectedScenario => _scenarios[_selected];
    /// <summary>The real places. Without any the group does not appear.</summary>
    public IReadOnlyList<NewGamePlaceOption> Places { get; private set; }
    public NewGamePlaceOption? SelectedPlace => Places.Count > 0 ? Places[_place] : null;
    public (string BiomeProfileId, string Key)? SelectedClimate => SelectedPlace is { } place ? place.Climates[_climate] : null;
    private int _place, _climate;
    public bool SeedSelectAll { get; set; } = true;
    public int FocusedRow { get; private set; } = 1;
    public int VisibleCapacity { get; set; } = 7;
    public int RowCount => MapKind == SkirmishMapKind.Generated ? GeneratedRowCount : MapKind == SkirmishMapKind.Places ? PlaceRowCount : 7 + (string.IsNullOrEmpty(SelectedScenario.Description) ? 0 : 1);
    public int SeedRow => MapKind == SkirmishMapKind.Generated ? 1 : RowCount - 2;
    public int MapKindRow => MapKind == SkirmishMapKind.Generated ? 0 : RowCount - 1;
    public int DaylightRow => MapKind == SkirmishMapKind.Generated ? 11 : RowCount - 3;
    public int CommanderRow => MapKind == SkirmishMapKind.Generated ? 12 : RowCount - 4;
    public int MatchTypeRow => MapKind == SkirmishMapKind.Generated ? 13 : RowCount - 5;
    /// <summary>The first rows of a real place. The others stand in the same order as those of an authored map.</summary>
    public const int PlaceRow = 0, PlaceClimateRow = 1, PlaceRowCount = 7;
    // The rows of a generated map. Every choice between the first and the last one changes with left and right.
    public const int PresetRow = 2, SizeRow = 3, ProfileRow = 4, SettlementsRow = 5, ClimateRow = 6, ForestRow = 7, HillsRow = 8, WaterRow = 9, StartsRow = 10,
        RandomizeRow = 15, RandomCombinationRow = 16, FavoriteRow = 17, FavoriteNameRow = 18, SaveFavoriteRow = 19, RemoveFavoriteRow = 20,
        CopyRow = 21, PasteRow = 22, FirstHashRow = 25, GeneratedRowCount = 33;
    public const int FirstChoiceRow = PresetRow, LastChoiceRow = StartsRow;
    /// <summary>The first rows of the four groups of a generated map: the place, the conditions, templates and favorites, and the check.</summary>
    public static IReadOnlyList<int> Groups { get; } = [0, ForestRow, RandomizeRow, PasteRow + 1];
    public int FocusedGroup => Groups.Count(first => first <= FocusedRow) - 1;
    private int _firstRow;
    /// <summary>The rows only move when the focus leaves them.</summary>
    public int VisibleStart
    {
        get
        {
            int capacity = Math.Clamp(VisibleCapacity, 1, 7);
            return Math.Clamp(Math.Clamp(_firstRow, FocusedRow - capacity + 1, FocusedRow), 0, Math.Max(0, RowCount - capacity));
        }
    }
    public void FocusRow(int row)
    {
        int first = VisibleStart;
        FocusedRow = Math.Clamp(row, 0, RowCount - 1);
        _firstRow = first;
        _firstRow = VisibleStart;
    }
    public void FocusGroup(int group)
    {
        _firstRow = FocusedRow = Groups[group];
        _firstRow = VisibleStart;
    }
    public void MoveFocus(int direction) => FocusRow((FocusedRow + Math.Sign(direction) + RowCount) % RowCount);
    public SkirmishMapKind MapKind { get; private set; }
    public SeededSkirmishModel Generated { get; } = new();
    public bool CanStartSelectedScenario => MapKind switch
    {
        SkirmishMapKind.Authored => SelectedScenario.Available,
        SkirmishMapKind.Places => SelectedPlace is { Available: true },
        _ => Generated.Ready
    };
    public void SelectMapKind(SkirmishMapKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (!Generated.Busy) { MapKind = kind; _firstRow = 0; FocusedRow = kind switch { SkirmishMapKind.Generated => 1, SkirmishMapKind.Places => PlaceRow, _ => SeedRow }; }
    }

    /// <summary>The next group of maps.</summary>
    public void MoveMapKind(int direction)
    {
        int count = Places.Count > 0 ? 3 : 2;
        SelectMapKind((SkirmishMapKind)(((int)MapKind + Math.Sign(direction) + count) % count));
    }

    public void MovePlace(int direction)
    {
        if (SelectedClimate is not { } before) return;
        _place = (_place + Math.Sign(direction) + Places.Count) % Places.Count;
        // The climate stays if the other place has it too.
        _climate = Math.Max(0, Places[_place].Climates.ToList().FindIndex(climate => climate.BiomeProfileId == before.BiomeProfileId));
    }

    public void AdjustPlaceClimate(int direction)
    {
        if (SelectedPlace is { } place) _climate = (_climate + Math.Sign(direction) + place.Climates.Count) % place.Climates.Count;
    }
    public static bool CanStart => true;

    public void SetSeed(ulong seed) => Configuration = Configuration with { Seed = seed };

    public void AdjustDaylight(int direction)
    {
        int count = Enum.GetValues<MatchDaylight>().Length;
        if (!Generated.Busy) Configuration = Configuration with { Daylight = (MatchDaylight)(((int)Configuration.Daylight + Math.Sign(direction) + count) % count) };
    }

    public void AdjustCommander(int direction)
    {
        if (Generated.Busy) return;
        // The first choice is the draw, the commanders follow in their order.
        int count = OpponentCommanders.All.Count + 1;
        int next = ((int)(Configuration.Commander ?? OpponentCommanderId.None) + Math.Sign(direction) + count) % count;
        Configuration = Configuration with { Commander = next == 0 ? null : (OpponentCommanderId)next };
    }

    public void AdjustMatchType(int direction)
    {
        if (Generated.Busy) return;
        // Annihilation is the first choice, one Front Line match for each point goal and one Hold the Line match for each difficulty follow.
        (int Goal, OpponentDifficultyId? Attacks)[] choices = [(0, null), .. FrontLineRules.PointGoals.Select(goal => (goal, (OpponentDifficultyId?)null)),
            .. HoldTheLineRules.Difficulties.Select(difficulty => (0, (OpponentDifficultyId?)difficulty))];
        int now = Math.Max(0, Array.IndexOf(choices, (Configuration.PointGoal, Configuration.HoldTheLine)));
        (int goal, OpponentDifficultyId? attacks) = choices[(now + Math.Sign(direction) + choices.Length) % choices.Length];
        Configuration = Configuration with { PointGoal = goal, HoldTheLine = attacks };
    }

    public void RefreshScenarios(IReadOnlyList<NewGameScenarioOption> scenarios)
    {
        string selected = SelectedScenario.Key;
        _scenarios = Copy(scenarios);
        _selected = Math.Max(0, Array.FindIndex(_scenarios, option => option.Key == selected));
        Configuration = Configuration with { MapName = SelectedScenario.DisplayName };
        if (MapKind == SkirmishMapKind.Authored) FocusedRow = SeedRow;
    }

    public void RefreshPlaces(IReadOnlyList<NewGamePlaceOption> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        string? id = SelectedPlace?.Id;
        int climate = _climate;
        Places = places;
        _place = Math.Max(0, places.ToList().FindIndex(place => place.Id == id));
        _climate = SelectedPlace is { } place && place.Id == id && climate < place.Climates.Count ? climate : 0;
        if (MapKind == SkirmishMapKind.Places && places.Count == 0) SelectMapKind(SkirmishMapKind.Authored);
    }

    public void MoveScenario(int direction)
    {
        _selected = Math.Clamp(_selected + Math.Sign(direction), 0, _scenarios.Length - 1);
        Configuration = Configuration with { MapName = SelectedScenario.DisplayName };
        if (MapKind == SkirmishMapKind.Authored) FocusedRow = SeedRow;
    }

    private static NewGameScenarioOption[] Copy(IReadOnlyList<NewGameScenarioOption> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count is < 1 or > 16 || options.Any(o => o is null || string.IsNullOrWhiteSpace(o.Key) || string.IsNullOrWhiteSpace(o.DisplayName)) ||
            options.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() != options.Count)
            throw new ArgumentException("Scenario choices must be bounded and have unique keys.", nameof(options));
        return options.ToArray();
    }

    public static GameFrontendAction Start() => GameFrontendAction.StartMatch;
    public static GameFrontendAction Back() => GameFrontendAction.Back;
}
