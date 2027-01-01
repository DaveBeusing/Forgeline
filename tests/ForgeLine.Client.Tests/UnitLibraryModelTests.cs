using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class UnitLibraryModelTests
{
    private static readonly IReadOnlyCollection<UnitDefinition> Units = [.. DirectorateContent.CreateUnitCatalog().Definitions];

    [Fact]
    public void TheMenuLeadsToAListOfEveryUnitAndBack()
    {
        var menu = new MainMenuModel(false);
        Assert.True(menu.TryFocus("units"));
        var shell = new GameFrontendShell();
        shell.Dispatch(GameFrontendAction.LoadingCompleted);
        shell.Dispatch(menu.ActivateFocused());
        Assert.Equal(GameFrontendScreen.Units, shell.Screen);
        shell.Dispatch(GameFrontendAction.Back);
        Assert.Equal(GameFrontendScreen.MainMenu, shell.Screen);
        Assert.Equal(Units.Select(static unit => unit.Id).Order(), new UnitLibraryModel(Units).Entries.Select(static unit => unit.Id).Order());
    }

    [Fact]
    public void KeysAndPointerReachEveryUnit()
    {
        var model = new UnitLibraryModel(Units);
        UnitDefinition first = model.Focused;
        var seen = new HashSet<UnitId>();
        for (int step = 0; step < Units.Count; step++, model.Move(1))
        {
            seen.Add(model.Focused.Id);
            FrontendSurfaceView page = FrontendPresentationAdapter.Units(model, 5);
            Assert.Equal(5, page.DetailLines.Count);
            Assert.Equal(UnitLibraryText.Name(model.Focused), Assert.Single(page.DetailLines, static line => line.IsFocused).Value);
            Assert.Equal(model.Focused.Id, page.Model!.Value.Unit);
        }

        Assert.Equal(Units.Count, seen.Count);
        Assert.Same(first, model.Focused);
        model.Move(-1);
        Assert.Same(model.Entries[^1], model.Focused);

        model = new(Units);
        model.FocusVisible(4, 7);
        Assert.Same(model.Entries[4], model.Focused);
        var groups = new List<UnitGroup>();
        do { model.MoveGroup(1); groups.Add(UnitGroups.Of(model.Focused)); } while (groups[^1] != UnitGroup.Infantry);
        Assert.Equal(groups.Count, groups.Distinct().Count());
        Assert.Equal(model.Entries.Select(UnitGroups.Of).Distinct().Count(), groups.Count);
        model.MoveGroup(-1);
        Assert.Equal(UnitGroups.Of(model.Entries[^1]), UnitGroups.Of(model.Focused));
    }

    [Fact]
    public void ModelAndPanelHaveAPlaceOfTheirOwnInEveryWindow()
    {
        foreach (var (width, height) in new[] { (1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3440, 1440), (3840, 2160) })
        foreach (float scale in new[] { .75f, 1f, 2f })
        {
            FrontendGeometry places = FrontendDesign.ResolveLayout(width, height, scale, order: true).Geometry;
            FrontendRegion model = places.Model, panel = places.Info;
            if (scale <= 1) Assert.True(model.Width >= 140 && panel.Width > 0, $"{width}x{height} at {scale}");
            if (model.Width <= 0) continue;
            Assert.True(model.X >= places.Details.Right && model.Right <= width && model.Bottom <= height);
            if (places.Order) Assert.True(panel.Width <= 0 || model.Right < panel.X);
            else Assert.True(model.X > panel.X && model.Right < panel.Right && model.Bottom < panel.Bottom);
        }
    }
}
