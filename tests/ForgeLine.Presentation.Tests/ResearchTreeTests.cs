using System.Globalization;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Ecs;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ResearchTreeTests
{
    private const int Width = 1600, Height = 900;
    private static readonly PlayerId Blue = new(1);

    [Theory]
    [InlineData(1280, 720, 1, "en")]
    [InlineData(1280, 720, 1, "de")]
    [InlineData(1920, 1080, 1, "en")]
    [InlineData(1920, 1080, 1, "de")]
    [InlineData(1920, 1080, 2, "en")]
    [InlineData(1920, 1080, 2, "de")]
    [InlineData(3840, 2160, 2, "de")]
    public void EveryProjectFitsWithItsPathEffectAndNextNeeds(int width, int height, float interfaceSize, string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            foreach ((double stock, int[] finished) in ((double, int[])[])[(0, []), (100_000, [1, 2]), (100_000, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14])])
            {
                IReadOnlyList<PlayerTechnologyActionReadModel> projects = Projects(stock, finished);
                GameplayHudLayout layout = GameplayHudLayout.Create(width, height, 96, interfaceSize);
                ResearchTreeLayout places = ResearchTreeLayout.Create(layout, projects);
                Assert.Equal(projects.Count, places.Rows.Length);
                HudRect[] all = [places.Title, .. places.Rows, .. places.Headings.Select(static heading => heading.Bounds), .. places.Lines];
                Assert.All(all, item => Assert.True(!item.IsEmpty && item.X >= places.Panel.X && item.Right <= places.Panel.Right + .1f && item.Y >= places.Panel.Y && item.Bottom <= places.Panel.Bottom + .1f, $"{item} in {places.Panel}"));
                for (int one = 0; one < all.Length; one++)
                    for (int two = one + 1; two < all.Length; two++) Assert.False(Overlap(all[one], all[two]), $"{one} and {two}");
                Assert.False(Overlap(places.Panel, layout.Minimap) || Overlap(places.Panel, layout.TopStatusBar) || Overlap(places.Panel, layout.CrewBounds));

                float size = places.TextSize, scale = places.Scale;
                Assert.All(places.Headings, heading => Fits(ResearchTreeText.Path(heading.Path), heading.Bounds, true));
                for (int index = 0; index < projects.Count; index++)
                {
                    PlayerTechnologyActionReadModel project = projects[index];
                    // Every name and effect has words of its own in both languages.
                    Assert.Contains(project.DisplayName, HudText.Labels);
                    Fits(HudText.Get(project.DisplayName), places.Name(index), true);
                    Fits(ResearchTreeText.State(project), UnitMenuLayout.Cell(places.Rows[index], UnitMenuLayout.ValuesAt, UnitMenuLayout.TimeAt));
                    for (int item = 0; item < project.Costs.Count; item++) Fits(UnitMenuText.Amount(project.Costs[item]), UnitMenuLayout.Cost(places.Rows[index], item, out _));
                    Fits(ResearchTreeText.Time(project), UnitMenuLayout.Cell(places.Rows[index], UnitMenuLayout.TimeAt, 1));
                    string[] details = ResearchTreeText.Details(projects, index, "X", "Tab", places.Lines[0].Width - 6 * scale, size);
                    Assert.Equal(places.Lines.Length, details.Length);
                    Assert.False(string.IsNullOrEmpty(details[2]));
                    for (int line = 0; line < details.Length; line++) Fits(details[line], places.Lines[line], line == 0);
                }

                void Fits(string text, HudRect place, bool bold = false)
                {
                    float room = place.Width - 6 * scale, used = OperationsHudSurface.FitText(text, room, size, bold);
                    Assert.True(UiFontMetrics.Default.Measure(text, used, bold) <= room, $"'{text}' at {used:0.0} of {size:0.0} in {room:0}");
                }
            }
        }
        finally { CultureInfo.CurrentUICulture = before; }

        static bool Overlap(in HudRect a, in HudRect b) => a.X < b.Right - .1f && b.X < a.Right - .1f && a.Y < b.Bottom - .1f && b.Y < a.Bottom - .1f;
    }

    [Fact]
    public void EveryProjectStandsBelowTheOneThatItNeeds()
    {
        IReadOnlyList<PlayerTechnologyActionReadModel> projects = Projects(0);
        ResearchTreeLayout places = ResearchTreeLayout.Create(GameplayHudLayout.Create(Width, Height, 96), projects);
        Assert.Equal(DirectorateTechnologyDefinitions.CreateCatalog().Count, projects.Count);
        Assert.Equal(places.Headings.Select(static heading => heading.Path).Order(), places.Headings.Select(static heading => heading.Path));
        for (int index = 0; index < projects.Count; index++)
        {
            foreach (PlayerTechnologyPrerequisiteReadModel needed in projects[index].Prerequisites) Assert.Contains(projects.Take(index), item => item.TechnologyId == needed.TechnologyId);
            if (places.Parents[index] < 0) continue;
            Assert.Contains(projects[index].Prerequisites, item => item.TechnologyId == projects[places.Parents[index]].TechnologyId);
            Assert.Equal(TechnologyIds.PathOf(projects[index].TechnologyId), TechnologyIds.PathOf(projects[places.Parents[index]].TechnologyId));
            (HudRect down, HudRect across) = places.Branch(index);
            Assert.True(down.Height > 0 && across.Width > 0);
        }
    }

    [Fact]
    public void ANumberKeyOrAClickStartsAProjectAndTheReasonIsNamedOtherwise()
    {
        var view = new View(Projects(100_000, 1));
        int deep = view.Find(TechnologyIds.DeepExtraction), last = view.Find(TechnologyIds.VeteranCadre);
        Assert.InRange(deep, 0, 9);
        PlayerActionRequest request = view.Press(PlatformKey.D1 + deep);
        Assert.Equal((PlayerActionRequestKind.StartTechnologyResearch, TechnologyIds.DeepExtraction), (request.Kind, request.TechnologyId));
        Assert.False(view.Input.WasKeyPressed(PlatformKey.D1 + deep));

        ResearchTreeLayout places = ResearchTreeLayout.Create(GameplayHudLayout.Create(Width, Height, 96), view.Projects);
        request = view.Click(places.Rows[view.Find(TechnologyIds.LogisticsCoordination)]);
        Assert.Equal((PlayerActionRequestKind.StartTechnologyResearch, TechnologyIds.LogisticsCoordination), (request.Kind, request.TechnologyId));
        Assert.True(view.Controller.PointerCaptured);
        Assert.Equal(PlayerActionRequestKind.None, view.Click(places.Rows[last]).Kind);
        Assert.Contains("Heavy Armour", view.Controller.Feedback, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKeyForTheNextEntryReachesEveryProject()
    {
        var view = new View(Projects(100_000, 1));
        for (int index = 1; index <= view.Projects.Count; index++)
        {
            view.Press(GameplayBindingRegistry.Default.Key(GameplayAction.NextItem));
            Assert.Equal(index % view.Projects.Count, view.Controller.SelectedIndex);
        }
    }

    private static IReadOnlyList<PlayerTechnologyActionReadModel> Projects(double stock, params int[] finished)
    {
        using MatchRuntime match = WorldHoverExtractionTests.CreateScenario();
        EntityRegistry entities = match.Simulation.Entities;
        EntityId core = match.GetBase(Blue).CommandCore;
        InventoryId store = entities.GetComponent<InventoryStorage>(core).InventoryId;
        foreach (ResourceDefinition resource in match.Services.Resources.Definitions)
        {
            match.Inventories.Remove(store, resource.Id, match.Inventories.GetAvailableQuantity(store, resource.Id));
            if (stock > 0) match.Inventories.Add(store, resource.Id, 500);
        }

        if (!entities.HasComponent<PowerGenerator>(core)) entities.AddComponent(core, new PowerGenerator(10_000));
        else entities.SetComponent(core, new PowerGenerator(10_000));
        foreach (int technology in finished) entities.AddComponent(entities.CreateEntity(), new CompletedTechnology(Blue, new TechnologyId((ushort)technology), SimulationTick.Zero));
        var interaction = new PresentationInteractionState();
        interaction.SetSelection([core]);
        PresentationSnapshotBuffer buffer = WorldHoverExtractionTests.Observe(match, interaction);
        match.Simulation.AdvanceOneTick();
        Assert.True(buffer.TryReadLatest(out PresentationSnapshot snapshot));
        return snapshot.PlayerActions!.Technology;
    }

    private sealed class View
    {
        private readonly PresentationSnapshot _snapshot;

        internal View(IReadOnlyList<PlayerTechnologyActionReadModel> projects)
        {
            Projects = projects;
            _snapshot = PlayerActionPanelTests.CreateSnapshot(technology: projects);
            Controller.Update(Input, _snapshot, Width, Height);
            Press(GameplayBindingRegistry.Default.Key(GameplayAction.Technology));
        }

        internal IReadOnlyList<PlayerTechnologyActionReadModel> Projects { get; }
        internal InputState Input { get; } = new();
        internal PlayerActionPanelController Controller { get; } = new();

        internal int Find(TechnologyId id) => Projects.ToList().FindIndex(item => item.TechnologyId == id);
        internal PlayerActionRequest Press(PlatformKey key, params PlatformKey[] held)
        {
            foreach (PlatformKey other in held) PlayerActionPanelTests.Press(Input, other);
            PlayerActionPanelTests.Press(Input, key);
            PlayerActionRequest request = Update();
            PlayerActionPanelTests.Release(Input, key);
            Update();
            foreach (PlatformKey other in held) PlayerActionPanelTests.Release(Input, other);
            Update();
            return request;
        }

        internal PlayerActionRequest Click(HudRect place)
        {
            GlobalProductionTests.Edge(Input, PlatformInputEventKind.MouseButtonDown, place);
            Update();
            GlobalProductionTests.Edge(Input, PlatformInputEventKind.MouseButtonUp, place);
            return Update();
        }

        private PlayerActionRequest Update()
        {
            Controller.Update(Input, _snapshot, Width, Height);
            return Controller.TryTakeRequest(out PlayerActionRequest request) ? request : default;
        }
    }
}
