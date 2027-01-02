using System.Globalization;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

[Collection("Exclusive native and timing qualification")]
public sealed class SkirmishChoiceTests
{
    private static readonly string Assets = new('a', 64);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly SeededSkirmishOptions[] OneChoiceEach =
    [
        new(), new() { SizeInChunks = 8 }, new() { Profile = SeededSkirmishProfile.Town }, new() { Settlements = SeededSkirmishSettlements.ManySettlements },
        new() { Climate = SeededSkirmishClimate.Winter }, new() { Forest = SeededSkirmishForest.DenseForest }, new() { Hills = SeededSkirmishHills.HighHills },
        new() { Water = SeededSkirmishWater.OneRiver }, new() { Water = SeededSkirmishWater.Coast }, new() { Starts = SeededSkirmishStarts.CornerStarts }
    ];

    [Fact]
    public void EveryPresetIsDifferentHasANameAndGivesAMap()
    {
        Assert.Equal(5, SeededSkirmishOptions.Presets.Count);
        Assert.Equal(5, SeededSkirmishOptions.Presets.Select(preset => preset.Options).Distinct().Count());
        foreach (var (key, options) in SeededSkirmishOptions.Presets)
        {
            Assert.NotEqual(key, SeededSkirmishText.Get(key));
            Assert.Equal(key, options.Preset);
            var package = GeneratedMapCompiler.Compile(options.CreateRecipe(17), Assets, Token);
            Assert.Equal(options.CreateRecipe(17), package.Manifest.Recipe);
        }
    }

    [Fact]
    public void EveryChoiceChangesThePictureAndTheSameChoicesGiveTheSamePicture()
    {
        var pictures = OneChoiceEach.Select(options => GeneratedMapPreview.Create(GeneratedMapCompiler.Compile(options.CreateRecipe(18), Assets, Token), Token)).ToArray();
        for (int a = 0; a < pictures.Length; a++)
            for (int b = a + 1; b < pictures.Length; b++) Assert.False(Same(pictures[a], pictures[b]), $"The choices {a} and {b} give one picture.");
        Assert.True(Same(pictures[0], GeneratedMapPreview.Create(GeneratedMapCompiler.Compile(OneChoiceEach[0].CreateRecipe(18), Assets, Token), Token)));
        Assert.All(pictures, picture =>
        {
            Assert.Equal(["1", "2"], picture.Marks.Where(mark => mark.Label.Length > 0).Select(mark => mark.Label));
            Assert.Contains(picture.Marks, mark => mark.Color == GeneratedMapPreview.Ore);
            Assert.True(picture.WidthMeters > 0 && picture.Deposits > 0);
        });

        static bool Same(MapPreviewPicture a, MapPreviewPicture b) => a.Chart.Detail.Pixels.AsSpan().SequenceEqual(b.Chart.Detail.Pixels) && a.Marks.SequenceEqual(b.Marks) && a.BiomeProfileId == b.BiomeProfileId;
    }

    [Fact]
    public void ARandomStartIsDecidedByTheSeed()
    {
        var options = new SeededSkirmishOptions { Starts = SeededSkirmishStarts.RandomStarts };
        bool[] corners = [.. Enumerable.Range(0, 32).Select(seed => options.CreateRecipe((ulong)seed).CornerStarts)];
        Assert.Contains(true, corners); Assert.Contains(false, corners);
        Assert.Equal(corners[7], options.CreateRecipe(7).CornerStarts);
    }

    [Fact]
    public void RandomCombinationsStayWithinWhatEveryComputerCanPrepare()
    {
        var draft = new SeededSkirmishModel();
        var random = new Random(5);
        var seen = new HashSet<SeededSkirmishOptions>();
        for (int i = 0; i < 200; i++)
        {
            var before = draft.Options;
            draft.ChooseRandom(random);
            Assert.NotEqual(before, draft.Options);
            Assert.InRange(draft.SizeInChunks, 8, 16);
            Assert.True(draft.TryCreateRecipe(out _));
            seen.Add(draft.Options);
        }
        Assert.True(seen.Count > 150);
    }

