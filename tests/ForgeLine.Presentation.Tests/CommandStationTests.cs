using System.Globalization;
using System.Text.RegularExpressions;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Simulation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed partial class CommandStationTests
{
    private const PlayerAlertState Two = PlayerAlertState.SupplyCritical | PlayerAlertState.LowPower;

    [Fact]
    public void TheNormalViewCoversAtMostTwentyTwoPercentAndLeavesTheMiddleFree()
    {
        var layout = GameplayHudLayout.Create(1920, 1080, 96) with { ShowsCrew = true };
        var alerts = ActionableAlertLayout.Resolve(Experience(1, (PlayerAlertState)31), layout).PaintedBounds;
        HudRect[] parts = [layout.TopStatusBar, layout.PageKeyColumn, alerts, layout.Minimap,
            layout.SecondaryView with { Width = 440 }, layout.GameSpeedBounds, layout.CrewBounds];
        float covered = parts.Sum(static part => part.Width * part.Height) / (1920 * 1080);
        Assert.InRange(covered, .05f, .22f);
        var middle = new HudRect(1920 * .25f, 1080 * .25f, 1920 * .5f, 1080 * .5f);
        Assert.All(parts, part => Assert.False(part.Intersects(middle)));
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(3440, 1440)]
    [InlineData(3840, 2160)]
    public void EveryPartHasItsOwnPlaceFromSmallToLargeScreens(int width, int height)
    {
        foreach (float scale in new[] { .75f, 1, 1.5f, 2 })
        {
            var layout = GameplayHudLayout.Create(width, height, 96, scale);
            Assert.True(layout.TopStatusBar.Height <= layout.SafeArea.Height * .151f);
            HudRect[] parts = [layout.TopStatusBar, layout.PageKeyColumn, OperationsLayout.Panel(layout), layout.AlertStack,
                layout.Minimap, layout.GameSpeedBounds];
            for (int i = 0; i < parts.Length; i++)
            {
                Assert.False(parts[i].IsEmpty, $"{width}x{height} {scale}: part {i}");
                Assert.True(parts[i].X >= layout.SafeArea.X - .01f && parts[i].Y >= layout.SafeArea.Y - .01f);
                Assert.True(parts[i].Right <= layout.SafeArea.Right + .01f && parts[i].Bottom <= layout.SafeArea.Bottom + .01f);
                for (int j = 0; j < i; j++) Assert.False(parts[i].Intersects(parts[j]), $"{width}x{height} {scale}: {j} and {i}");
            }
            Assert.False(layout.PageKeyColumn.Intersects(layout.SecondaryView));
            for (int i = 0; i < GameplayHudLayout.PageKeys; i++)
            {
                var key = layout.PageKey(i);
                Assert.True(key.Height >= 20);
                Assert.Equal(i, OperationsPages.KeyAt(new(key.X + key.Width / 2, key.Y + key.Height / 2), layout));
            }
        }
    }

    [Fact]
    public void ThePageKeysOpenChangeAndCloseTheirPages()
    {
        var input = new InputState(); var controller = new OperationsController(); var interaction = new PresentationInteractionState();
        var layout = GameplayHudLayout.Create(1920, 1080, 96); var snapshot = Snapshot(Experience(4));
        controller.Update(input, snapshot, layout, interaction);
        foreach (var page in Enum.GetValues<OperationsPage>())
        {
            Click(input, layout.PageKey((int)page));
            Assert.True(controller.Update(input, snapshot, layout, interaction).Captured);
            Assert.True(controller.View.Open);
            Assert.Equal(page, OperationsPages.Of(controller.View));
            input.BeginFrame(); controller.Update(input, snapshot, layout, interaction);
        }
        Click(input, layout.PageKey((int)OperationsPage.Reports));
        controller.Update(input, snapshot, layout, interaction);
        Assert.False(controller.View.Open);
    }

    [Fact]
    public void TheReducedViewKeepsWarningsAndTheHiddenViewKeepsNothing()
    {
        var full = GameplayHudLayout.Create(1920, 1080, 96);
        var reduced = full.For(HudViewMode.Reduced); var hidden = full.For(HudViewMode.Hidden);
        var warning = Experience(1, PlayerAlertState.SupplyCritical);
        Assert.Equal(full, full.For(HudViewMode.Full));
        Assert.Equal(1, ActionableAlertLayout.Resolve(warning, reduced).Count);
        Assert.Equal(0, ActionableAlertLayout.Resolve(warning, hidden).Count);
        Assert.False(reduced.PausedBannerBounds.IsEmpty);
        Assert.True(hidden.PausedBannerBounds.IsEmpty);
        foreach (var layout in new[] { reduced, hidden })
        {
            Assert.True(layout.TopStatusBar.IsEmpty); Assert.True(layout.Minimap.IsEmpty); Assert.True(layout.PageKeyColumn.IsEmpty);
            Assert.True(layout.GameSpeedBounds.IsEmpty); Assert.True(layout.OnboardingBounds.IsEmpty);
            Assert.Equal(-1, layout.GameSpeedStepAt(new(full.GameSpeedStepBounds(0).X + 1, full.GameSpeedStepBounds(0).Y + 1)));
        }
    }

    [Fact]
    public void OneKeyChangesTheViewAndTheSameKeyBringsEverythingBack()
    {
        var layer = new RtsInformationLayerController();
        layer.ToggleView(HudViewMode.Hidden);
        Assert.Equal(HudViewMode.Hidden, layer.View); Assert.False(layer.MinimapEnabled);
        layer.ToggleView(HudViewMode.Reduced); Assert.Equal(HudViewMode.Reduced, layer.View);
        layer.ToggleView(HudViewMode.Reduced); Assert.Equal(HudViewMode.Full, layer.View); Assert.True(layer.MinimapEnabled);
        layer.ToggleMinimap(); layer.ToggleView(HudViewMode.Hidden); layer.ShowAll();
        Assert.False(layer.MinimapEnabled);
        var keys = GameplayBindingRegistry.Default;
        Assert.Equal(PlatformKey.N, keys.Key(GameplayAction.AcknowledgeAlerts));
        Assert.Equal(PlatformKey.Z, keys.Key(GameplayAction.ReducedInterface));
        Assert.Equal(PlatformKey.V, keys.Key(GameplayAction.HideInterface));
        // A saved binding that already uses the key keeps it.
        var saved = new GameplayBindingRegistry(new GameplayBindings().With(GameplayAction.Attack, PlatformKey.Z));
        Assert.Equal(PlatformKey.Z, saved.Key(GameplayAction.Attack));
        Assert.Equal(PlatformKey.Unknown, saved.Key(GameplayAction.ReducedInterface));
    }

    [Fact]
    public void TheMostImportantWarningIsAlwaysOnTopAndTheirNumberIsLimited()
    {
        var layout = GameplayHudLayout.Create(1920, 1080, 96);
        PlayerAlertState[] all = Enumerable.Range(0, AlertLifecycleTracker.Categories).Select(AlertLifecycleTracker.Kind).ToArray();
        var everything = all.Aggregate(PlayerAlertState.None, static (sum, kind) => sum | kind);
        for (int mask = 1; mask < 1 << all.Length; mask++)
        {
            var kinds = PlayerAlertState.None;
            for (int i = 0; i < all.Length; i++) if ((mask >> i & 1) != 0) kinds |= all[i];
            var experience = Experience(1, kinds);
            int count = ResourcePowerHudModel.ResolveNotificationCount(experience);
            var levels = Enumerable.Range(0, count).Select(i => NotificationText.Severity(experience, ActionableAlertLayout.Ordered(experience, i))).ToArray();
            Assert.Equal(levels.Max(), levels[0]);
        }
        var stack = ActionableAlertLayout.Resolve(Experience(1, everything), layout);
        Assert.Equal(ActionableAlertLayout.MaximumCards + 1, stack.Count);
        Assert.Equal(all.Length - ActionableAlertLayout.MaximumCards, stack.Overflow.Item.Hidden);
        Assert.Equal(PlayerAlertState.CommandCoreDestroyed, stack.First.Item.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcknowledgedWarningsStayQuietForAMinuteAndThenAskAgain(bool byKey)
    {
        var tracker = new AlertLifecycleTracker(); var controller = new ActionableAlertController(); var input = new InputState();
        var layout = GameplayHudLayout.Create(1920, 1080, 96);
        PresentationSnapshot At(ulong tick, PlayerAlertState alerts = Two) =>
            Snapshot(Experience(tick, alerts), tracker.Capture(new(1), Experience(tick, alerts), []));
        var snapshot = At(20);
        controller.Update(input, snapshot, layout);
        Assert.Equal(Two, controller.Expansion.Unacknowledged);
        input.BeginFrame();
        if (byKey) input.Apply(PlatformInputEvent.KeyChanged(PlatformInputEventKind.KeyDown, PlatformKey.N));
        else Click(input, ActionableAlertLayout.Resolve(snapshot, layout).Acknowledge);
        var result = controller.Update(input, snapshot, layout);
        Assert.Equal(PlayerAlertState.None, controller.Expansion.Unacknowledged);
        Assert.False(result.OpenOperations); Assert.False(result.Target.IsValid);
        input.BeginFrame();
        ulong repeat = (ulong)(ActionableAlertController.RepeatAfter / TimeSpan.FromSeconds(.05));
        controller.Update(input, At(20 + repeat - 1), layout);
        Assert.Equal(PlayerAlertState.None, controller.Expansion.Unacknowledged);
        // A new warning asks at once, the old one after its time.
        controller.Update(input, At(20 + repeat - 1, Two | PlayerAlertState.ProductionBlocked), layout);
        Assert.Equal(PlayerAlertState.ProductionBlocked, controller.Expansion.Unacknowledged);
        controller.Update(input, At(20 + repeat, Two | PlayerAlertState.ProductionBlocked), layout);
        Assert.Equal(Two | PlayerAlertState.ProductionBlocked, controller.Expansion.Unacknowledged);
    }

    [Fact]
    public void WarningsFlashThreeTimesPerSecond()
    {
        int changes = 0;
        bool lit = ResourcePowerHudRenderer.FlashLit(TimeSpan.Zero);
        for (int i = 1; i <= 1000; i++)
        {
            bool now = ResourcePowerHudRenderer.FlashLit(TimeSpan.FromMilliseconds(i));
            if (now != lit) changes++;
            lit = now;
        }
        Assert.InRange(changes, 6, 7);
    }

    [Fact]
    public void ResourceTrendsShowDirectionAndWarnBeforeAResourceRunsOut()
    {
        var trend = new ResourceTrend();
        void At(int second, double steel, ulong session = 1) => trend.Update(new(session), new((ulong)second * 20), TimeSpan.FromSeconds(.05),
            default(PlayerResourceSummary) with { Steel = steel, Fuel = 100 });
        int steel = Enumerable.Range(0, 7).Single(static i => ResourcePowerHudModel.GetResourceLabel(i).Equals("Steel", StringComparison.OrdinalIgnoreCase));
        int fuel = Enumerable.Range(0, 7).Single(static i => ResourcePowerHudModel.GetResourceLabel(i).Equals("Fuel", StringComparison.OrdinalIgnoreCase));
        At(0, 100); Assert.Equal(TrendDirection.Steady, trend.Direction(steel));
        for (int i = 1; i <= 20; i++) At(i, 100 + i);
        Assert.Equal(TrendDirection.Rising, trend.Direction(steel)); Assert.Equal(1, trend.Rate(steel), 6);
        Assert.Equal(TrendDirection.Steady, trend.Direction(fuel));
        for (int i = 21; i <= 40; i++) At(i, 120 - 2 * (i - 20));
        Assert.Equal(TrendDirection.Falling, trend.Direction(steel));
        Assert.True(trend.IsShort(steel, 80)); Assert.False(trend.IsShort(steel, 200)); Assert.False(trend.IsShort(fuel, 100));
        At(41, 5, session: 2); Assert.Equal(TrendDirection.Steady, trend.Direction(steel));
        Assert.True(trend.IsShort(steel, 0));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void NoInternalTermRemainsInTheWords(string culture)
    {
        InCulture(culture, static () =>
        {
            Assert.All(HudText.Labels.ToArray(), static label =>
                Assert.False(Internal().IsMatch(HudText.Get(label)), $"{label}: {HudText.Get(label)}"));
            var texts = Enum.GetValues<OperationsDiagnosisReason>().Where(static reason => reason != OperationsDiagnosisReason.None).Select(OperationsDiagnosisSnapshot.Label)
                .Concat(Enumerable.Range(0, AlertLifecycleTracker.Categories).Select(AlertLifecycleTracker.Kind).Select(AlertLifecycleTracker.Label))
                .Concat(Enum.GetValues<StrategicOverlayMode>().SelectMany(static mode => new[] { RtsStrategicOverlayHudModel.Label(mode) }))
                .Concat(Enumerable.Range(0, 7).Select(ResourcePowerHudModel.GetResourceLabel));
            // Every label of the read models has words, and none of them shouts.
            Assert.All(texts, static text => Assert.Contains(HudText.Say(text), static letter => char.IsLower(letter)));
        });
    }

    [Fact]
    public void GermanHasItsOwnWordsForEveryLabel()
    {
        string[] english = [], german = [];
        InCulture("en-US", () => english = HudText.Labels.Order(StringComparer.Ordinal).ToArray());
        InCulture("de-DE", () => german = HudText.Labels.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(english, german);
        var words = new Dictionary<string, string>();
        InCulture("en-US", () => { foreach (string label in english) words[label] = HudText.Get(label); });
        int same = 0;
        InCulture("de-DE", () => same = english.Count(label => HudText.Get(label) == words[label]));
        Assert.True(same < english.Length * .1, $"{same} of {english.Length} are the same in both languages.");
    }

    [Fact]
    public void EveryUnitAndBuildingHasANameInHudText()
    {
        var labels = HudText.Labels.ToHashSet();
        Assert.All(DirectorateContent.CreateUnitCatalog().Definitions.Select(unit => unit.DisplayName)
            .Concat(InitialBuildingDefinitions.CreateCatalog().Definitions.Select(building => building.DisplayName)), name => Assert.Contains(name, labels));
    }

    [Theory]
    [InlineData("en-US", "PRODUCTION BLOCKED / NO INPUT")]
    [InlineData("de-DE", "PRODUCTION BLOCKED / NO INPUT")]
    [InlineData("de-DE", "3 UNITS / NO POWER")]
    public void LabelsBecomeSentencesWithoutTheirSeparator(string culture, string label) => InCulture(culture, () =>
    {
        string words = HudText.Say(label);
        Assert.DoesNotContain(" / ", words); Assert.NotEqual(label, words);
        Span<char> buffer = stackalloc char[128];
        Assert.Equal(words, HudText.Say(label, buffer).ToString());
        Assert.Equal("Own name", HudText.Say("Own name"));
    });

    [GeneratedRegex(@"authoritative|snapshot|\bticks?\b|captured|bounded|revision|submitted|\bN/A\b|not observed|\bdraft\b|\bentity\b|simulation|\bcommand pending\b|fixture|_", RegexOptions.IgnoreCase)]
    private static partial Regex Internal();

    private static void InCulture(string name, Action body)
    {
        var previous = CultureInfo.CurrentUICulture;
        try { CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name); body(); }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    private static PlayerExperienceSnapshot Experience(ulong tick, PlayerAlertState alerts = PlayerAlertState.None) =>
        default(PlayerExperienceSnapshot) with { Tick = new(tick), Player = new(1), Alerts = alerts, MatchStatus = PlayerMatchStatus.Active };

    private static PresentationSnapshot Snapshot(PlayerExperienceSnapshot experience, ActionableAlertSnapshot? alerts = null) =>
        new(experience.Tick, TimeSpan.FromSeconds(.05), 0, [], sessionId: new(1), playerExperience: experience, alerts: alerts);

    private static void Click(InputState input, HudRect rect)
    {
        input.BeginFrame();
        foreach (var kind in new[] { PlatformInputEventKind.MouseButtonDown, PlatformInputEventKind.MouseButtonUp })
            input.Apply(PlatformInputEvent.MouseButtonChanged(kind, PlatformMouseButton.Left, (int)(rect.X + rect.Width / 2), (int)(rect.Y + rect.Height / 2)));
    }
}
