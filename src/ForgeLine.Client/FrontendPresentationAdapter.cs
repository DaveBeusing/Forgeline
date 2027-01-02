using ForgeLine.Simulation;
using ForgeLine.Graphics;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Presentation;
using ForgeLine.UI;
using ForgeLine.World;

namespace ForgeLine.Client;

internal static class FrontendPresentationAdapter
{
    private static readonly string s_productVersion =
        ClientBuildIdentity.DisplayVersion;

    internal static FrontendSurfaceView Loading(
        FrontendLoadingState state) =>
        FrontendSurfaceView.Loading(
            state.HasFailed ? state.FailureMessage ?? state.Status : state.Status,
            state.HasDeterminateProgress && !state.HasFailed && !state.IsComplete,
            state.Progress) with
        {
            IsError = state.HasFailed,
            LoadingState = state.HasFailed ? FrontendLoadingVisualState.FatalError :
                state.IsComplete ? FrontendLoadingVisualState.Completed :
                FrontendLoadingVisualState.Running
        };

    internal static FrontendSurfaceView MainMenu(
        MainMenuModel menu, LoadGameModel? saves = null)
    {
        ArgumentNullException.ThrowIfNull(menu);

        FrontendMenuEntryView[] entries =
            menu.Items
                .Select(
                    item =>
                        new FrontendMenuEntryView(
                            item.Id,
                            item.Label,
                            item.IsEnabled,
                            string.Equals(
                                item.Id,
                                menu.FocusedId,
                                StringComparison.Ordinal)))
                .ToArray();

        return FrontendSurfaceView.MainMenu(
            entries,
            s_productVersion) with
        {
            Info = saves?.ContinueTarget is { } last ? new("REC", "CONTINUE WITH", [.. Describe(last)]) : null
        };
    }

    internal static FrontendSurfaceView PauseMenu(
        PauseMenuModel menu)
    {
        ArgumentNullException.ThrowIfNull(menu);

        FrontendMenuEntryView[] entries =
            menu.Items
                .Select(
                    item =>
                        new FrontendMenuEntryView(
                            item.Id,
                            item.Label,
                            item.IsEnabled,
                            string.Equals(
                                item.Id,
                                menu.FocusedId,
                                StringComparison.Ordinal)))
                .ToArray();

        return FrontendSurfaceView.PauseMenu(entries);
    }

    /// <summary>Playing time as minutes and seconds, with hours if there are any.</summary>
    internal static string PlayingTime(ulong tick)
    {
        var time = TimeSpan.FromSeconds(tick / (double)FixedTickClock.DefaultTicksPerSecond);
        return time.TotalHours >= 1 ? FormattableString.Invariant($"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}") : FormattableString.Invariant($"{time.Minutes}:{time.Seconds:00}");
    }

    private static string SavedAt(LoadGameEntry entry) => entry.SavedAt?.ToString("g", System.Globalization.CultureInfo.CurrentCulture) ?? "-";

    private static IEnumerable<FrontendPanelLineView> Describe(LoadGameEntry entry)
    {
        yield return new("Map", entry.Place.Length > 0 ? entry.Place : "-");
        yield return new("Playing time", PlayingTime(entry.SavedTick));
        yield return new("Saved", SavedAt(entry));
        if (entry.Situation is not { } situation) yield break;
        yield return new("Units now", $"{situation.Units}");
        yield return new("Buildings now", $"{situation.Buildings}");
        yield return new("Lost so far", $"{situation.Lost}");
    }

    private static IReadOnlyList<(string Name, System.Numerics.Vector4 Color)> MapLegend() =>
    [
        (SeededSkirmishText.Get("LegendOwn"), GeneratedMapPreview.Own), (SeededSkirmishText.Get("LegendOpponent"), GeneratedMapPreview.Opponent),
        (SeededSkirmishText.Get("LegendOre"), GeneratedMapPreview.Ore), (SeededSkirmishText.Get("LegendVolatiles"), GeneratedMapPreview.Volatiles),
        (SeededSkirmishText.Get("LegendSilicates"), GeneratedMapPreview.Silicates), (SeededSkirmishText.Get("LegendRareElements"), GeneratedMapPreview.RareElements)
    ];

    private static string Credit(NewGamePlaceOption place) => SeededSkirmishText.Get("DataCredit") + ": " + place.Credit;

    private static string ClimateName(string? biomeProfileId) => biomeProfileId switch
        { BiomeProfiles.Winter => "Winter", BiomeProfiles.Autumn => "Autumn", BiomeProfiles.Desert => "Desert", _ => "Summer" };

    /// <summary>The situation, the forces and the goal of a new match. The numbers come from the finished map.</summary>
    private static FrontendPanelView Situation(NewGameModel model, MapPreviewPicture? map)
    {
        var lines = new List<FrontendPanelLineView> { new(string.Empty, model.Configuration.HoldTheLine is not null ?
            "You hold a town with a small garrison. The attackers come in ten waves, each stronger than the last." :
            "You and the enemy start with a base of the same size. The rest of the country belongs to nobody yet.") };
        NewGamePlaceOption? place = model.MapKind == SkirmishMapKind.Places ? model.SelectedPlace : null;
        if (place is not null) lines.Add(new("Country", place.Country));
        if (map is not null)
        {
            lines.Add(new("Size", FormattableString.Invariant($"{map.WidthMeters / 1000:0.0} x {map.DepthMeters / 1000:0.0} km")));
            // The sheet looks the same in every climate, so the climate is told in words.
            lines.Add(new("Climate", SeededSkirmishText.Get(ClimateName(map.BiomeProfileId))));
            if (map.CityShare is { } city) lines.Add(new("City", FormattableString.Invariant($"{city * 100:0} %")));
            lines.Add(new("Crossings", $"{map.Crossings}"));
            lines.Add(new("Houses", $"{map.Buildings}"));
            lines.Add(new("Deposits", $"{map.Deposits}"));
        }
        else if (model.MapKind == SkirmishMapKind.Generated && !model.Generated.Ready) lines.Add(new(string.Empty, "The map is not made yet. Check it to see it here.", model.Generated.State == SeededSkirmishState.Failed));
        if (place is not null) lines.Add(new("Usual length", $"{place.Minutes.From}-{place.Minutes.To} min"));
        lines.Add(new("Your forces", model.Configuration.FactionName));
        lines.Add(new("Enemy", "Computer"));
        lines.Add(new("Light", SeededSkirmishText.Get(model.Configuration.Daylight.ToString())));
        lines.Add(new(string.Empty, model.Configuration.HoldTheLine is not null ? "Goal: hold the center of the town until the last attack is beaten." :
            model.Configuration.PointGoal > 0 ? "Goal: collect the points of the sectors before the enemy does, or destroy the enemy Command Core." :
            "Goal: destroy the enemy Command Core and keep your own."));
        if (place is not null) lines.Add(new(string.Empty, Credit(place)));
        return new("SIT", "SITUATION", lines);
    }

