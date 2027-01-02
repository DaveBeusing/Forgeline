using System.Globalization;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation;
using ForgeLine.UI;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

// Real map preparation has a bounded deadline and must not compete with other test collections.
[Collection("Exclusive native and timing qualification")]
public sealed class SeededSkirmishTests
{
    private static readonly string Assets = new('a', 64);
    private static readonly Lazy<GeneratedMapPackage> Package = new(() =>
        GeneratedMapCompiler.Compile(new GeneratedMapRecipe { SettlementProfileId = SettlementGenerator.CountrysideProfile, ScatterProfileId = "scatter.temperate.v2", CompositionProfileId = MapCompositionProfiles.Strongholds }.WithFields(), Assets));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0", 0UL)]
    [InlineData("17", 17UL)]
    [InlineData("18446744073709551615", ulong.MaxValue)]
    [InlineData("0xffffffffffffffff", ulong.MaxValue)]
    [InlineData("0XAbCd", 43981UL)]
    public void DecimalAndExplicitHexSeedsAreExact(string text, ulong expected)
    { Assert.True(SeededSkirmishModel.TryParseSeed(text, out ulong value)); Assert.Equal(expected, value); }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 17")]
    [InlineData("17 ")]
    [InlineData("0x")]
    [InlineData("FFFF")]
    [InlineData("18446744073709551616")]
    [InlineData("0x10000000000000000")]
    [InlineData("1e3")]
    public void MalformedOrOverflowingSeedsCannotPrepareOrStart(string text)
    {
        var draft = new SeededSkirmishModel(); draft.SetSeedText(text);
        Assert.False(draft.TryCreateRecipe(out _)); Assert.False(draft.Ready); Assert.NotEmpty(draft.Feedback);
    }

    [Fact]
    public void MapsWithSettlementsComeFirstAndTheOldOnesLast()
    {
        var maps = ClientApplication.InspectScenarios();
        Assert.All(maps, map => Assert.True(map.Available, map.Error));
        Assert.Equal([SettledBattlefields.FieldsCentralDivideKey, SettledBattlefields.FieldsSplitBasinKey], maps.Take(2).Select(m => m.Key));
        Assert.Equal(["Central Divide / Nature", "Split Basin / Nature"], maps.TakeLast(2).Select(m => m.DisplayName));
    }

    [Fact]
    public void SeedSizeAndProfileEditsInvalidateQualificationAndRespectCompilerBounds()
    {
        var draft = new SeededSkirmishModel();
        draft.Complete(new(1, new string('a', 64), new string('b', 64)));
        draft.SetSeedText(new string('1', 100));
        Assert.False(draft.Ready); Assert.False(draft.TryCreateRecipe(out _));
        draft.SetSeedText("0x11");
        draft.AdjustSize(-1); draft.AdjustSize(-1);
        Assert.Equal(8, draft.SizeInChunks);
        draft.AdjustSize(1); draft.AdjustSize(1);
        Assert.Equal(16, draft.SizeInChunks);
        draft.AdjustSize(1); draft.AdjustSize(1); draft.AdjustSize(1);
        Assert.Equal(32, draft.SizeInChunks);
        Assert.True(draft.TryCreateRecipe(out var large)); large!.Validate();
        draft.AdjustSize(-1); draft.AdjustSize(-1);
        Assert.Equal(16, draft.SizeInChunks);
        // One step back from the first landscape is the last one.
        draft.AdjustProfile(-1); draft.AdjustForest(-1);
        Assert.Equal(SeededSkirmishProfile.Temperate, draft.Profile);
        Assert.True(draft.TryCreateRecipe(out var recipe));
        recipe!.Validate(); Assert.Equal(350, recipe.ScatterDensityPermille); Assert.Equal(17UL, recipe.Terrain.Generation.Seed);
        Assert.Equal(2, draft.Players);
    }

    [Theory]
    [InlineData(16, 4, 2, false)]
    [InlineData(24, 16, 8, false)]
    [InlineData(24, 8, 8, true)]
    [InlineData(32, 16, 8, false)]
    [InlineData(32, 16, 4, true)]
    [InlineData(32, 12, 16, true)]
    public void LargeSizesWarnAComputerThatIsTooSmallButStayAvailable(int side, int memoryGigabytes, int threads, bool warns)
    {
        // Windows reports a little less than the installed memory.
        var draft = new SeededSkirmishModel(new SkirmishMachine((long)(memoryGigabytes * .95 * 1024 * 1024 * 1024), threads));
        while (draft.SizeInChunks < side) draft.AdjustSize(1);

        Assert.Equal(warns, draft.SizeAdvice is not null);
        Assert.DoesNotContain("{", draft.SizeAdvice ?? "", StringComparison.Ordinal);
        Assert.True(draft.TryCreateRecipe(out _));
    }

