using System.Diagnostics;
using System.Globalization;
using ForgeLine.Presentation;
using ForgeLine.UI;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class FramePacingTests
{
    // One tick is a microsecond.
    private const long Frequency = 1_000_000;

    private sealed class Clock
    {
        internal long Now;
        internal TimeSpan Oversleep;
        internal long Read() => Now++;
        internal void Sleep(TimeSpan time) => Now += (long)(time + Oversleep).TotalMicroseconds;
        internal FrameLimiter Limiter() => new(Read, Sleep, Frequency);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(141)]
    public void FramesOfDifferentLengthKeepAnEvenDistance(int limit)
    {
        var clock = new Clock { Oversleep = TimeSpan.FromMicroseconds(700) };
        using FrameLimiter limiter = clock.Limiter();
        var random = new Random(5);
        long interval = Frequency / limit;
        limiter.Wait(limit);
        long previous = clock.Now;
        for (int frame = 0; frame < 200; frame++)
        {
            clock.Now += random.NextInt64(interval * 9 / 10);
            limiter.Wait(limit);
            Assert.InRange(clock.Now - previous, interval - 50, interval + 50);
            previous = clock.Now;
        }
    }

    [Fact]
    public void ASlowFrameIsNotMadeUpForAndANewLimitAppliesAtOnce()
    {
        var clock = new Clock();
        using FrameLimiter limiter = clock.Limiter();
        limiter.Wait(100);
        clock.Now += 95_000;
        long late = clock.Now;
        limiter.Wait(100);
        Assert.InRange(clock.Now - late, 0, 50);
        limiter.Wait(100);
        Assert.InRange(clock.Now - late, 9_950, 10_050);

        long changed = clock.Now;
        limiter.Wait(0);
        limiter.Wait(0);
        Assert.InRange(clock.Now - changed, 0, 50);
        limiter.Wait(50);
        limiter.Wait(50);
        Assert.InRange(clock.Now - changed, 19_950, 20_100);
        Assert.Throws<ArgumentOutOfRangeException>(() => limiter.Wait(-1));
    }

    [Theory]
    [InlineData(0, false, true, 0)]
    [InlineData(0, true, true, 60)]
    [InlineData(0, false, false, 30)]
    [InlineData(141, false, true, 141)]
    [InlineData(141, true, true, 60)]
    [InlineData(141, true, false, 30)]
    [InlineData(30, true, true, 30)]
    public void MenusAndInactiveWindowsUseTheLowerLimit(int selected, bool menu, bool active, int expected) =>
        Assert.Equal(expected, FrameLimiter.Resolve(selected, menu, active));

    [Fact]
    public void TheSystemTimerKeepsTheLimit()
    {
        using var limiter = new FrameLimiter();
        limiter.Wait(100);
        long started = Stopwatch.GetTimestamp();
        for (int frame = 0; frame < 20; frame++) limiter.Wait(100);
        Assert.InRange(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 185, 400);
    }

    [Fact]
    public void StatisticsReportIntervalDeviationAndInputDelay()
    {
        var statistics = new FramePacingStatistics();
        Assert.Equal(default, statistics.Summarize());
        long millisecond = Stopwatch.Frequency / 1000, now = millisecond;
        for (int frame = 0; frame <= 1000; frame++)
        {
            now += (frame % 10 == 0 ? 14 : 10) * millisecond;
            statistics.Add(now - 12 * millisecond, now);
        }
        FramePacingSummary summary = statistics.Summarize();
        Assert.Equal(FramePacingStatistics.Capacity, summary.Frames);
        Assert.Equal(10, summary.IntervalMedian, .01);
        Assert.Equal(4, summary.DeviationP95, .01);
        Assert.Equal(12, summary.InputToPresentP95, .01);

        statistics.Reset();
        statistics.Add(now, now + 5000 * millisecond);
        Assert.Equal(0, statistics.Summarize().Frames);
    }

    [Fact]
    public void SettingsAreOfferedSavedAndAppliedDuringAMatch()
    {
        string root = Path.Combine(Path.GetTempPath(), $"forgeline-pacing-{Guid.NewGuid():N}");
        try
        {
            var store = new ClientSettingsStore(root);
            var adapter = new ClientSettingsFrontendAdapter(store);
            SettingsModel model = adapter.Load();
            Assert.Equal(new() { VerticalSync = true, FrameLimit = 0, LowDelay = false }, model.Settings.FramePresentation);
            var interaction = new SettingsInteractionModel();
            foreach (FrontendSettingsField field in new[] { FrontendSettingsField.VerticalSync, FrontendSettingsField.FrameLimit, FrontendSettingsField.LowDelay })
            {
                interaction.Focus(field);
                Assert.Equal(FrontendSettingsSection.Graphics, interaction.Section);
                interaction.Adjust(model, 1);
            }
            ClientUserSettings saved = adapter.Apply(model);
            var expected = new FramePresentationSettings { VerticalSync = false, FrameLimit = 30, LowDelay = true };
            Assert.Equal(expected, saved.FramePresentation);
            Assert.Equal(expected, store.Load().Settings.FramePresentation);
            Assert.Equal(expected, PausedSettingsController.LiveSettings(new(), saved).FramePresentation);
            interaction.Focus(FrontendSettingsField.FrameLimit);
            interaction.Adjust(model, -1);
            interaction.Adjust(model, -1);
            Assert.Equal(237, model.Settings.FramePresentation.FrameLimit);

            // A wrong value only resets this group.
            store.Save(saved with { UiScale = 1.5f });
            File.WriteAllText(store.SettingsPath, File.ReadAllText(store.SettingsPath).Replace("\"frameLimit\": 30", "\"frameLimit\": 61", StringComparison.Ordinal));
            ClientSettingsLoadResult recovered = store.Load();
            Assert.True(recovered.RecoveredInvalidSettings);
            Assert.Equal(FramePresentationSettings.Default, recovered.Settings.FramePresentation);
            Assert.Equal(1.5f, recovered.Settings.UiScale);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Assert.Throws<InvalidDataException>(() => new ClientUserSettings { FramePresentation = new() { FrameLimit = 61 } }.Validate());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void EveryNewSettingHasANameAndAnExplanation(string language)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            string[] keys = ["VerticalSync", "FrameLimit", "LowDelay", "VerticalSyncHelp", "FrameLimitHelp", "LowDelayHelp"];
            string[] english = [.. keys.Select(GraphicsSettingsText.Get)];
            Assert.All(keys.Zip(english), pair => Assert.NotEqual(pair.First, pair.Second));
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.All(keys.Zip(english), pair => Assert.Equal(language == "en", GraphicsSettingsText.Get(pair.First) == pair.Second));
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }
}
