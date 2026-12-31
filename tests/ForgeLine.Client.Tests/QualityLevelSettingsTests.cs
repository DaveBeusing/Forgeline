using System.Globalization;
using ForgeLine.Graphics;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class QualityLevelSettingsTests
{
    [Fact]
    public void OlderSettingsKeepTheirLookAndEverythingElse()
    {
        WithStore(store =>
        {
            RenderQualitySettings Convert(string quality, int version = 4) => Load(store, version, quality).Settings.RenderQuality;

            var low = Convert("""{"quality":"Low"}""").Resolve(true, false, 1920, 1080, 3);
            Assert.Equal((1f, AntialiasingMode.Disabled), (low.ResolutionScale, low.PostProcessing.Antialiasing));
            var ultra = Convert("""{"quality":"Ultra","glow":0.25}""").Resolve(true, false, 1920, 1080, 3);
            Assert.Equal((2048, AmbientOcclusionQuality.High, AntialiasingMode.High, .25f),
                (ultra.Shadows.Resolution, ultra.AmbientOcclusion.Quality, ultra.PostProcessing.Antialiasing, ultra.PostProcessing.Glow));
            Assert.Equal(GroundCoverDensity.High, Convert("""{"quality":"Ultra"}""").GroundCover);
            foreach (string same in (string[])["Medium", "High"]) Assert.Equal(new() { Quality = Enum.Parse<RenderQuality>(same) }, Convert($$"""{"quality":"{{same}}"}"""));
            // What the player had chosen stays, also together with a held frame rate.
            RenderQualitySettings chosen = Convert("""{"quality":"Low","resolutionScale":0.75,"shadows":"High"}""");
            Assert.Equal((.75f, DirectionalShadowQuality.High), (chosen.ResolutionScale, chosen.Shadows));
            Convert("""{"quality":"Ultra","heldFrameRate":60}""").Resolve(true, false, 1920, 1080, 3);

            ClientSettingsLoadResult loaded = Load(store, 4, """{"quality":"Low"}""");
            Assert.Equal((1920, 1.7f, false), (loaded.Settings.WindowWidth, loaded.Settings.CameraPanSpeedMultiplier, loaded.Settings.FollowsAdvice));
            // Converted once: a level chosen afterwards means what it says.
            store.Save(loaded.Settings with { RenderQuality = new() { Quality = RenderQuality.Low } });
            Assert.Null(store.Load().Settings.RenderQuality.ResolutionScale);
        });
    }

    [Fact]
    public void TheFirstStartTakesTheAdviceAndLaterStartsOnlyShowIt()
    {
        WithStore(store =>
        {
            Assert.True(store.Load().Settings.FollowsAdvice);
            var adapter = new ClientSettingsFrontendAdapter(store);
            var machine = new MachineMeasurement("Card", 11.3f, 8UL << 30);
            GraphicsAdvice advice = GraphicsAdvice.For(machine, 1920, 1080, 144);
            for (int start = 0; start < 10; start++)
            {
                ClientUserSettings saved = adapter.Remember(machine, GraphicsAdvice.For(store.Load().Settings.Machine ?? machine, 1920, 1080, 144));
                Assert.Equal((advice.Quality, advice.FrameLimit, false), (saved.RenderQuality.Quality, saved.FramePresentation.FrameLimit, saved.FollowsAdvice));
                Assert.Equal(machine, store.Load().Settings.Machine);
            }
            store.Save(store.Load().Settings with { RenderQuality = new() { Quality = RenderQuality.Low } });
            Assert.Equal(RenderQuality.Low, adapter.Remember(machine, advice).RenderQuality.Quality);
        });
        WithStore(store =>
        {
            // Without a speed there is no advice, and the first start keeps the defaults.
            ClientUserSettings saved = new ClientSettingsFrontendAdapter(store).Remember(new("Card", 0, 0), null);
            Assert.Equal(new ClientUserSettings().RenderQuality, saved.RenderQuality);
        });
    }

    [Fact]
    public void ThePlayerCanTakeTheAdviceInTheMenu()
    {
        var model = new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new()));
        model.SetRenderQuality(FrontendRenderQuality.Ultra);
        var interaction = new SettingsInteractionModel { Advice = new(RenderQuality.Medium, .75f, 60) };
        interaction.Focus(FrontendSettingsField.Advice);
        interaction.Adjust(model, 1);
        Assert.Equal((RenderQuality.Medium, .75f, 60), (model.GraphicsSettings.Quality, model.GraphicsSettings.ResolutionScale, model.Settings.FramePresentation.FrameLimit));
        interaction.Advice = null;
        model.SetRenderQuality(FrontendRenderQuality.High);
        interaction.Adjust(model, 1);
        Assert.Equal(RenderQuality.High, model.GraphicsSettings.Quality);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryGraphicsSettingShowsWhatItCosts(string language)
    {
        CultureInfo before = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            var ultra = new RenderQualitySettings { Quality = RenderQuality.Ultra };
            foreach (FrontendSettingsField field in Enum.GetValues<FrontendSettingsField>())
            {
                string text = GraphicsSettingEffect.Describe(field, ultra, 1920, 1080);
                Assert.Equal(GraphicsSettingEffect.Speed(field) is null, text.Length == 0);
                Assert.DoesNotContain("{", text, StringComparison.Ordinal);
                Assert.InRange(text.Length, 0, 90);
            }
            // Four pictures of 3072 x 3072, and what needs them: the light in the air and the marks that a battle leaves on the ground.
            Assert.InRange(GraphicsSettingEffect.Megabytes(FrontendSettingsField.Shadows, ultra, 1920, 1080), 4 * 3072 * 3072 * 4 / 1024 / 1024, 260);
            Assert.Contains(" MB", GraphicsSettingEffect.Describe(FrontendSettingsField.Shadows, ultra, 1920, 1080), StringComparison.Ordinal);
            Assert.Contains("190", GraphicsSettingEffect.Describe(FrontendSettingsField.RenderQuality, ultra, 1920, 1080), StringComparison.Ordinal);
            Assert.True(GraphicsSettingEffect.Megabytes(FrontendSettingsField.Shadows, ultra, 1920, 1080) >
                GraphicsSettingEffect.Megabytes(FrontendSettingsField.Shadows, new(), 1920, 1080));

            var model = new SettingsModel(ClientSettingsFrontendAdapter.ToSnapshot(new()));
            var interaction = new SettingsInteractionModel();
            interaction.Focus(FrontendSettingsField.Shadows);
            Assert.NotEmpty(FrontendPresentationAdapter.Settings(model, interaction).Note);
        }
        finally { CultureInfo.CurrentUICulture = before; }
    }

    private static ClientSettingsLoadResult Load(ClientSettingsStore store, int version, string quality)
    {
        store.Save(new());
        File.WriteAllText(store.SettingsPath,
            $$"""{"schemaVersion":{{version}},"windowWidth":1920,"windowHeight":1080,"cameraPanSpeedMultiplier":1.7,"renderQuality":{{quality}}}""");
        ClientSettingsLoadResult loaded = store.Load();
        Assert.False(loaded.RecoveredInvalidSettings);
        Assert.Equal(ClientUserSettings.CurrentSchemaVersion, loaded.Settings.SchemaVersion);
        return loaded;
    }

    private static void WithStore(Action<ClientSettingsStore> test)
    {
        string root = Path.Combine(Path.GetTempPath(), "forgeline-levels-" + Guid.NewGuid().ToString("N"));
        try { test(new(root)); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