    [Theory]
    [InlineData(0, "settlement.countryside.v1")]
    [InlineData(1, "settlement.town.v1")]
    [InlineData(2, "settlement.industrial.v1")]
    [InlineData(3, null)]
    public void EachLandscapeHasATextAndSelectsItsSettlements(int steps, string? expected)
    {
        var draft = new SeededSkirmishModel();
        for (int i = 0; i < steps; i++) draft.AdjustProfile(1);
        Assert.True(draft.TryCreateRecipe(out var recipe));
        Assert.Equal(expected, recipe!.SettlementProfileId);
        Assert.NotEqual(draft.Profile.ToString(), SeededSkirmishText.Get(draft.Profile.ToString()));
    }

    [Fact]
    public void TheWaterRowChoosesRiversOrACoast()
    {
        var draft = new SeededSkirmishModel();
        Assert.True(draft.TryCreateRecipe(out var dry));
        foreach ((int rivers, bool coast) in ((int, bool)[])[(1, false), (2, false), (0, true), (0, false)])
        {
            draft.AdjustWater(1);
            draft.AdjustSize(rivers == 2 ? 1 : 0);
            Assert.True(draft.TryCreateRecipe(out var recipe));
            Assert.Equal(rivers, recipe!.Rivers);
            Assert.Equal(coast, recipe.Coast);
            Assert.NotEqual(draft.Water.ToString(), SeededSkirmishText.Get(draft.Water.ToString()));
        }
        draft.AdjustSize(-1);
        // Without a river a draft is the recipe that older versions made.
        Assert.True(draft.TryCreateRecipe(out var again));
        Assert.Equal(dry, again);
    }

    [Theory]
    [InlineData(0, null, "biome.temperate.v1")]
    [InlineData(1, "biome.winter.v1", "biome.winter.v1")]
    [InlineData(2, "biome.autumn.v1", "biome.autumn.v1")]
    [InlineData(3, "biome.desert.v1", "biome.desert.v1")]
    [InlineData(4, null, "biome.temperate.v1")]
    public void EachClimateHasATextAndSelectsItsBiome(int steps, string? expected, string resolved)
    {
        var draft = new SeededSkirmishModel();
        for (int i = 0; i < steps; i++) draft.AdjustClimate(1);
        Assert.True(draft.TryCreateRecipe(out var recipe));
        Assert.Equal(expected, recipe!.BiomeProfileId);
        Assert.Equal(resolved, BiomeProfiles.Resolve(recipe.BiomeProfileId));
        Assert.NotEqual(draft.Climate.ToString(), SeededSkirmishText.Get(draft.Climate.ToString()));
    }

    [Theory]
    [InlineData(0, "settlement.desert.v1")]
    [InlineData(1, "settlement.desert_town.v1")]
    [InlineData(2, "settlement.industrial.v1")]
    [InlineData(3, null)]
    public void TheDesertBringsItsOwnSettlements(int steps, string? expected)
    {
        var draft = new SeededSkirmishModel();
        for (int i = 0; i < 3; i++) draft.AdjustClimate(1);
        for (int i = 0; i < steps; i++) draft.AdjustProfile(1);
        Assert.True(draft.TryCreateRecipe(out var recipe));
        Assert.Equal(expected, recipe!.SettlementProfileId);
    }

    [Theory]
    [InlineData("settlement.desert.v1")]
    [InlineData("settlement.desert_town.v1")]
    [InlineData("settlement.countryside.v1")]
    [InlineData("settlement.town.v1")]
    [InlineData("settlement.industrial.v1")]
    public void SettledMapsKeepTheGroundAndSceneryBudgets(string profile)
    {
        var package = GeneratedMapCompiler.Compile(new() { SettlementProfileId = profile, BiomeProfileId = SettlementGenerator.IsDesert(profile) ? BiomeProfiles.Desert : null }, Assets, Token);
        var ground = ClientGeneratedMapStore.CreateTerrainProfile(package, null);
        var scenery = ClientGeneratedMapStore.CreateDecorations(package, ground, Token).Capture();
        Assert.Equal(package.Manifest.DecorationInstances + SettlementYards.Create(package.Definition.Settlement, package.CreateTerrain()).Length, scenery.InstanceCount);
    }

