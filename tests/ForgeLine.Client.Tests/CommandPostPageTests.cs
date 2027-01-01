using System.Globalization;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation;
using ForgeLine.Game;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class CommandPostPageTests
{
    [Theory]
    [InlineData(1280, 720, 1f)] [InlineData(1280, 720, 2f)] [InlineData(1920, 1080, 1f)] [InlineData(1920, 1080, 2f)] [InlineData(3840, 2160, 1f)] [InlineData(3840, 2160, 2f)] [InlineData(3440, 1440, 1f)]
    public void TheOrderHasItsMapBetweenTheRowsAndTheSituation(int width, int height, float scale)
    {
        FrontendGeometry page = FrontendDesign.ResolveLayout(width, height, scale, order: true).Geometry;
        Assert.True(page.Order);
        Assert.True(page.MapPreview.X > page.DetailRow(0).Right && page.Info.X > page.MapPreview.Right && page.Info.Right <= width);
        Assert.InRange(page.MapPreview.Bottom, 1, height);
        Assert.True(page.MapPreview.Width >= 200 && page.Info.Width >= 240 * page.Scale);
        Assert.True(page.Decrease(0).X > page.DetailValue(0, true).X + 90 * page.Scale);
        Assert.True(page.SecondaryAction.Right < page.PrimaryAction.X);
    }

    [Fact]
    public void AWindowWithoutRoomKeepsTheRowsAndLeavesTheRestAway()
    {
        FrontendGeometry page = FrontendDesign.ResolveLayout(960, 850, 2, order: true).Geometry;
        Assert.False(page.Order);
        Assert.Equal(default, page.Info);
        Assert.Equal(FrontendDesign.ResolveLayout(960, 850, 2).Geometry.DetailRow(0), page.DetailRow(0));
    }

    [Fact]
    public void OneKeyStartsAMatchAndTheGroupsLeadToTheirRows()
    {
        var model = new NewGameModel(ClientApplication.InspectScenarios());
        var layout = FrontendDesign.ResolveLayout(1920, 1080, order: true);
        using var controller = new NewGameSelectionController(model, new ClientGeneratedMapStore(Path.GetTempPath(), new string('a', 64)), new NoClipboard());
        Assert.NotNull(controller.Handle(new InputState(), layout, enter: true, escape: false, pointerPressed: false));

        model.SelectMapKind(SkirmishMapKind.Generated);
        for (int group = 0; group < NewGameModel.Groups.Count; group++)
        {
            FrontendRegion tab = layout.Geometry.SettingsTab(group);
            var input = new InputState();
            input.BeginFrame();
            input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)(tab.X + tab.Width / 2), (int)(tab.Y + tab.Height / 2)));
            Assert.Null(controller.Handle(input, layout, false, false, pointerPressed: true));
            Assert.Equal((NewGameModel.Groups[group], group), (model.FocusedRow, model.FocusedGroup));
            Assert.InRange(model.FocusedRow - model.VisibleStart, 0, model.VisibleCapacity - 1);
            Assert.True(FrontendPresentationAdapter.NewGame(model).SettingsTabs![group].IsFocused);
        }
        // The keyboard passes every row, and the window only moves at its edges.
        model.FocusRow(0);
        for (int row = 0; row < model.RowCount; row++)
        {
            Assert.Equal(row, model.FocusedRow);
            Assert.InRange(row - model.VisibleStart, 0, model.VisibleCapacity - 1);
            int start = model.VisibleStart;
            model.MoveFocus(1);
            Assert.True(row == model.RowCount - 1 || model.VisibleStart - start is 0 or 1);
        }
    }

    [Fact]
    public void TheSituationTellsTheNumbersOfTheFinishedMap()
    {
        var sheets = new ClientMapSheets(null);
        var model = new NewGameModel(ClientApplication.InspectScenarios());
        Assert.Null(FrontendPresentationAdapter.NewGame(model, sheets).MapPreview!.Value.Picture);
        Assert.True(SpinWait.SpinUntil(() => sheets.Find(model.SelectedScenario.Key) is not null, TimeSpan.FromSeconds(60)));
        FrontendSurfaceView view = FrontendPresentationAdapter.NewGame(model, sheets);
        MapPreviewPicture map = view.MapPreview!.Value.Picture!;
        Assert.Equal(["1", "2"], map.Marks.Where(static mark => mark.Label.Length > 0).Select(static mark => mark.Label));
        Assert.Contains(view.Info!.Lines, line => line.Label == "Crossings" && line.Value == $"{map.Crossings}");
        Assert.True(map is { Crossings: 2, Buildings: > 0, Deposits: > 0 });
        // A map that cannot be read leaves the page as it is.
        Assert.Null(sheets.Find("unknown.map"));
    }

    [Fact]
    public void SavesAreListedByPlaceTimeAndSituation()
    {
        var entry = new LoadGameEntry("a", "manual-a", "a", 75_340, LoadGameEntryState.Available)
        { CompositionKey = "x", Place = "Split Basin", SavedAt = new DateTime(2026, 12, 30, 18, 40, 0), Situation = new(31, 14, 6) };
        FrontendSurfaceView view = FrontendPresentationAdapter.LoadGame(new([entry, new("b", "manual-b", "b", 0, LoadGameEntryState.Corrupt)]));
        Assert.Equal("Split Basin", view.DetailLines[0].Label);
        Assert.StartsWith("1:02:47 / ", view.DetailLines[0].Value, StringComparison.Ordinal);
        Assert.Contains(view.Info!.Lines, static line => line is { Label: "Units now", Value: "31" });
        Assert.Contains(view.Info.Lines, static line => line.Value == "manual-a");
        Assert.Equal("manual-b", view.DetailLines[1].Label);
        Assert.Equal("CONTINUE WITH", FrontendPresentationAdapter.MainMenu(new MainMenuModel(true), new([entry])).Info!.Title);
        Assert.Null(FrontendPresentationAdapter.MainMenu(new MainMenuModel(false), new([])).Info);
    }

    [Fact]
    public void LoadingShowsTheStepsThatAreReallyTaken()
    {
        var fresh = ClientSessionLoadingLoop.Surface(new(ClientSessionLoadPhase.ScenarioAssembly)).DetailLines;
        Assert.Equal(["DONE", "RUNNING", "WAITING", "WAITING"], fresh.Select(static step => step.Value));
        var brief = ClientLoadingBrief.For(ClientSessionRequest.Load(new("a", "a", "a", 9, LoadGameEntryState.Available) { Place = "Split Basin" }), null, 3);
        FrontendSurfaceView saved = ClientSessionLoadingLoop.Surface(new(ClientSessionLoadPhase.Replay, 1, 2), brief: brief);
        Assert.Equal(6, saved.DetailLines.Count);
        Assert.Equal("Split Basin", saved.Info!.Title);
        Assert.Equal(8, Enumerable.Range(0, 8).Select(turn => ClientLoadingBrief.For(ClientSessionRequest.NewGame(1, "x"), null, turn).Unit.Id).Distinct().Count());
    }

    [Fact]
    public void EveryFixedTextOfThePagesHasGermanWords()
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
            var generated = new NewGameModel(ClientApplication.InspectScenarios());
            generated.SelectMapKind(SkirmishMapKind.Generated);
            var places = new NewGameModel(places: ClientApplication.InspectPlaces());
            places.SelectMapKind(SkirmishMapKind.Places);
            FrontendSurfaceView[] pages =
            [
                FrontendPresentationAdapter.MainMenu(new MainMenuModel(true)), FrontendPresentationAdapter.PauseMenu(new PauseMenuModel()),
                FrontendPresentationAdapter.NewGame(new NewGameModel()), FrontendPresentationAdapter.NewGame(generated), FrontendPresentationAdapter.NewGame(places), FrontendPresentationAdapter.LoadGame(new([])),
                FrontendPresentationAdapter.LoadGame(new([new("a", "1", "a", 9, LoadGameEntryState.Incompatible)])), FrontendPresentationAdapter.Controls(new RtsCameraBindings()),
                FrontendPresentationAdapter.Units(new UnitLibraryModel(DirectorateContent.CreateUnitCatalog().Definitions)) with { Info = null },
                .. Enum.GetValues<ClientSessionLoadPhase>().Select(static phase => ClientSessionLoadingLoop.Surface(new(phase, 1, 2)))
            ];
            var known = HudText.Labels.Where(static key => key.StartsWith("Menu.", StringComparison.Ordinal)).Select(static key => key[5..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            foreach (FrontendSurfaceView page in pages)
            {
                IEnumerable<string> texts = page.MenuEntries.Select(static item => item.Label).Concat(page.Info?.Lines.Select(static line => line.Label) ?? []).Append(page.Title).Append(page.Status);
                if (page.Kind is FrontendSurfaceKind.Loading or FrontendSurfaceKind.Controls) texts = texts.Concat(page.DetailLines.Select(static line => line.Label)).Append(page.Footer);
                missing.UnionWith(texts.Where(text => text.Length > 0 && !known.Contains(text) && HudText.Menu(text) == text && !text.Split(" / ").All(known.Contains)));
            }
            // The settings have a table of their own for labels and help; their values are said like every other word.
            var settings = new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings()));
            foreach (FrontendSettingsSection section in Enum.GetValues<FrontendSettingsSection>())
            {
                var interaction = new SettingsInteractionModel { VisibleCapacity = 7 };
                interaction.SelectSection(section);
                var german = new List<string>();
                for (int row = 0; row < interaction.SectionFieldCount; row++, interaction.MoveNext()) german.AddRange(Words(FrontendPresentationAdapter.Settings(settings, interaction)));
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
                interaction.SelectSection(section);
                var english = new HashSet<string>(StringComparer.Ordinal);
                for (int row = 0; row < interaction.SectionFieldCount; row++, interaction.MoveNext()) english.UnionWith(Words(FrontendPresentationAdapter.Settings(settings, interaction)));
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
                missing.UnionWith(german.Where(text => english.Contains(text) && text.Count(char.IsLetter) > 2 && !known.Contains(text)));
            }
            Assert.True(missing.Count == 0, "No German words: " + string.Join(" | ", missing));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static IEnumerable<string> Words(FrontendSurfaceView page) =>
        page.DetailLines.SelectMany(static line => new[] { line.Label, line.Value }).Append(page.Footer).Append(page.Note).Concat(page.SettingsTabs!.Select(static tab => tab.Label)).SelectMany(static text => text.Split(" / "));

    private sealed class NoClipboard : ISeedClipboard
    {
        public bool Copy(string value) => false;
        public bool Paste(out string value) { value = string.Empty; return false; }
    }
}