    internal static FrontendSurfaceView NewGame(NewGameModel model, ClientMapSheets? sheets = null)
    {
        string Text(string key) => SeededSkirmishText.Get(key);
        string Commander() => Text(model.Configuration.Commander is { } commander ? "Commander" + commander : "CommanderRandom");
        string MatchType() => model.Configuration.HoldTheLine is { } attacks ? Text("HoldTheLine" + attacks) : model.Configuration.PointGoal == 0 ? Text("Annihilation") :
            string.Format(System.Globalization.CultureInfo.InvariantCulture, Text("FrontLine"), model.Configuration.PointGoal);
        var lines = new List<FrontendDetailLineView>();
        void Add(string label, string value, bool selectable = false, bool decrease = false, bool increase = false,
            bool warning = false, FrontendValueKind kind = FrontendValueKind.Text) => lines.Add(new(label, value, warning,
                IsFocused: lines.Count == model.FocusedRow, CanDecrease: decrease, CanIncrease: increase,
                IsSelectable: selectable, ValueKind: kind));
        bool generated = model.MapKind == SkirmishMapKind.Generated;
        bool busy = generated && model.Generated.Busy;
        if (generated) Add(Text("MapKind"), Text("Generated"), !busy, !busy, !busy, kind: FrontendValueKind.Choice);
        if (model.MapKind == SkirmishMapKind.Places && model.SelectedPlace is { } place && model.SelectedClimate is { } climate)
        {
            MapPreviewPicture? city = place.Available ? sheets?.Find(climate.Key) : null;
            Add(Text("Place"), place.DisplayName, true, model.Places.Count > 1, model.Places.Count > 1, kind: FrontendValueKind.Choice);
            Add(Text("Climate"), Text(ClimateName(climate.BiomeProfileId)), true, true, true, kind: FrontendValueKind.Choice);
            Add(Text("MatchType"), MatchType(), true, true, true, kind: FrontendValueKind.Choice);
            Add(Text("Commander"), Commander(), true, true, true, kind: FrontendValueKind.Choice);
            Add(Text("Daylight"), Text(model.Configuration.Daylight.ToString()), true, true, true, kind: FrontendValueKind.Choice);
            Add("SEED", model.Configuration.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                decrease: model.Configuration.Seed > 0, increase: model.Configuration.Seed < ulong.MaxValue);
            Add(Text("MapKind"), Text("Places"), true, true, true, kind: FrontendValueKind.Choice);
            return FrontendSurfaceView.Detail("NEW GAME", lines.Skip(model.VisibleStart).Take(model.VisibleCapacity).ToArray(),
                place.Available ? Text("PlacesFooter") : Text("PlaceDamaged"), place.Available ? "START" : string.Empty) with
            {
                Code = "OPO", DisabledPrimaryAction = place.Available ? string.Empty : "START", TotalDetailRows = lines.Count, DetailRowOffset = model.VisibleStart, IsError = !place.Available,
                // The credit also stands where a small window has no room for the panel.
                Note = Credit(place),
                MapPreview = new(city, sheets is null || !place.Available ? "No picture of this map" : "The map is being drawn", MapLegend()), Info = Situation(model, city)
            };
        }
        if (!generated)
        {
            MapPreviewPicture? authored = model.CanStartSelectedScenario ? sheets?.Find(model.SelectedScenario.Key) : null;
            Add("BATTLEFIELD", model.Configuration.MapName);
            if (!string.IsNullOrEmpty(model.SelectedScenario.Description)) Add("GEOGRAPHY", model.SelectedScenario.Description);
            Add("FACTION", model.Configuration.FactionName);
            Add(Text("MatchType"), MatchType(), true, true, true, kind: FrontendValueKind.Choice);
            Add(Text("Commander"), Commander(), true, true, true, kind: FrontendValueKind.Choice);
            Add(Text("Daylight"), Text(model.Configuration.Daylight.ToString()), true, true, true, kind: FrontendValueKind.Choice);
            Add("SEED", model.Configuration.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
                decrease: model.Configuration.Seed > 0, increase: model.Configuration.Seed < ulong.MaxValue);
            Add(Text("MapKind"), Text("Authored"), true, true, true, kind: FrontendValueKind.Choice);
            return FrontendSurfaceView.Detail("NEW GAME", lines.Skip(model.VisibleStart).Take(model.VisibleCapacity).ToArray(),
                model.CanStartSelectedScenario ? "TAB  MAP SOURCE     UP/DOWN  SCENARIO     LEFT/RIGHT  SEED     ENTER  START" : model.SelectedScenario.Error ?? "SCENARIO UNAVAILABLE",
                model.CanStartSelectedScenario ? "START" : string.Empty)
                with
                {
                    Code = "OPO", DisabledPrimaryAction = model.CanStartSelectedScenario ? string.Empty : "START", TotalDetailRows = lines.Count, DetailRowOffset = model.VisibleStart,
                    MapPreview = new(authored, sheets is null ? "No picture of this map" : "The map is being drawn", MapLegend()), Info = Situation(model, authored)
                };
        }
        var draft = model.Generated;
        string seed = draft.SeedText;
        if (model.FocusedRow == 1 && !busy) seed = model.SeedSelectAll ? "[" + seed + "]" : seed + "|";
        Add(Text("Seed"), seed, !busy);
        void Choice(string label, string value, bool enabled = true) =>
            Add(Text(label), Text(value), !busy && enabled, !busy && enabled, !busy && enabled, kind: enabled ? FrontendValueKind.Choice : FrontendValueKind.Text);
        Choice("Preset", draft.Options.Preset ?? "PresetNone");
        Add(Text("Size"), $"{draft.SizeInChunks * 256} X {draft.SizeInChunks * 256} M", !busy,
            !busy && draft.CanShrink, !busy && draft.CanGrow, warning: draft.SizeAdvice is not null, kind: FrontendValueKind.Choice);
        Choice("Profile", draft.Profile.ToString());
        Choice("Settlements", draft.Options.HasSettlements ? draft.Options.Settlements.ToString() : "NoSettlements", draft.Options.HasSettlements);
        Choice("Climate", draft.Climate.ToString());
        Choice("Forest", draft.Options.Forest.ToString());
        Choice("Hills", draft.Options.Hills.ToString());
        Choice("Water", draft.Water.ToString());
        Choice("Starts", (draft.Options.ChoosesStarts ? draft.Options.Starts : SeededSkirmishStarts.OppositeStarts).ToString(), draft.Options.ChoosesStarts);
        Choice("Daylight", model.Configuration.Daylight.ToString());
        Add(Text("Commander"), Commander(), !busy, !busy, !busy, kind: FrontendValueKind.Choice);
        Add(Text("MatchType"), MatchType(), !busy, !busy, !busy, kind: FrontendValueKind.Choice);
        Add(Text("Players"), draft.Players.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add(Text("Randomize"), Text("Action"), !busy);
        Add(Text("RandomCombination"), Text("Action"), !busy);
        bool favorites = draft.Favorites.Count > 0;
        Add(Text("Favorite"), draft.Favorite?.Name.ToUpperInvariant() ?? (favorites ? Text("FavoriteChoose") : Text("FavoriteNone")), !busy, !busy && favorites, !busy && favorites,
            kind: favorites ? FrontendValueKind.Choice : FrontendValueKind.Text);
        string name = draft.FavoriteName.ToUpperInvariant();
        Add(Text("FavoriteName"), model.FocusedRow == NewGameModel.FavoriteNameRow && !busy ? model.SeedSelectAll && name.Length > 0 ? "[" + name + "]" : name + "|" :
            name.Length > 0 ? name : "-", !busy);
        Add(Text("SaveFavorite"), Text("Action"), !busy);
        Add(Text("RemoveFavorite"), draft.Favorite is null ? "-" : Text("Action"), !busy && draft.Favorite is not null);
        Add(Text("Copy"), Text("Action"), !busy);
        Add(Text("Paste"), Text("Action"), !busy);
        Add(Text("State"), Text(draft.State.ToString()), warning: draft.State == SeededSkirmishState.Failed);
        Add(Text("Generator"), GeneratedMapRecipe.CurrentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        for (int part = 0; part < 4; part++) Add($"GAMEPLAY SHA-256 {part + 1}/4", draft.Identity is { } identity ? identity.GameplaySha256.Substring(part * 16, 16) : "-");
        for (int part = 0; part < 4; part++) Add($"VISUAL SHA-256 {part + 1}/4", draft.Identity is { } identity ? identity.VisualSha256.Substring(part * 16, 16) : "-");
        bool valid = draft.TryCreateRecipe(out _);
        string footer = !string.IsNullOrEmpty(draft.Feedback) ? draft.Feedback : busy ? Text(draft.State.ToString()) :
            draft.Ready ? $"V{draft.Identity!.Value.GeneratorVersion} / SHA-256 {draft.Identity.Value.GameplaySha256[..16]} / " + Text("GeneratedFooter") :
            model.FocusedRow == NewGameModel.SizeRow && draft.SizeAdvice is { } advice ? advice : Text(model.FocusedRow switch { 1 => "SeedFooter", NewGameModel.FavoriteNameRow => "NameFooter", _ => "GeneratedFooter" });
        return FrontendSurfaceView.Detail("NEW GAME", lines.Skip(model.VisibleStart).Take(model.VisibleCapacity).ToArray(), footer,
            busy || !valid ? string.Empty : Text(draft.Ready ? "Start" : "Validate"), Text(busy ? "Cancel" : "Back")) with
        {
            DisabledPrimaryAction = busy || !valid ? Text("Validate") : string.Empty,
            TotalDetailRows = lines.Count, DetailRowOffset = model.VisibleStart,
            IsError = draft.State == SeededSkirmishState.Failed || !valid,
            Code = "OPO",
            SettingsTabs = [.. ((string[])["PLACE", "CONDITIONS", "TEMPLATES", "CHECK"]).Select((name, group) =>
                new FrontendMenuEntryView("group." + name, $"{group + 1} {name}", !busy, group == model.FocusedGroup))],
            MapPreview = new(draft.Preview, busy ? Text(draft.State.ToString()) : Text("PreviewHint"), MapLegend()),
            Info = Situation(model, draft.Preview)
        };
    }

    internal static FrontendSurfaceView LoadGame(
        LoadGameModel model, int visibleRows = FrontendDesign.MaximumVisibleDetailRows, ClientMapSheets? sheets = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (!model.HasSaves)
        {
            return FrontendSurfaceView.Detail(
                "LOAD GAME",
                [
                    new FrontendDetailLineView(
                        "STATUS",
                        "NO SAVED MATCHES")
                ],
                "ESC  BACK") with { Code = "REC", DisabledPrimaryAction = "LOAD" };
        }

        LoadGameEntry[] visibleEntries =
            ResolveVisibleSaves(model, visibleRows);

        FrontendDetailLineView[] lines =
            visibleEntries
                .Select(
                    entry =>
                        new FrontendDetailLineView(
                            entry.Place.Length > 0 ? entry.Place : entry.DisplayName,
                            entry.CanLoad
                                ? $"{PlayingTime(entry.SavedTick)} / {SavedAt(entry)}"
                                : entry.State.ToString().ToUpperInvariant(),
                            !entry.CanLoad,
                            IsFocused:
                                model.FocusedEntry is LoadGameEntry selected &&
                                string.Equals(entry.Id, selected.Id, StringComparison.Ordinal), IsSelectable: true))
                .ToArray();

        return FrontendSurfaceView.Detail(
            "LOAD GAME",
            lines,
            "UP/DOWN  SELECT SAVE     ENTER  LOAD     ESC  BACK",
            model.TryGetFocusedLoadTarget(out _) ? "LOAD" : string.Empty) with { DisabledPrimaryAction = model.TryGetFocusedLoadTarget(out _) ? "" : "LOAD", TotalDetailRows = model.Entries.Count, DetailRowOffset = model.VisibleStartIndex(visibleRows),
                Code = "REC", Info = model.FocusedEntry is { } focused ? SavePanel(focused, sheets) : null };
    }

    private static FrontendPanelView SavePanel(LoadGameEntry entry, ClientMapSheets? sheets)
    {
        var lines = new List<FrontendPanelLineView>();
        if (entry.CanLoad) lines.AddRange(Describe(entry));
        else lines.Add(new(string.Empty, entry.State == LoadGameEntryState.Incompatible ? "This save comes from another version of the game and cannot be loaded." : "This save is damaged and cannot be loaded.", true));
        lines.Add(new(string.Empty, entry.DisplayName));
        return new("MAP", "SAVED MATCH", lines, entry.CanLoad ? new(sheets?.Find(entry.CompositionKey, entry.ManifestSha256),
            sheets is null ? "No picture of this map" : "The map is being drawn", MapLegend()) : null);
    }

    private static LoadGameEntry[] ResolveVisibleSaves(
        LoadGameModel model, int visibleRows) =>
        model.Entries
            .Skip(
                model.VisibleStartIndex(
                    visibleRows))
            .Take(
                visibleRows)
            .ToArray();

    internal static FrontendSurfaceView Settings(
        SettingsModel model,
        SettingsInteractionModel? interaction = null, string? displayFeedback = null, bool displayPreviewActive = false)
    {
        ArgumentNullException.ThrowIfNull(model);
        FrontendSettingsSnapshot settings =
            model.Settings;

        interaction ??= new SettingsInteractionModel();
        FrontendSettingsField? focused = interaction.FocusedField;
        var graphics = model.GraphicsSettings;
        var effective = graphics.Resolve(true, false, settings.WindowWidth, settings.WindowHeight, 3);
        string Choice<T>(T? requested, T active) where T : struct => requested?.ToString()?.ToUpperInvariant() ?? GraphicsSettingsText.Get("Profile") + " / " + active.ToString()?.ToUpperInvariant();
        string Toggle(bool? requested, bool active) => requested.HasValue ? GraphicsSettingsText.Get(requested.Value ? "On" : "Off") : GraphicsSettingsText.Get("Profile") + " / " + GraphicsSettingsText.Get(active ? "On" : "Off");
        string Share(float? requested, float active) => requested is { } value ? $"{value * 100:0}%" : GraphicsSettingsText.Get("Profile") + $" / {active * 100:0}%";
        var output = settings.FramePresentation;
        GraphicsDisplay display = ShownDisplay.Current;
        bool offersHdr = interaction.HdrOffered, hdr = offersHdr && output.HdrOutput;
        string Help(FrontendSettingsField field) => field switch
        {
            FrontendSettingsField.HdrOutput or FrontendSettingsField.HdrPeak or FrontendSettingsField.HdrInterface when !offersHdr =>
                display.Hdr == GraphicsHdrState.NotSupported ? "HdrNotSupportedHelp" : "HdrOffInWindowsHelp",
            FrontendSettingsField.HdrPeak or FrontendSettingsField.HdrInterface when !hdr => "HdrFirstHelp",
            FrontendSettingsField.Advice when interaction.Advice is null => "AdviceMissingHelp",
            _ => field + "Help"
        };
        GameplayAction action = interaction.BindingAction;
        var registry = model.Bindings;

        var lines = new FrontendDetailLineView[]
            {
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("OutputResolution"),
                    $"{settings.WindowWidth} X {settings.WindowHeight}",
                    IsFocused: focused == FrontendSettingsField.OutputResolution, CanDecrease: true, CanIncrease: true),
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("BorderlessFullscreen"),
                    settings.BorderlessFullscreen ? "ON" : "OFF",
                    IsFocused: focused == FrontendSettingsField.BorderlessFullscreen,
                    CanDecrease: true,
                    CanIncrease: true),
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("UiScale"),
                    settings.UiScale.ToString(
                        "0.00",
                        System.Globalization.CultureInfo.InvariantCulture),
                    IsFocused: focused == FrontendSettingsField.UiScale,
                    CanDecrease: settings.UiScale > FrontendDesign.MinimumScale,
                    CanIncrease: settings.UiScale < FrontendDesign.MaximumScale),
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("EdgeScroll"),
                    settings.EdgeScrollEnabled ? "ON" : "OFF",
                    IsFocused: focused == FrontendSettingsField.EdgeScroll,
                    CanDecrease: true,
                    CanIncrease: true),
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("CameraSpeed"),
                    settings.CameraPanSpeedMultiplier.ToString(
                        "0.00",
                        System.Globalization.CultureInfo.InvariantCulture),
                    IsFocused: focused == FrontendSettingsField.CameraSpeed,
                    CanDecrease: settings.CameraPanSpeedMultiplier > .5f,
                    CanIncrease: settings.CameraPanSpeedMultiplier < 2.5f),
                new FrontendDetailLineView(
                    GraphicsSettingsText.Get("Onboarding"),
                    settings.ShowOnboarding ? "ON" : "OFF",
                    IsFocused: focused == FrontendSettingsField.Onboarding,
                    CanDecrease: true,
                    CanIncrease: true)
                , new FrontendDetailLineView(GraphicsSettingsText.Get("BindingAction"), GameplayBindingRegistry.Definitions[(int)action].Label,
                    IsFocused: focused == FrontendSettingsField.BindingAction, CanDecrease: true, CanIncrease: true),
                new FrontendDetailLineView(GraphicsSettingsText.Get("BindingKey"), interaction.BindingCandidate is { } candidate ?
                    candidate == ForgeLine.Platform.PlatformKey.Unknown ? "DEFAULT / " + registry.Prompt(action) : GameplayBindingRegistry.KeyLabel(candidate) : registry.Prompt(action),
                    IsFocused: focused == FrontendSettingsField.BindingKey, CanDecrease: true, CanIncrease: true),
                new FrontendDetailLineView(GraphicsSettingsText.Get("RenderQuality"), settings.RenderQuality.ToString().ToUpperInvariant(),
                    IsFocused: focused == FrontendSettingsField.RenderQuality, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("ResolutionScale"), graphics.ResolutionScale.HasValue ? $"{graphics.ResolutionScale.Value * 100:0}%" : GraphicsSettingsText.Get("Profile") + $" / {effective.ResolutionScale * 100:0}%", IsFocused: focused == FrontendSettingsField.ResolutionScale, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Antialiasing"), Choice(graphics.Antialiasing, effective.PostProcessing.Antialiasing), IsFocused: focused == FrontendSettingsField.Antialiasing, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Shadows"), Choice(graphics.Shadows, effective.Shadows.Quality), IsFocused: focused == FrontendSettingsField.Shadows, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Textures"), Choice(graphics.Textures, effective.Textures), IsFocused: focused == FrontendSettingsField.Textures, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("ObjectDetail"), Choice(graphics.ObjectDetail, graphics.Quality), IsFocused: focused == FrontendSettingsField.ObjectDetail, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("SurfaceDetail"), Toggle(graphics.SurfaceDetail, effective.TerrainDetail.Enabled), IsFocused: focused == FrontendSettingsField.SurfaceDetail, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("VegetationMotion"), Toggle(graphics.VegetationMotion, effective.VegetationMotion), IsFocused: focused == FrontendSettingsField.VegetationMotion, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Atmosphere"), Choice(graphics.Atmosphere, effective.Atmosphere), IsFocused: focused == FrontendSettingsField.Atmosphere, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Particles"), Choice(graphics.Particles, effective.Particles.Quality), IsFocused: focused == FrontendSettingsField.Particles, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("ReducedUiMotion"), settings.FeedbackSettings.ReducedMotion ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.ReducedUiMotion, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("UiSoundEnabled"), settings.FeedbackSettings.SoundEnabled ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.UiSoundEnabled, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("UiSoundVolume"), $"{settings.FeedbackSettings.SoundVolume * 100:0}%", IsFocused: focused == FrontendSettingsField.UiSoundVolume, CanDecrease: settings.FeedbackSettings.SoundVolume > 0, CanIncrease: settings.FeedbackSettings.SoundVolume < 1),
                new(GraphicsSettingsText.Get("WorldSoundEnabled"), settings.WorldAudio.Enabled ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.WorldSoundEnabled, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("MasterSoundVolume"), $"{settings.WorldAudio.Master * 100:0}%", IsFocused: focused == FrontendSettingsField.MasterSoundVolume, CanDecrease: settings.WorldAudio.Master > 0, CanIncrease: settings.WorldAudio.Master < 1),
                new(GraphicsSettingsText.Get("WorldSoundVolume"), $"{settings.WorldAudio.World * 100:0}%", IsFocused: focused == FrontendSettingsField.WorldSoundVolume, CanDecrease: settings.WorldAudio.World > 0, CanIncrease: settings.WorldAudio.World < 1),
                new(GraphicsSettingsText.Get("AlertSoundVolume"), $"{settings.WorldAudio.Alerts * 100:0}%", IsFocused: focused == FrontendSettingsField.AlertSoundVolume, CanDecrease: settings.WorldAudio.Alerts > 0, CanIncrease: settings.WorldAudio.Alerts < 1),
                new(GraphicsSettingsText.Get("AmbienceSoundVolume"), $"{settings.WorldAudio.Ambience * 100:0}%", IsFocused: focused == FrontendSettingsField.AmbienceSoundVolume, CanDecrease: settings.WorldAudio.Ambience > 0, CanIncrease: settings.WorldAudio.Ambience < 1),
                new(GraphicsSettingsText.Get("TooltipDelay"), $"{settings.Tooltips.DelayMilliseconds} MS", IsFocused: focused == FrontendSettingsField.TooltipDelay, CanDecrease: settings.Tooltips.DelayMilliseconds > 0, CanIncrease: settings.Tooltips.DelayMilliseconds < 1000),
                new(GraphicsSettingsText.Get("TooltipTextSize"), GraphicsSettingsText.Get(settings.Tooltips.TextSize.ToString() + "TooltipText"), IsFocused: focused == FrontendSettingsField.TooltipTextSize, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("DisplayPreset"), GraphicsSettingsText.Get((model.DisplayPreset?.ToString() ?? "Custom") + "Preset"), IsFocused: focused == FrontendSettingsField.DisplayPreset, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("HighContrast"), settings.TacticalDisplay.HighContrast ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.HighContrast, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("TeamPalette"), GraphicsSettingsText.Get(settings.TacticalDisplay.TeamPalette + "Palette"), IsFocused: focused == FrontendSettingsField.TeamPalette, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("ResetAccessibility"), "RESET DRAFT", IsFocused: focused == FrontendSettingsField.ResetAccessibility, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("NotificationMode"), settings.Notifications.Mode.ToString().ToUpperInvariant(), IsFocused: focused == FrontendSettingsField.NotificationMode, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("InformationalAlerts"), settings.Notifications.ShowInformational ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.InformationalAlerts, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("ZoomToPointer"), settings.ZoomToPointerEnabled ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.ZoomToPointer, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("CameraSmoothing"), settings.CameraSmoothingEnabled ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.CameraSmoothing, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("NormalSpeedOnAlert"), settings.NormalSpeedOnCriticalAlert ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.NormalSpeedOnAlert, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("UnitHighlights"), GraphicsSettingsText.Get(settings.TacticalDisplay.UnitHighlights + "UnitHighlight"), IsFocused: focused == FrontendSettingsField.UnitHighlights, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("VerticalSync"), settings.FramePresentation.VerticalSync ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.VerticalSync, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("FrameLimit"), settings.FramePresentation.FrameLimit == 0 ? "OFF" : $"{settings.FramePresentation.FrameLimit}", IsFocused: focused == FrontendSettingsField.FrameLimit, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("LowDelay"), settings.FramePresentation.LowDelay ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.LowDelay, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("AmbientOcclusion"), Choice(graphics.AmbientOcclusion, effective.AmbientOcclusion.Quality), IsFocused: focused == FrontendSettingsField.AmbientOcclusion, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("UnitBrightening"), Toggle(graphics.UnitBrightening, effective.UnitBrightening), IsFocused: focused == FrontendSettingsField.UnitBrightening, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("GroundCover"), Choice(graphics.GroundCover, effective.GroundCover.Density), IsFocused: focused == FrontendSettingsField.GroundCover, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("SoldierMotion"), Toggle(graphics.SoldierMotion, effective.SoldierMotion), IsFocused: focused == FrontendSettingsField.SoldierMotion, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("FallenSoldiers"), Toggle(graphics.FallenSoldiers, effective.FallenSoldiers), IsFocused: focused == FrontendSettingsField.FallenSoldiers, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Glow"), Share(graphics.Glow, effective.PostProcessing.Glow), IsFocused: focused == FrontendSettingsField.Glow, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Sharpness"), Share(graphics.Sharpness, effective.PostProcessing.Sharpness), IsFocused: focused == FrontendSettingsField.Sharpness, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("AirLight"), Choice(graphics.AirLight, effective.AirLight), IsFocused: focused == FrontendSettingsField.AirLight, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("MovingClouds"), Toggle(graphics.MovingClouds, effective.MovingClouds), IsFocused: focused == FrontendSettingsField.MovingClouds, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("HeldFrameRate"), graphics.HeldFrameRate is > 0 and int held ? $"{held}" : "OFF", IsFocused: focused == FrontendSettingsField.HeldFrameRate, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("SmallestResolutionScale"), graphics.HeldFrameRate > 0 ? $"{effective.SmallestResolutionScale * 100:0}%" : "-", IsFocused: focused == FrontendSettingsField.SmallestResolutionScale, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("HdrOutput"), !offersHdr ? GraphicsSettingsText.Get("HdrNotAvailable") : output.HdrOutput ? "ON" : "OFF", IsFocused: focused == FrontendSettingsField.HdrOutput, CanDecrease: offersHdr, CanIncrease: offersHdr),
                new(GraphicsSettingsText.Get("HdrPeak"), !hdr ? "-" : output.HdrPeak > 0 ? $"{output.HdrPeak} NITS" : display.PeakNits > 0 ? $"{GraphicsSettingsText.Get("HdrFromDisplay")} / {display.PeakNits:0}" : GraphicsSettingsText.Get("HdrFromDisplay"),
                    IsFocused: focused == FrontendSettingsField.HdrPeak, CanDecrease: hdr && output.HdrPeak > FramePresentationSettings.HdrPeaks[0], CanIncrease: hdr && output.HdrPeak < FramePresentationSettings.HdrPeaks[^1]),
                new(GraphicsSettingsText.Get("HdrInterface"), hdr ? $"{output.HdrInterface} NITS" : "-",
                    IsFocused: focused == FrontendSettingsField.HdrInterface, CanDecrease: hdr && output.HdrInterface > FramePresentationSettings.HdrInterfaces[0], CanIncrease: hdr && output.HdrInterface < FramePresentationSettings.HdrInterfaces[^1]),
                new(GraphicsSettingsText.Get("OverloadRelief"), graphics.OverloadRelief == false ? "OFF" : "ON", IsFocused: focused == FrontendSettingsField.OverloadRelief, CanDecrease: true, CanIncrease: true),
                new(GraphicsSettingsText.Get("Advice"), interaction.Advice is { } advice ? Describe(advice) : GraphicsSettingsText.Get("AdviceMissing"),
                    IsFocused: focused == FrontendSettingsField.Advice, CanDecrease: interaction.Advice.HasValue, CanIncrease: interaction.Advice.HasValue),
                new(GraphicsSettingsText.Get("MapSymbols"), GraphicsSettingsText.Get(settings.TacticalDisplay.MapSymbols + "MapSymbols"), IsFocused: focused == FrontendSettingsField.MapSymbols, CanDecrease: true, CanIncrease: true),
            };
        interaction ??= new SettingsInteractionModel();
        foreach (var settingField in Enum.GetValues<FrontendSettingsField>())
        {
            var kind = settingField switch
            {
                FrontendSettingsField.BorderlessFullscreen or FrontendSettingsField.EdgeScroll or FrontendSettingsField.Onboarding or
                FrontendSettingsField.ZoomToPointer or FrontendSettingsField.CameraSmoothing or FrontendSettingsField.NormalSpeedOnAlert or
                FrontendSettingsField.HighContrast or FrontendSettingsField.WorldSoundEnabled or FrontendSettingsField.ReducedUiMotion or FrontendSettingsField.UiSoundEnabled or FrontendSettingsField.SurfaceDetail or
                FrontendSettingsField.VerticalSync or FrontendSettingsField.LowDelay or FrontendSettingsField.OverloadRelief or
                FrontendSettingsField.VegetationMotion or FrontendSettingsField.UnitBrightening or FrontendSettingsField.SoldierMotion or FrontendSettingsField.FallenSoldiers or FrontendSettingsField.MovingClouds or FrontendSettingsField.InformationalAlerts => FrontendValueKind.Toggle,
                FrontendSettingsField.TooltipDelay or FrontendSettingsField.UiScale or FrontendSettingsField.CameraSpeed or FrontendSettingsField.UiSoundVolume or
                FrontendSettingsField.MasterSoundVolume or FrontendSettingsField.WorldSoundVolume or FrontendSettingsField.AlertSoundVolume or FrontendSettingsField.AmbienceSoundVolume or FrontendSettingsField.ResolutionScale or FrontendSettingsField.SmallestResolutionScale or
                FrontendSettingsField.Glow or FrontendSettingsField.Sharpness => FrontendValueKind.Slider,
                FrontendSettingsField.BindingKey => FrontendValueKind.Binding,
                FrontendSettingsField.HdrOutput when offersHdr => FrontendValueKind.Toggle,
                FrontendSettingsField.HdrInterface when hdr => FrontendValueKind.Slider,
                _ => FrontendValueKind.Choice
            };
            bool on = settingField switch
            {
                FrontendSettingsField.BorderlessFullscreen => settings.BorderlessFullscreen,
                FrontendSettingsField.EdgeScroll => settings.EdgeScrollEnabled,
                FrontendSettingsField.ZoomToPointer => settings.ZoomToPointerEnabled,
                FrontendSettingsField.CameraSmoothing => settings.CameraSmoothingEnabled,
                FrontendSettingsField.NormalSpeedOnAlert => settings.NormalSpeedOnCriticalAlert,
                FrontendSettingsField.InformationalAlerts => settings.Notifications.ShowInformational,
                FrontendSettingsField.Onboarding => settings.ShowOnboarding,
                FrontendSettingsField.ReducedUiMotion => settings.FeedbackSettings.ReducedMotion,
                FrontendSettingsField.HighContrast => settings.TacticalDisplay.HighContrast,
                FrontendSettingsField.UiSoundEnabled => settings.FeedbackSettings.SoundEnabled,
                FrontendSettingsField.WorldSoundEnabled => settings.WorldAudio.Enabled,
                FrontendSettingsField.SurfaceDetail => graphics.SurfaceDetail ?? effective.TerrainDetail.Enabled,
                FrontendSettingsField.VerticalSync => settings.FramePresentation.VerticalSync,
                FrontendSettingsField.LowDelay => settings.FramePresentation.LowDelay,
                FrontendSettingsField.OverloadRelief => graphics.OverloadRelief != false,
                FrontendSettingsField.VegetationMotion => graphics.VegetationMotion ?? effective.VegetationMotion,
                FrontendSettingsField.UnitBrightening => graphics.UnitBrightening ?? effective.UnitBrightening,
                FrontendSettingsField.SoldierMotion => graphics.SoldierMotion ?? effective.SoldierMotion,
                FrontendSettingsField.FallenSoldiers => graphics.FallenSoldiers ?? effective.FallenSoldiers,
                FrontendSettingsField.MovingClouds => graphics.MovingClouds ?? effective.MovingClouds,
                FrontendSettingsField.HdrOutput => hdr,
                _ => false
            };
            float normalized = settingField switch
            {
                FrontendSettingsField.TooltipDelay => settings.Tooltips.DelayMilliseconds / 1000f,
                FrontendSettingsField.UiScale => (settings.UiScale - FrontendDesign.MinimumScale) / (FrontendDesign.MaximumScale - FrontendDesign.MinimumScale),
                FrontendSettingsField.CameraSpeed => (settings.CameraPanSpeedMultiplier - .5f) / 2,
                FrontendSettingsField.UiSoundVolume => settings.FeedbackSettings.SoundVolume,
                FrontendSettingsField.MasterSoundVolume => settings.WorldAudio.Master,
                FrontendSettingsField.WorldSoundVolume => settings.WorldAudio.World,
                FrontendSettingsField.AlertSoundVolume => settings.WorldAudio.Alerts,
                FrontendSettingsField.AmbienceSoundVolume => settings.WorldAudio.Ambience,
                FrontendSettingsField.ResolutionScale => (effective.ResolutionScale - .5f) * 2,
                FrontendSettingsField.SmallestResolutionScale => (effective.SmallestResolutionScale - .5f) * 2,
                FrontendSettingsField.HdrInterface => (float)Array.IndexOf([.. FramePresentationSettings.HdrInterfaces], output.HdrInterface) / (FramePresentationSettings.HdrInterfaces.Count - 1),
                FrontendSettingsField.Glow => graphics.Glow ?? effective.PostProcessing.Glow,
                FrontendSettingsField.Sharpness => graphics.Sharpness ?? effective.PostProcessing.Sharpness,
                _ => 0
            };
            lines[(int)settingField] = lines[(int)settingField] with { ValueKind = kind, IsOn = on, NormalizedValue = Math.Clamp(normalized, 0, 1) };
        }
        var visible = interaction.VisibleFields.Select(field => lines[(int)field]).ToArray();
        return FrontendSurfaceView.Detail("SETTINGS", visible,
            displayFeedback ?? (string.IsNullOrEmpty(interaction.BindingFeedback) ?
                focused is { } field && (field == FrontendSettingsField.OutputResolution || field >= FrontendSettingsField.RenderQuality) ? GraphicsSettingsText.Get(Help(field)) : GraphicsSettingsText.Get("Controls") : interaction.BindingFeedback),
            interaction.CanApply == false ? string.Empty : displayPreviewActive ? GraphicsSettingsText.Get("KeepDisplay") : "APPLY") with
        {
            Note = displayFeedback is null && string.IsNullOrEmpty(interaction.BindingFeedback) && focused is { } noted
                ? GraphicsSettingEffect.Describe(noted, graphics, settings.WindowWidth, settings.WindowHeight) : string.Empty,
            HdrPreview = hdr && focused is FrontendSettingsField.HdrPeak or FrontendSettingsField.HdrInterface ? output.Hdr : null,
            HdrCalibration = hdr && focused == FrontendSettingsField.HdrPeak,
            Code = "SET", TotalDetailRows = interaction.SectionFieldCount, DetailRowOffset = interaction.VisibleStart,
            IsError = !interaction.CanApply,
            DisabledPrimaryAction = interaction.CanApply ? "" : "APPLY",
            SettingsTabs = Enum.GetValues<FrontendSettingsSection>().Select(section => new FrontendMenuEntryView(
                section.ToString(), section.ToString().ToUpperInvariant(), true, section == interaction.Section)).ToArray()
        };
    }

    private static string Describe(GraphicsAdvice advice) => advice.Quality.ToString().ToUpperInvariant() +
        (advice.ResolutionScale is { } scale ? $" / {scale * 100:0}%" : string.Empty) + (advice.FrameLimit > 0 ? $" / {advice.FrameLimit} FPS" : string.Empty);

    internal static FrontendSurfaceView Controls(
        RtsCameraBindings bindings,
        string footer = "ESC  BACK",
        bool edgeScrollEnabled = true, GameplayBindingRegistry? gameplay = null, bool? developerSessionActive = null)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        gameplay ??= GameplayBindingRegistry.Default;

        string Key(ForgeLine.Platform.PlatformKey key) => GameplayBindingRegistry.KeyLabel(key);
        var lines = new List<FrontendDetailLineView>
        {
            new("PAN FORWARD", $"{Key(bindings.PanForward)} / {Key(bindings.PanForwardAlternate)}"),
            new("PAN LEFT", $"{Key(bindings.PanLeft)} / {Key(bindings.PanLeftAlternate)}"),
            new("PAN BACKWARD", $"{Key(bindings.PanBackward)} / {Key(bindings.PanBackwardAlternate)}"),
            new("PAN RIGHT", $"{Key(bindings.PanRight)} / {Key(bindings.PanRightAlternate)}"),
            new("ROTATE LEFT", Key(bindings.RotateLeft)),
            new("ROTATE RIGHT", Key(bindings.RotateRight)),
            new("PLACE TURN LEFT", "Q (WHILE PLACING)"),
            new("PLACE TURN RIGHT", gameplay.Key(GameplayAction.RotatePlacement) == ForgeLine.Platform.PlatformKey.Unknown ?
                "E (WHILE PLACING)" : "E / " + gameplay.Prompt(GameplayAction.RotatePlacement) + " (WHILE PLACING)"),
            new("RING PAGE PREV", "Q (PAGED SUBMENU)"),
            new("RING PAGE NEXT", "E (PAGED SUBMENU)"),
            new("PITCH UP", Key(bindings.PitchUp)),
            new("PITCH DOWN", Key(bindings.PitchDown)),
            new("ZOOM", "MOUSE WHEEL"),
            new("DRAG CAMERA", bindings.DragPanButton.ToString().ToUpperInvariant() + " MOUSE DRAG"),
            new("EDGE SCROLL", edgeScrollEnabled ? "POINTER AT SCREEN EDGE" : "DISABLED"),
            new("SELECT", "LEFT CLICK"),
            new("SELECT VISIBLE SAME TYPE", "DOUBLE LEFT CLICK"),
            new("EXTEND SELECTION", "SHIFT + LEFT CLICK"),
            new("MOVE / TARGET", "RIGHT CLICK"),
            new("CANCEL / PAUSE", "ESC"),
            new("REPEAT BUILDING", "SHIFT + WORLD CLICK"),
            new("ASSIGN CONTROL GROUP", "CTRL + DIGIT"),
            new("RECALL CONTROL GROUP", "DIGIT"),
            new("FOCUS CONTROL GROUP", "DOUBLE DIGIT"),
            new("CLEAR CONTROL GROUP", "CTRL + SHIFT + DIGIT"),
            new("OPTIONAL GUIDE", "SHIFT + F12"),
            new("DETAILED STATS", "SHIFT + F1"),
            new("WORLD DEBUG", "F2")
        };
        if (!DeveloperToolsCapability.Current.IsCompiled || developerSessionActive == false) lines.RemoveAll(line => line.Label == "WORLD DEBUG");
        else
        {
            lines.Add(new("DEVELOPER TOOLS", "F1 / PAUSE MENU"));
            lines.Add(new("DIAGNOSTIC CHECKBOXES", "F1 / VISUALIZATION"));
        }
        lines.AddRange(GameplayBindingRegistry.Definitions.Select(definition =>
            new FrontendDetailLineView(definition.Label, gameplay.Prompt(definition.Action))));
        if (RtsCameraFocusController.IsHomeCameraBinding(bindings))
            lines.Add(new("HOME", "CAMERA BINDING"));
        return FrontendSurfaceView.Detail("CONTROLS", lines,
            "UP/DOWN / WHEEL SCROLL   " + footer) with { Kind = FrontendSurfaceKind.Controls, Code = "KEY" };
    }

    /// <summary>Every unit of the game with its model, its values and what it needs. All of it follows from the content.</summary>
    internal static FrontendSurfaceView Units(UnitLibraryModel model, int visibleRows = FrontendDesign.MaximumVisibleDetailRows, bool turns = true)
    {
        ArgumentNullException.ThrowIfNull(model);
        int start = model.VisibleStartIndex(visibleRows);
        return FrontendSurfaceView.Detail("UNITS",
            [.. model.Entries.Skip(start).Take(visibleRows).Select(unit => new FrontendDetailLineView(UnitMenuText.GroupLabel(UnitGroups.Of(unit)), UnitLibraryText.Name(unit),
                IsFocused: unit == model.Focused, IsSelectable: true))],
            "UP/DOWN  UNIT     LEFT/RIGHT  GROUP     ESC  BACK") with
        {
            Code = "TOE", TotalDetailRows = model.Entries.Count, DetailRowOffset = start, Info = UnitLibraryText.Panel(model.Focused),
            Model = new(model.Focused.Id, turns), Note = UnitLibraryText.Summary(model.Focused)
        };
    }

    internal static FrontendSurfaceView Credits()
    {
        return FrontendSurfaceView.Detail(
            "CREDITS",
            [
                new("STUDIO", CreditsModel.Studio),
                new("LEAD DEVELOPER", CreditsModel.LeadDeveloper),
                new("FORGELINE VERSION", ClientBuildIdentity.ProductVersion),
                new("ENGINE", CreditsModel.Engine),
                .. CreditsModel.MapData.Select((line, index) => new FrontendDetailLineView(index == 0 ? "MAP DATA" : "", line))
            ],
            "ESC  BACK") with { Kind = FrontendSurfaceKind.Credits, Code = "INF" };
    }
}