    [Fact]
    public void TextPreservesOrderRepeatAndFocusSuppression()
    {
        var input = new InputState();
        foreach (char c in "0xff11") input.Apply(PlatformInputEvent.Text(c));
        Assert.Equal("0xff11", new string(input.TextInput));
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.D1));
        input.SuppressHeldInput(); input.Apply(PlatformInputEvent.Text('1')); Assert.True(input.TextInput.IsEmpty);
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyUp, PlatformKey.D1));
        input.Apply(PlatformInputEvent.Text('2')); input.Apply(PlatformInputEvent.FocusLost());
        Assert.True(input.TextInput.IsEmpty);
        for (int i = 0; i < 1000; i++) input.Apply(PlatformInputEvent.Text('3'));
        Assert.Equal(64, input.TextInput.Length); input.BeginFrame(); Assert.True(input.TextInput.IsEmpty);
    }

    [Fact]
    public void AuthoredPracticeSelectionAndSeedSurviveSwitchingModes()
    {
        var model = new NewGameModel([new("authored", "Authored", true), new("practice", "Practice", true)]);
        Assert.Equal(SkirmishMapKind.Authored, model.MapKind);
        model.SetSeed(123); model.MoveScenario(1); model.SelectMapKind(SkirmishMapKind.Generated);
        model.Generated.SetSeedText("999"); model.SelectMapKind(SkirmishMapKind.Authored);
        Assert.Equal("practice", model.SelectedScenario.Key); Assert.Equal(123UL, model.Configuration.Seed);
        Assert.True(model.CanStartSelectedScenario);
    }

    [Theory]
    [InlineData(1280, 720, 1f, 96f)]
    [InlineData(1280, 720, 2f, 192f)]
    [InlineData(3440, 1440, 2f, 144f)]
    public void PointerFocusScrollingAndFullHashUseRenderedGeometry(int width, int height, float scale, float dpi)
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        var layout = FrontendDesign.ResolveLayout(width, height, scale, dpi);
        model.VisibleCapacity = layout.Geometry.VisibleDetailRows; model.FocusRow(model.MapKindRow);
        var input = new InputState(); var mode = layout.Geometry.DetailRow(model.MapKindRow - model.VisibleStart);
        input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)(mode.X + 20), (int)(mode.Y + 10)));
        Assert.Null(controller.Handle(input, layout, false, false, true)); Assert.Equal(SkirmishMapKind.Generated, model.MapKind);
        model.Generated.Complete(new(1, new string('a', 64), new string('b', 64)));
        for (int row = NewGameModel.FirstHashRow; row < NewGameModel.GeneratedRowCount; row++)
        {
            model.FocusRow(row); var view = FrontendPresentationAdapter.NewGame(model);
            Assert.Equal(NewGameModel.GeneratedRowCount, view.TotalDetailRows); Assert.InRange(view.DetailLines.Count, 1, layout.Geometry.VisibleDetailRows);
            var focused = Assert.Single(view.DetailLines, line => line.IsFocused);
            Assert.Equal(new string(row < NewGameModel.FirstHashRow + 4 ? 'a' : 'b', 16), focused.Value);
            Assert.True(layout.Geometry.DetailRow(row - model.VisibleStart).Interactive);
        }
    }

    [Fact]
    public void ClipboardTypingBackspaceAndRandomizeAreActualActions()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated);
        var clipboard = new Clipboard { Value = "0x11" };
        using var controller = new NewGameSelectionController(model, directory.Store, clipboard);
        var layout = FrontendDesign.ResolveLayout(1920, 1080);
        var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.LeftControl));
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.V));
        controller.Handle(input, layout, false, false, false); Assert.Equal("0x11", model.Generated.SeedText);
        model.FocusRow(NewGameModel.CopyRow); Assert.Null(controller.Handle(new(), layout, true, false, false)); Assert.Equal("0x11", clipboard.Value);
        model.FocusRow(1); input = new(); input.Apply(PlatformInputEvent.Text('9'));
        controller.Handle(input, layout, false, false, false); Assert.Equal("9", model.Generated.SeedText);
        input = new(); input.Apply(PlatformInputEvent.Text('\b'));
        controller.Handle(input, layout, false, false, false); Assert.Equal(string.Empty, model.Generated.SeedText);
        model.FocusRow(NewGameModel.RandomizeRow); controller.Handle(new(), layout, true, false, false);
        Assert.True(model.Generated.TryCreateRecipe(out _)); Assert.False(model.Generated.Ready);
    }

    [Fact]
    public async Task PreparationCannotAutoStartAndNormalSessionSaveRestartRetainVerifiedMap()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated);
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        Assert.Null(controller.Primary()); Assert.True(controller.Busy); Assert.False(model.CanStartSelectedScenario);
        await Complete(controller);
        Assert.True(model.Generated.Ready); var request = controller.Primary(); Assert.NotNull(request);
        using var session = ClientSessionFactory.CreateOwned(request.Value, _ => { }, Token, generatedMaps: directory.Store);
        Assert.Equal(model.Generated.Identity!.Value.GameplaySha256, session.Runtime.RuntimeSettings.Composition.Identity!.MapSha256);
        Assert.NotNull(session.TerrainProfile); Assert.NotNull(session.Decorations); Assert.NotNull(session.GeneratedMap);
        int surroundings = session.TerrainProfile.CreateSurroundingPlants(session.Runtime.Terrain, Token).Sum(static chunk => chunk.Instances.Length);
        Assert.True(surroundings > 0);
        Assert.Equal(session.GeneratedMap.Manifest.DecorationInstances + SettlementYards.Create(session.GeneratedMap.Definition.Settlement, session.Runtime.Terrain).Length + surroundings, session.Decorations.Capture().InstanceCount);
        session.Runtime.Simulation.RunTicks(2, Token);
        string savePath = System.IO.Path.Combine(directory.Path, "test.save.json");
        var save = MatchPersistenceService.CaptureSave(session.Runtime);
        MatchPersistenceSerializer.WriteSaveCancellable(savePath, save, Token);
        using var restored = ClientSessionFactory.CreateOwned(ClientSessionRequest.Load(new("test", "test", savePath, 2, LoadGameEntryState.Available)), _ => { }, Token, generatedMaps: directory.Store);
        Assert.Equal(save.StateSha256, MatchAuthoritativeSnapshot.Capture(restored.Runtime).ComputeSha256());
        using var restarted = ClientSessionFactory.CreateOwned(ClientSessionRequest.Restart(restored.Runtime.RuntimeSettings), _ => { }, Token, generatedMaps: directory.Store);
        Assert.Equal(save.Configuration.Identity, restarted.Runtime.RuntimeSettings.Composition.Identity);
        Assert.Equal(0UL, restarted.Runtime.Simulation.CurrentTick.Value);
        var wrongAssets = new ClientGeneratedMapStore(directory.Path, new string('b', 64));
        Assert.Throws<ClientGeneratedMapException>(() => ClientSessionFactory.CreateOwned(request.Value, _ => { }, Token, generatedMaps: wrongAssets));
        File.Delete(System.IO.Path.Combine(directory.Path, request.Value.GeneratedManifestSha256!, GeneratedMapPackage.TerrainFileName));
        var missing = Assert.Throws<ClientGeneratedMapException>(() => ClientSessionFactory.CreateOwned(request.Value, _ => { }, Token, generatedMaps: directory.Store));
        Assert.Equal(ClientSessionLoadError.GeneratedMap, ClientSessionLoadingException.From(missing, ClientSessionLoadPhase.Configuration).Category);
        model.Generated.SetSeedText("18"); Assert.False(model.Generated.Ready); Assert.Null(controller.Primary());
    }

    [Fact]
    public async Task CancellationPumpsWithoutTransferringCandidateAndFailureAllowsRetry()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated);
        using var entered = new ManualResetEventSlim();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard(), (_, _, token) =>
        { entered.Set(); token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); return Package.Value; });
        Assert.Null(controller.Primary()); Assert.True(entered.Wait(TimeSpan.FromSeconds(5), Token));
        controller.Handle(new(), FrontendDesign.ResolveLayout(1920,1080), false, true, false);
        Assert.True(controller.ConsumedBack); Assert.Equal(SeededSkirmishState.Cancelling, model.Generated.State);
        await Complete(controller); Assert.False(model.Generated.Ready); Assert.Equal(SeededSkirmishState.Draft, model.Generated.State);
        using var failed = new NewGameSelectionController(model, directory.Store, new Clipboard(), (_, _, _) => throw new InvalidDataException("Generated map qualification failed: resource opening."));
        Assert.Null(failed.Primary()); await Complete(failed);
        Assert.Equal(SeededSkirmishState.Failed, model.Generated.State); Assert.Contains("SEED", model.Generated.Feedback);
        model.Generated.SetSeedText("17"); Assert.Equal(SeededSkirmishState.Draft, model.Generated.State);
    }

    [Fact]
    public void KeyboardSourceSelectionDoesNotStartAnAuthoredMatch()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.Tab));
        var layout = FrontendDesign.ResolveLayout(1920,1080);
        Assert.Null(controller.Handle(input,layout,false,false,false)); Assert.Equal(model.MapKindRow,model.FocusedRow);
        Assert.Null(controller.Handle(new(),layout,true,false,false)); Assert.Equal(SkirmishMapKind.Generated,model.MapKind);
        Assert.False(controller.Busy); Assert.False(model.CanStartSelectedScenario);
    }

    [Fact]
    public async Task DaylightChoiceReachesTheMatchItsSaveAndItsRestart()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        var layout = FrontendDesign.ResolveLayout(1920, 1080);
        // The row keeps its meaning on authored and generated maps.
        foreach (SkirmishMapKind kind in new[] { SkirmishMapKind.Authored, SkirmishMapKind.Generated })
        {
            model.SelectMapKind(kind); model.FocusRow(model.DaylightRow);
            var before = model.Configuration.Daylight;
            var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.Left));
            Assert.Null(controller.Handle(input, layout, false, false, false));
            Assert.NotEqual(before, model.Configuration.Daylight);
            var focused = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
            Assert.Equal(SeededSkirmishText.Get(model.Configuration.Daylight.ToString()), focused.Value);
        }
        Assert.Equal(MatchDaylight.Dusk, model.Configuration.Daylight);
        Assert.Null(controller.Primary()); await Complete(controller);
        Assert.Equal(MatchDaylight.Dusk, controller.Primary()!.Value.Daylight);

        model.SelectMapKind(SkirmishMapKind.Authored); model.AdjustDaylight(1);
        var request = controller.Primary()!.Value;
        using var session = ClientSessionFactory.CreateOwned(request, _ => { }, Token);
        Assert.Equal(MatchDaylight.Night, session.Runtime.RuntimeSettings.Scenario.Daylight);
        using var clear = ClientSessionFactory.CreateOwned(request with { Daylight = MatchDaylight.ClearDay }, _ => { }, Token);
        session.Runtime.Simulation.RunTicks(20, Token); clear.Runtime.Simulation.RunTicks(20, Token);
        var save = MatchPersistenceService.CaptureSave(session.Runtime); var clearSave = MatchPersistenceService.CaptureSave(clear.Runtime);
        // The choice is only a picture: both matches are in the same state.
        Assert.Equal(clearSave.StateSha256, save.StateSha256);
        string path = System.IO.Path.Combine(directory.Path, "night.save.json");
        MatchPersistenceSerializer.WriteSaveCancellable(path, save, Token);
        using var restored = ClientSessionFactory.CreateOwned(ClientSessionRequest.Load(new("night", "night", path, 20, LoadGameEntryState.Available)), _ => { }, Token);
        Assert.Equal(MatchDaylight.Night, restored.Runtime.RuntimeSettings.Scenario.Daylight);
        using var restarted = ClientSessionFactory.CreateOwned(ClientSessionRequest.Restart(restored.Runtime.RuntimeSettings), _ => { }, Token);
        Assert.Equal(MatchDaylight.Night, restarted.Runtime.RuntimeSettings.Scenario.Daylight);
        Assert.Equal(MatchDaylight.Night, MatchPersistenceSerializer.DeserializeReplay(MatchPersistenceSerializer.SerializeReplay(
            MatchPersistenceService.CaptureReplay(session.Runtime))).Configuration.Scenario.Daylight);
        // A clear-day save stays as it was before the choice existed.
        Assert.DoesNotContain("Daylight", MatchPersistenceSerializer.SerializeSave(clearSave), StringComparison.Ordinal);
        Assert.Contains("Daylight", MatchPersistenceSerializer.SerializeSave(save), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => (clear.Runtime.RuntimeSettings.Scenario with { Daylight = (MatchDaylight)9 }).Validate());
    }

    [Fact]
    public void FrontLineChoiceReachesTheMatchItsSaveAndItsRestart()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        var layout = FrontendDesign.ResolveLayout(1920, 1080);
        using (var usual = ClientSessionFactory.CreateOwned(controller.Primary()!.Value, _ => { }, Token)) Assert.Null(usual.Runtime.FrontLine);
        foreach (SkirmishMapKind kind in new[] { SkirmishMapKind.Generated, SkirmishMapKind.Authored })
        {
            model.SelectMapKind(kind); model.FocusRow(model.MatchTypeRow);
            var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.Right));
            Assert.Null(controller.Handle(input, layout, false, false, false));
            var focused = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
            Assert.Contains(model.Configuration.PointGoal.ToString(System.Globalization.CultureInfo.InvariantCulture), focused.Value, StringComparison.Ordinal);
        }
        Assert.Equal(FrontLineRules.DefaultPointGoal, model.Configuration.PointGoal);
        using var session = ClientSessionFactory.CreateOwned(controller.Primary()!.Value, _ => { }, Token);
        Assert.Equal(FrontLineRules.DefaultPointGoal, session.Runtime.FrontLine!.PointGoal);
        session.Runtime.Simulation.RunTicks(20, Token);
        string path = System.IO.Path.Combine(directory.Path, "front.save.json");
        MatchPersistenceSerializer.WriteSaveCancellable(path, MatchPersistenceService.CaptureSave(session.Runtime), Token);
        using var restored = ClientSessionFactory.CreateOwned(ClientSessionRequest.Load(new("front", "front", path, 20, LoadGameEntryState.Available)), _ => { }, Token);
        Assert.Equal(FrontLineRules.DefaultPointGoal, restored.Runtime.FrontLine!.PointGoal);
        using var restarted = ClientSessionFactory.CreateOwned(ClientSessionRequest.Restart(restored.Runtime.RuntimeSettings), _ => { }, Token);
        Assert.Equal(FrontLineRules.DefaultPointGoal, restarted.Runtime.FrontLine!.PointGoal);
        model.AdjustMatchType(1); model.AdjustMatchType(1);
        Assert.Equal(0, model.Configuration.PointGoal);
        foreach (OpponentDifficultyId attacks in HoldTheLineRules.Difficulties)
        {
            Assert.Equal(attacks, model.Configuration.HoldTheLine);
            Assert.Contains(SeededSkirmishText.Get("HoldTheLine" + attacks), FrontendPresentationAdapter.NewGame(model).DetailLines.Select(line => line.Value));
            using var town = ClientSessionFactory.CreateOwned(controller.Primary()!.Value, _ => { }, Token);
            Assert.Equal(attacks, town.Runtime.HoldTheLine!.Difficulty.Id);
            model.AdjustMatchType(1);
        }
        Assert.Equal((0, null), (model.Configuration.PointGoal, model.Configuration.HoldTheLine));
    }

    [Fact]
    public async Task CommanderChoiceReachesTheMatchItsSaveAndItsRestart()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel();
        using var controller = new NewGameSelectionController(model, directory.Store, new Clipboard());
        var layout = FrontendDesign.ResolveLayout(1920, 1080);
        Assert.Null(model.Configuration.Commander);
        // Random belongs to the seed.
        Assert.Equal(OpponentCommanders.Draw(model.Configuration.Seed), controller.Primary()!.Value.Commander);
        foreach (SkirmishMapKind kind in new[] { SkirmishMapKind.Authored, SkirmishMapKind.Generated })
        {
            model.SelectMapKind(kind); model.FocusRow(model.CommanderRow);
            var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.Right));
            Assert.Null(controller.Handle(input, layout, false, false, false));
            var focused = Assert.Single(FrontendPresentationAdapter.NewGame(model).DetailLines, line => line.IsFocused);
            Assert.Equal(SeededSkirmishText.Get("Commander" + model.Configuration.Commander), focused.Value);
            Assert.NotEqual("Commander" + model.Configuration.Commander, focused.Value);
        }
        Assert.Equal(OpponentCommanderId.Fox, model.Configuration.Commander);
        Assert.Null(controller.Primary()); await Complete(controller);
        Assert.Equal(OpponentCommanderId.Fox, controller.Primary()!.Value.Commander);

        model.SelectMapKind(SkirmishMapKind.Authored);
        using var session = ClientSessionFactory.CreateOwned(controller.Primary()!.Value, _ => { }, Token);
        Assert.Equal(OpponentCommanderId.Fox, Commander(session.Runtime));
        session.Runtime.Simulation.RunTicks(20, Token);
        string path = System.IO.Path.Combine(directory.Path, "fox.save.json");
        MatchPersistenceSerializer.WriteSaveCancellable(path, MatchPersistenceService.CaptureSave(session.Runtime), Token);
        using var restored = ClientSessionFactory.CreateOwned(ClientSessionRequest.Load(new("fox", "fox", path, 20, LoadGameEntryState.Available)), _ => { }, Token);
        Assert.Equal(OpponentCommanderId.Fox, Commander(restored.Runtime));
        using var restarted = ClientSessionFactory.CreateOwned(ClientSessionRequest.Restart(restored.Runtime.RuntimeSettings), _ => { }, Token);
        Assert.Equal(OpponentCommanderId.Fox, Commander(restarted.Runtime));
        model.AdjustCommander(-1); model.AdjustCommander(-1);
        Assert.Null(model.Configuration.Commander);
        model.AdjustCommander(-1);
        Assert.Equal(OpponentCommanderId.Foreman, model.Configuration.Commander);

        static OpponentCommanderId Commander(MatchRuntime match) => match.RuntimeSettings.Scenario.OpponentConfigurations
            [match.RuntimeSettings.Participants.First(p => p.IsComputerControlled).Player.Value].Commander.Id;
    }

    [Fact]
    public async Task CandidateMustMatchTheRequestedSeedAndPreset()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated);
        model.Generated.SetSeedText("18");
        using var controller = new NewGameSelectionController(model,directory.Store,new Clipboard(),(_,_,_) => Package.Value);
        Assert.Null(controller.Primary()); await Complete(controller);
        Assert.False(model.Generated.Ready); Assert.Equal(SeededSkirmishState.Failed,model.Generated.State);
    }

    [Fact]
    public async Task QueuedEnterCannotSkipTheFirstReadyPresentation()
    {
        using var directory = new TemporaryMaps(); var model = new NewGameModel(); model.SelectMapKind(SkirmishMapKind.Generated);
        using var controller = new NewGameSelectionController(model,directory.Store,new Clipboard(),(_,_,_) => Package.Value);
        Assert.Null(controller.Primary());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token); timeout.CancelAfter(TimeSpan.FromSeconds(45));
        while (!controller.PreparationFinished) await Task.Delay(10,timeout.Token);
        var input = new InputState(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown,PlatformKey.Enter));
        var layout = FrontendDesign.ResolveLayout(1920,1080);
        Assert.Null(controller.Handle(input,layout,true,false,false));
        Assert.True(model.Generated.Ready); Assert.NotEmpty(FrontendPresentationAdapter.NewGame(model).PrimaryAction);
        input.BeginFrame(); input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyUp,PlatformKey.Enter));
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown,PlatformKey.Enter));
        Assert.NotNull(controller.Handle(input,layout,true,false,false));
    }

    [Fact]
    public void NewTextResourcesResolveInEnglishAndGerman()
    {
        var before = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE"); Assert.Equal("KARTE VALIDIEREN", SeededSkirmishText.Get("Validate"));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US"); Assert.Equal("VALIDATE MAP", SeededSkirmishText.Get("Validate")); }
        finally { CultureInfo.CurrentUICulture = before; }
    }
    private static async Task Complete(NewGameSelectionController controller)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token); timeout.CancelAfter(TimeSpan.FromSeconds(45));
        while (controller.Busy) { controller.Poll(); await Task.Delay(10, timeout.Token); }
    }
    private sealed class Clipboard : ISeedClipboard
    {
        internal string Value { get; set; } = "17";
        public bool Copy(string value) { Value = value; return true; }
        public bool Paste(out string value) { value = Value; return true; }
    }
    private sealed class TemporaryMaps : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "forgeline-selection-" + Guid.NewGuid().ToString("N"));
        internal ClientGeneratedMapStore Store => new(Path, Assets);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive:true); }
    }
}
