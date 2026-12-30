using System.Globalization;
using ForgeLine.Client;
using ForgeLine.Graphics;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class HdrSettingsTests : IDisposable
{
    private readonly GraphicsDisplay _before = ShownDisplay.Current;
    private readonly CultureInfo _culture = CultureInfo.CurrentUICulture;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "forgeline-hdr-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        ShownDisplay.Publish(_before);
        CultureInfo.CurrentUICulture = _culture;
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void EveryChoiceIsSavedAndReachesTheDevice()
    {
        var store = new ClientSettingsStore(_root);
        var adapter = new ClientSettingsFrontendAdapter(store);
        var model = adapter.Load();
        Assert.Equal(new GraphicsHdrSettings(false), model.Settings.FramePresentation.Graphics.Hdr);
        var editor = new SettingsInteractionModel();
        // Brightness means nothing without the wide range.
        editor.Focus(FrontendSettingsField.HdrPeak); editor.Adjust(model, 1);
        Assert.Equal(0, model.Settings.FramePresentation.HdrPeak);
        editor.Focus(FrontendSettingsField.HdrOutput); editor.Adjust(model, 1);
        editor.Focus(FrontendSettingsField.HdrPeak);
        foreach (int peak in FramePresentationSettings.HdrPeaks.Skip(1).Append(4000))
        {
            editor.Adjust(model, 1);
            Assert.Equal(peak, model.Settings.FramePresentation.HdrPeak);
            model.Settings.FramePresentation.Hdr.Validate();
        }
        editor.Adjust(model, -1);
        editor.Focus(FrontendSettingsField.HdrInterface);
        foreach (int white in FramePresentationSettings.HdrInterfaces.Where(value => value > 203).Append(400))
        {
            editor.Adjust(model, 1);
            Assert.Equal(white, model.Settings.FramePresentation.HdrInterface);
        }
        foreach (int white in FramePresentationSettings.HdrInterfaces.Reverse().Skip(1).Append(80))
        {
            editor.Adjust(model, -1);
            Assert.Equal(white, model.Settings.FramePresentation.HdrInterface);
            model.Settings.FramePresentation.Hdr.Validate();
        }
        adapter.Apply(model);
        var loaded = new ClientSettingsStore(_root).Load().Settings.FramePresentation;
        Assert.Equal(new() { HdrOutput = true, HdrPeak = 3000, HdrInterface = 80 }, loaded);
        Assert.Equal(new(true, 3000, 80), loaded.Graphics.Hdr);
    }

    [Theory]
    [InlineData("en-US", GraphicsHdrState.OffInWindows, "HdrOffInWindowsHelp")]
    [InlineData("de-DE", GraphicsHdrState.OffInWindows, "HdrOffInWindowsHelp")]
    [InlineData("en-US", GraphicsHdrState.NotSupported, "HdrNotSupportedHelp")]
    [InlineData("de-DE", GraphicsHdrState.NotSupported, "HdrNotSupportedHelp")]
    public void WithoutASuitableDisplayTheSettingIsNotOfferedAndSaysWhy(string culture, GraphicsHdrState state, string reason)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        ShownDisplay.Publish(new(state, false, 0, 0));
        Assert.False(ShownDisplay.OffersHdr);
        var model = Model(new() { HdrOutput = true, HdrPeak = 600 });
        var editor = new SettingsInteractionModel { HdrOffered = ShownDisplay.OffersHdr };
        foreach (var field in new[] { FrontendSettingsField.HdrOutput, FrontendSettingsField.HdrPeak, FrontendSettingsField.HdrInterface })
        {
            editor.Focus(field);
            var view = FrontendPresentationAdapter.Settings(model, editor);
            var row = Assert.Single(view.DetailLines, line => line.IsFocused);
            Assert.False(row.CanDecrease || row.CanIncrease || row.IsOn);
            Assert.Equal(GraphicsSettingsText.Get(reason), view.Footer);
            Assert.NotEqual(reason, view.Footer);
            Assert.Null(view.HdrPreview); Assert.False(view.HdrCalibration);
            editor.Adjust(model, 1);
        }
        // The choice comes back together with the display.
        Assert.Equal(new() { HdrOutput = true, HdrPeak = 600 }, model.Settings.FramePresentation);
    }

    [Fact]
    public void BrightnessIsShownWhileItIsChosenAndLeavesWithTheRow()
    {
        ShownDisplay.Publish(new(GraphicsHdrState.Available, true, 1015, 0));
        var saved = new FramePresentationSettings();
        var model = Model(saved with { HdrOutput = true });
        var editor = new SettingsInteractionModel();
        editor.Focus(FrontendSettingsField.HdrPeak);
        var view = FrontendPresentationAdapter.Settings(model, editor);
        Assert.EndsWith("1015", Assert.Single(view.DetailLines, line => line.IsFocused).Value, StringComparison.Ordinal);
        editor.Adjust(model, 1); editor.Adjust(model, 1);
        view = FrontendPresentationAdapter.Settings(model, editor);
        Assert.Equal(new(true, 400), ShownDisplay.Preview(saved, view).Hdr);
        Assert.NotNull(ShownDisplay.Calibration(view, 1920, 1080));

        editor.Focus(FrontendSettingsField.HdrInterface);
        view = FrontendPresentationAdapter.Settings(model, editor);
        Assert.Equal(new(true, 400), ShownDisplay.Preview(saved, view).Hdr);
        Assert.Null(ShownDisplay.Calibration(view, 1920, 1080));

        editor.Focus(FrontendSettingsField.Shadows);
        Assert.Equal(saved.Graphics, ShownDisplay.Preview(saved, FrontendPresentationAdapter.Settings(model, editor)));
        Assert.Equal(saved.Graphics, ShownDisplay.Preview(saved, null));
    }

    [Theory]
    [InlineData(1920, 1080, 1, 96)]
    [InlineData(1280, 720, 1, 96)]
    [InlineData(1280, 720, 1.5f, 144)]
    [InlineData(2560, 1080, 1.25f, 96)]
    [InlineData(3840, 2160, 1, 144)]
    [InlineData(1024, 768, 1, 96)]
    public void TheCalibrationPictureHasItsOwnPlace(int width, int height, float scale, float dpi)
    {
        var layout = FrontendGeometry.Resolve(width, height, scale, dpi);
        var place = layout.HdrCalibration;
        Assert.InRange(place.Width, 60, 1000);
        Assert.Equal(place.Width, place.Height);
        Assert.InRange(place.X, layout.Header.X + 420 * layout.Scale, width - place.Width);
        Assert.InRange(place.Bottom, 0, layout.Title.Y);
        Assert.True(place.Y >= 0);
    }

    [Theory]
    [InlineData("{\"HdrPeak\":450}")]
    [InlineData("{\"HdrInterface\":1000}")]
    public void UnknownBrightnessIsRefused(string json) =>
        Assert.Throws<InvalidDataException>(() => System.Text.Json.JsonSerializer.Deserialize<FramePresentationSettings>(json)!.Validate());

    private static SettingsModel Model(FramePresentationSettings presentation) =>
        new(ClientSettingsFrontendAdapter.ToSnapshot(new ClientUserSettings { FramePresentation = presentation }));
}