    [Fact]
    public void AMenuChoiceWithoutMeaningStaysOff()
    {
        var model = Generated();
        while (model.Generated.Options.HasSettlements) model.Generated.AdjustProfile(1);
        var before = model.Generated.Options;
        model.Generated.AdjustSettlements(1);
        Assert.Equal(before, model.Generated.Options);
        model.FocusRow(NewGameModel.SettlementsRow);
        var line = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
        Assert.False(line.CanIncrease);
        Assert.Equal(SeededSkirmishText.Get("NoSettlements"), line.Value);
    }

    [Fact]
    public void ACoastFixesWhereTheBasesStand()
    {
        var model = Generated();
        model.Generated.AdjustStarts(1);
        while (model.Generated.Options.Water != SeededSkirmishWater.Coast) model.Generated.AdjustWater(1);
        var before = model.Generated.Options;
        model.Generated.AdjustStarts(1);
        Assert.Equal(before, model.Generated.Options);
        Assert.True(model.Generated.TryCreateRecipe(out var recipe));
        Assert.True(recipe!.Coast);
        Assert.False(recipe.CornerStarts);
        model.FocusRow(NewGameModel.StartsRow);
        var line = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
        Assert.False(line.CanIncrease);
        Assert.Equal(SeededSkirmishText.Get("OppositeStarts"), line.Value);
        // A favorite from before the resource fields can become a coast, too.
        Assert.True((before with { OldDeposits = true }).CreateRecipe(3).Coast);
        Assert.Equal("QualificationError", NewGameSelectionController.AdviceFor("Generated map qualification failed: X", before));
    }

