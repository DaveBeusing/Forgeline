using System.Globalization;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation;
using ForgeLine.UI;
using ForgeLine.World;
using Xunit;

namespace ForgeLine.Client.Tests;

/// <summary>Real places in New Game, from the choice to the running match.</summary>
public sealed class PlaceChoiceTests
{
    private static readonly FrontendLayout Layout = FrontendDesign.ResolveLayout(1920, 1080, order: true);

    [Fact]
    public void TheKeyboardChoosesAPlaceItsClimateAndTheMatch()
    {
        var model = Model();
        using NewGameSelectionController controller = Control(model);
        model.FocusRow(model.MapKindRow);
        Press(controller, PlatformKey.Left);
        Assert.Equal(SkirmishMapKind.Places, model.MapKind);
        Assert.Equal(NewGameModel.PlaceRow, model.FocusedRow);
        Press(controller, PlatformKey.Down);
        Press(controller, PlatformKey.Left);
        Assert.Equal(BiomeProfiles.Winter, model.SelectedClimate!.Value.BiomeProfileId);
        Press(controller, PlatformKey.Down);
        Press(controller, PlatformKey.Right);
        Assert.True(model.Configuration.PointGoal > 0);
        ClientSessionRequest request = Assert.NotNull(controller.Handle(new InputState(), Layout, enter: true, escape: false, pointerPressed: false));
        Assert.Equal(RealPlaces.All[0].KeyFor(BiomeProfiles.Winter), request.ScenarioKey);
        Assert.Equal(model.Configuration.PointGoal, request.PointGoal);

        // All three groups follow each other, and each keeps its choice.
        model.SelectMapKind(SkirmishMapKind.Authored);
        foreach (SkirmishMapKind next in new[] { SkirmishMapKind.Generated, SkirmishMapKind.Places, SkirmishMapKind.Authored })
        {
            model.MoveMapKind(1);
            Assert.Equal(next, model.MapKind);
        }
        Assert.Equal(BiomeProfiles.Winter, model.SelectedClimate!.Value.BiomeProfileId);
    }

    [Fact]
    public void EveryRowOfAPlaceTakesThePointer()
    {
        var model = Model();
        model.SelectMapKind(SkirmishMapKind.Places);
        using NewGameSelectionController controller = Control(model);
        model.VisibleCapacity = Layout.Geometry.VisibleDetailRows;
        Click(Layout.Geometry.Increase(NewGameModel.PlaceClimateRow));
        Assert.Equal(BiomeProfiles.Autumn, model.SelectedClimate!.Value.BiomeProfileId);
        Click(Layout.Geometry.Increase(model.SeedRow));
        Assert.Equal(NewGameModel.DefaultSeed + 1, model.Configuration.Seed);
        Click(Layout.Geometry.Increase(model.DaylightRow));
        Assert.NotEqual(MatchDaylight.ClearDay, model.Configuration.Daylight);
        Click(Layout.Geometry.Increase(model.MapKindRow));
        Assert.Equal(SkirmishMapKind.Authored, model.MapKind);

        void Click(FrontendRegion at)
        {
            var input = new InputState();
            input.BeginFrame();
            input.Apply(PlatformInputEvent.MouseButtonChanged(PlatformInputEventKind.MouseButtonDown, PlatformMouseButton.Left, (int)(at.X + at.Width / 2), (int)(at.Y + at.Height / 2)));
            Assert.Null(controller.Handle(input, Layout, false, false, pointerPressed: true));
        }
    }

    [Theory]
    [InlineData("en", "Cologne", "Germany")]
    [InlineData("de", "Köln", "Deutschland")]
    public void ThePageTellsWhatTheFinishedPlaceHas(string language, string name, string country)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var sheets = new ClientMapSheets(null);
            var model = Model();
            model.SelectMapKind(SkirmishMapKind.Places);
            Assert.Null(FrontendPresentationAdapter.NewGame(model, sheets).MapPreview!.Value.Picture);
            Assert.True(SpinWait.SpinUntil(() => sheets.Find(model.SelectedClimate!.Value.Key) is not null, TimeSpan.FromMinutes(3)));
            FrontendSurfaceView view = FrontendPresentationAdapter.NewGame(model, sheets);
            MapPreviewPicture picture = view.MapPreview!.Value.Picture!;
            BattlefieldDefinition map = ScenarioRegistry.Default.Resolve(model.SelectedClimate!.Value.Key).Battlefield;
            Assert.Equal((map.Crossings.Count, map.Resources.Count, map.Metadata.WidthMeters), (picture.Crossings, picture.Deposits, picture.WidthMeters));
            Assert.Equal(map.Starts.Count, picture.Marks.Count(static mark => mark.Label.Length > 0));
            Assert.InRange(picture.CityShare!.Value, .3f, 1);
            Assert.Equal(name, HudText.Menu(view.DetailLines[0].Value));
            Assert.Contains(view.Info!.Lines, line => HudText.Menu(line.Value) == country);
            Assert.Contains(view.Info.Lines, static line => line.Value.Contains("OpenStreetMap", StringComparison.Ordinal) && line.Value.Contains("ODbL", StringComparison.Ordinal));
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    [Fact]
    public void ADamagedPlaceSaysSoAndDoesNotStart()
    {
        var model = new NewGameModel(places: [new("x", "X", "Y", (1, 2), "Z", [(BiomeProfiles.Temperate, "place.x.v1")], false, "gone")]);
        model.SelectMapKind(SkirmishMapKind.Places);
        using NewGameSelectionController controller = Control(model);
        Assert.Null(controller.Handle(new InputState(), Layout, enter: true, escape: false, pointerPressed: false));
        Assert.True(FrontendPresentationAdapter.NewGame(model).IsError);
        // Without places there are only two groups.
        var plain = new NewGameModel();
        plain.MoveMapKind(-1);
        Assert.Equal(SkirmishMapKind.Generated, plain.MapKind);
    }

    [Fact]
    public void APlaceBecomesAMatchWithItsOwnGroundAndSmallCells()
    {
        string key = RealPlaces.All[0].KeyFor(BiomeProfiles.Autumn);
        using ClientLoadedSession session = ClientSessionFactory.CreateOwned(ClientSessionRequest.NewGame(5, key), static _ => { }, TestContext.Current.CancellationToken);
        Assert.Equal(PlaceBuildings.NavigationCellMeters, session.Runtime.Services.Navigation.World.Grid.Settings.CellSizeMeters);
        Assert.NotNull(session.TerrainProfile!.Place);
        Assert.Equal(BiomeProfiles.Autumn, session.Runtime.Battlefield.TerrainVisual.BiomeProfileId);
        Assert.Equal("Cologne", ClientSaveCatalog.PlaceOf(key, false));
    }

    [Fact]
    public void EveryPlaceCanBeLoadedAndDrawn()
    {
        foreach (RealPlace place in RealPlaces.All)
        {
            using ClientLoadedSession session = ClientSessionFactory.CreateOwned(ClientSessionRequest.NewGame(5, place.KeyFor(place.Climates[0])), static _ => { }, TestContext.Current.CancellationToken);
            ChunkDecorationSnapshot ground = AuthoredGroundDetail.Create(session.Runtime.Battlefield, session.Runtime.Terrain, session.TerrainProfile, TestContext.Current.CancellationToken);
            Assert.NotEmpty(ground.Chunks);
            Assert.True(session.TerrainProfile is { Water.Sheet: { } sheet } && sheet.CountSquares(8) > 0, place.Id + " has no water.");
        }
    }

    private static NewGameModel Model() => new(places: ClientApplication.InspectPlaces());
    private static NewGameSelectionController Control(NewGameModel model) => new(model, new ClientGeneratedMapStore(Path.GetTempPath(), new string('a', 64)), new NoClipboard());

    private static void Press(NewGameSelectionController controller, PlatformKey key)
    {
        var input = new InputState();
        input.BeginFrame();
        input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, key));
        Assert.Null(controller.Handle(input, Layout, false, false, false));
    }

    private sealed class NoClipboard : ISeedClipboard
    {
        public bool Copy(string value) => false;
        public bool Paste(out string value) { value = string.Empty; return false; }
    }
}