    [Theory]
    [InlineData(NewGameModel.PresetRow)]
    [InlineData(NewGameModel.SizeRow)]
    [InlineData(NewGameModel.ProfileRow)]
    [InlineData(NewGameModel.SettlementsRow)]
    [InlineData(NewGameModel.ClimateRow)]
    [InlineData(NewGameModel.ForestRow)]
    [InlineData(NewGameModel.HillsRow)]
    [InlineData(NewGameModel.WaterRow)]
    [InlineData(NewGameModel.StartsRow)]
    public void EveryRowChangesItsOwnChoiceByKeyboardAndByPointerInTheSmallestWindow(int row)
    {
        using var directory = new TemporaryFolder(); var model = Generated();
        using var controller = Controller(model, directory);
        var layout = FrontendDesign.ResolveLayout(1280, 720, 2, 192);
        model.VisibleCapacity = layout.Geometry.VisibleDetailRows; model.FocusRow(row);
        var before = model.Generated.Options;
        controller.Handle(Key(PlatformKey.Right), layout, false, false, false);
        var after = model.Generated.Options;
        Assert.NotEqual(before, after);
        var view = FrontendPresentationAdapter.NewGame(model);
        Assert.True(Assert.Single(view.DetailLines, line => line.IsFocused).CanIncrease);

        var button = layout.Geometry.Decrease(row - model.VisibleStart);
        var pointer = new InputState();
        pointer.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)button.X + 3, (int)button.Y + 3));
        controller.Handle(pointer, layout, false, false, true);
        if (row == NewGameModel.PresetRow) Assert.Equal(SeededSkirmishOptions.Presets[^1].Options, model.Generated.Options);
        else Assert.Equal(before, model.Generated.Options);
    }

    [Theory]
    [InlineData(1280, 720, 1f, 96f)]
    [InlineData(1280, 720, 2f, 192f)]
    [InlineData(1920, 1080, 1f, 96f)]
    [InlineData(3440, 1440, 2f, 144f)]
    public void ThePictureHasRoomBesideTheRows(int width, int height, float scale, float dpi)
    {
        var geometry = FrontendDesign.ResolveLayout(width, height, scale, dpi).Geometry;
        var place = geometry.MapPreview;
        Assert.True(place.Width >= 300, $"{place.Width}");
        Assert.True(place.X >= geometry.Details.Right && place.Right <= width);
        Assert.True(place.Y >= 0 && place.Bottom + 52 * geometry.Scale <= geometry.PrimaryAction.Bottom);
    }

    [Fact]
    public void FavoritesAndTheLastChoiceSurviveARestartOfTheGame()
    {
        using var directory = new TemporaryFolder();
        var model = Generated(); var layout = FrontendDesign.ResolveLayout(1920, 1080);
        using (var controller = Controller(model, directory))
        {
            model.Generated.SetSeedText("4711"); model.Generated.AdjustPreset(1); model.Generated.AdjustPreset(1);
            model.FocusRow(NewGameModel.FavoriteNameRow);
            var typing = new InputState(); foreach (char c in "Hafen* 1") typing.Apply(PlatformInputEvent.Text(c));
            controller.Handle(typing, layout, false, false, false);
            Assert.Equal("Hafen 1", model.Generated.FavoriteName);
            model.FocusRow(NewGameModel.SaveFavoriteRow); controller.Handle(new(), layout, true, false, false);
            Assert.Equal("Hafen 1", model.Generated.Favorite!.Name);
            model.Generated.SetSeedText("12"); model.FocusRow(NewGameModel.SaveFavoriteRow); model.Generated.SetFavoriteName(string.Empty);
            controller.Handle(new(), layout, true, false, false);
            Assert.Equal(2, model.Generated.Favorites.Count);
        }
        var later = Generated();
        using var next = Controller(later, directory);
        Assert.Equal(model.Generated.Options, later.Generated.Options);
        Assert.Equal("12", later.Generated.SeedText);
        Assert.Equal(model.Generated.Favorites, later.Generated.Favorites);
        later.FocusRow(NewGameModel.FavoriteRow); next.Handle(Key(PlatformKey.Right), layout, false, false, false);
        Assert.Equal("4711", later.Generated.SeedText);
        later.FocusRow(NewGameModel.RemoveFavoriteRow); next.Handle(new(), layout, true, false, false);
        Assert.Equal("12", Assert.Single(new SkirmishSettingsStore(directory.File).Load().Favorites).Seed);
    }

    [Fact]
    public void AFavoriteFromBeforeTheFieldsKeepsItsMapUntilAChoiceChanges()
    {
        using var directory = new TemporaryFolder();
        File.WriteAllText(directory.File, "{\"FormatVersion\":1,\"Last\":{\"Seed\":\"5\",\"Options\":{\"SizeInChunks\":16}},\"Favorites\":[{\"Name\":\"Old\",\"Seed\":\"7\",\"Options\":{\"SizeInChunks\":16}}]}");
        var settings = new SkirmishSettingsStore(directory.File).Load();
        var model = new SeededSkirmishModel();
        model.Restore(settings.Last!.Seed, settings.Last.Options);
        Assert.Equal(ProceduralStrategicLayoutGenerator.FieldRulesProfile, Rules());
        var old = Assert.Single(settings.Favorites);
        model.Restore(old.Seed, old.Options);
        Assert.Equal(ProceduralStrategicLayoutGenerator.RulesProfile, Rules());
        model.AdjustForest(1);
        Assert.Equal(ProceduralStrategicLayoutGenerator.FieldRulesProfile, Rules());

        string Rules()
        {
            Assert.True(model.TryCreateRecipe(out var recipe));
            return recipe!.Terrain.Generation.RulesProfileId;
        }
    }

    [Fact]
    public void TenMapsFitAndAKnownNameIsReplaced()
    {
        var draft = new SeededSkirmishModel();
        for (int i = 0; i < SeededSkirmishModel.MaximumFavorites; i++)
        {
            draft.SetSeedText(i.ToString(CultureInfo.InvariantCulture)); draft.SetFavoriteName("Map " + i);
            Assert.True(draft.SaveFavorite());
        }
        draft.SetSeedText("99"); draft.SetFavoriteName("One more");
        Assert.False(draft.SaveFavorite()); Assert.Equal(SeededSkirmishText.Get("FavoritesFull"), draft.Feedback);
        draft.SetFavoriteName("map 3");
        Assert.True(draft.SaveFavorite());
        Assert.Equal(SeededSkirmishModel.MaximumFavorites, draft.Favorites.Count);
        Assert.Equal("99", draft.Favorites[3].Seed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("nonsense")]
    [InlineData("{\"FormatVersion\":9}")]
    [InlineData("{\"FormatVersion\":1,\"Last\":{\"Seed\":\"x\",\"Options\":{\"SizeInChunks\":13}},\"Favorites\":[null,{\"Name\":\"\",\"Seed\":\"1\",\"Options\":{}}]}")]
    public void ADamagedFileOnlyLosesItsContent(string content)
    {
        using var directory = new TemporaryFolder();
        File.WriteAllText(directory.File, content);
        var settings = new SkirmishSettingsStore(directory.File).Load();
        Assert.Null(settings.Last); Assert.Empty(settings.Favorites);
    }

    [Theory]
    [InlineData("Generated map failed the complete strategic audit: X", "ChangeSettlements")]
    [InlineData("Generated map qualification failed: PlacementExhausted: start", "ChangeHills")]
    [InlineData("Generated map qualification failed: AuditRejected: X", "ChangeWater")]
    public void AFailureNamesAChoiceThatCanHelp(string reason, string expected)
    {
        var options = new SeededSkirmishOptions { Hills = SeededSkirmishHills.HighHills, Water = SeededSkirmishWater.OneRiver };
        string advice = NewGameSelectionController.AdviceFor(reason, options);
        Assert.Equal(expected, advice);
        Assert.NotEqual(advice, SeededSkirmishText.Get(advice));
        Assert.Equal("ChangeStarts", NewGameSelectionController.AdviceFor("Generated map qualification failed: X", new() { Starts = SeededSkirmishStarts.CornerStarts }));
        Assert.Equal("QualificationError", NewGameSelectionController.AdviceFor("Generated map qualification failed: X", new()));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void EveryTextOfTheMenuExistsAndFits(string culture)
    {
        var before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var model = Generated(); model.VisibleCapacity = 7;
            var geometry = FrontendDesign.ResolveLayout(1280, 720, 2, 192).Geometry;
            for (int step = 0; step < 12; step++)
            {
                for (int row = 0; row < NewGameModel.FirstHashRow; row++)
                {
                    model.FocusRow(row);
                    var line = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
                    Assert.Equal(line.Label, FrontendDesign.FitText(line.Label, geometry.DetailLabel(0).Width / geometry.Scale, 18));
                    if (row != 1) Assert.Equal(line.Value, FrontendDesign.FitText(line.Value, geometry.DetailValue(0, true).Width / geometry.Scale - 28, 18, bold: true));
                }
                model.Generated.AdjustPreset(1); model.Generated.AdjustSettlements(step); model.Generated.AdjustForest(1); model.Generated.AdjustHills(1); model.Generated.AdjustStarts(1);
                if (step > 5) model.Generated.AdjustPreset(1);
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static NewGameModel Generated() { var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated); return model; }
    private static InputState Key(PlatformKey key) { var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, key)); return input; }
    private static NewGameSelectionController Controller(NewGameModel model, TemporaryFolder folder) =>
        new(model, new ClientGeneratedMapStore(folder.Path, Assets), new Clipboard(), settings: new SkirmishSettingsStore(folder.File));

    private sealed class Clipboard : ISeedClipboard
    {
        public bool Copy(string value) => true;
        public bool Paste(out string value) { value = "17"; return true; }
    }

    private sealed class TemporaryFolder : IDisposable
    {
        internal TemporaryFolder() => Directory.CreateDirectory(Path);
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "forgeline-choices-" + Guid.NewGuid().ToString("N"));
        internal string File => System.IO.Path.Combine(Path, SkirmishSettingsStore.FileName);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
