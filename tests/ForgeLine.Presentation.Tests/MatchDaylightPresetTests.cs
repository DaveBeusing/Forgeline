using System.Numerics;
using ForgeLine.Game;
using ForgeLine.Graphics;
using ForgeLine.Presentation.EffectSubmission;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class MatchDaylightPresetTests
{
    private static readonly SceneLightingSettings Day = SceneLightingSettings.Default;

    [Fact]
    public void ClearDayKeepsTheLightAndOnlyAddsItsMood()
    {
        SceneLightingSettings day = MatchDaylightPresets.Lighting(MatchDaylight.ClearDay, Day);
        Assert.Equal(Day, day with { UnitLight = 0, Look = GraphicsColorLook.Neutral, Horizon = null, CloudShadow = 0 });
        Assert.NotNull(day.Horizon);
        Assert.NotEqual(GraphicsColorLook.Neutral, day.Look);
        Assert.Equal(SceneAtmosphereSettings.Default, MatchDaylightPresets.Atmosphere(MatchDaylight.ClearDay, SceneAtmosphereSettings.Default));
        Assert.Equal(GraphicsAtmosphereSettings.Default, MatchDaylightPresets.Atmosphere(MatchDaylight.ClearDay, GraphicsAtmosphereSettings.Default));
        Assert.Equal(Vector3.One, MatchDaylightPresets.CloudLight(Day));
    }

    [Theory]
    [InlineData(MatchDaylight.Overcast)]
    [InlineData(MatchDaylight.Dusk)]
    [InlineData(MatchDaylight.Night)]
    public void PresetsAreValidKeepPlayerSettingsAndAddNoWork(MatchDaylight daylight)
    {
        SceneLightingSettings lighting = MatchDaylightPresets.Lighting(daylight, Day);
        lighting.Validate();
        Assert.NotEqual(Day, lighting);
        // High enough for bounded shadows on slopes.
        Assert.True(Vector3.Normalize(lighting.DirectionToLight).Y > .34f);
        Assert.Equal(lighting.Exposure * 1.5f, MatchDaylightPresets.Lighting(daylight, Day with { Exposure = Day.Exposure * 1.5f }).Exposure, 4);
        Assert.InRange(MatchDaylightPresets.Lighting(daylight, Day with { Exposure = 4 }).Exposure, .25f, 4);
        // Quality decides whether haze runs at all; a preset only changes its color and density.
        SceneAtmosphereSettings haze = MatchDaylightPresets.Atmosphere(daylight, SceneAtmosphereSettings.Default with { Quality = AtmosphereQuality.Height });
        haze.Validate();
        Assert.Equal(AtmosphereQuality.Height, haze.Quality);
        Assert.Equal(haze.Graphics, MatchDaylightPresets.Atmosphere(daylight, GraphicsAtmosphereSettings.Default with { Quality = AtmosphereQuality.Height }));
    }

    [Fact]
    public void EveryTimeOfDayGivesUnitsALittleLightAndNightTheMost()
    {
        float[] units = Enum.GetValues<MatchDaylight>().Select(x => MatchDaylightPresets.Lighting(x, Day).UnitLight).ToArray();
        Assert.All(units, static light => Assert.InRange(light, .02f, .12f));
        Assert.Equal(units.Max(), units[(int)MatchDaylight.Night]);
    }

    [Fact]
    public void ExposureFollowsTheSceneOnlyALittle()
    {
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
        {
            GraphicsExposureRange range = MatchDaylightPresets.Lighting(daylight, Day).Look.Exposure;
            range.Validate();
            Assert.True(range.Adapts);
            Assert.InRange(range.Darker + range.Brighter, .1f, GraphicsExposureRange.MaximumStops);
        }
        float[] scenes = [.. Enum.GetValues<MatchDaylight>().Select(x => MatchDaylightPresets.Lighting(x, Day).Look.Exposure.Reference)];
        Assert.Equal(scenes.Min(), scenes[(int)MatchDaylight.Night]);
    }

    [Fact]
    public void SmokeDarkensAndLampsComeOnTowardNight()
    {
        float[] cloud = Enum.GetValues<MatchDaylight>().Select(x => MatchDaylightPresets.CloudLight(MatchDaylightPresets.Lighting(x, Day)).Y).ToArray();
        Assert.True(cloud[(int)MatchDaylight.Night] < cloud[(int)MatchDaylight.Dusk] && cloud[(int)MatchDaylight.Dusk] < cloud[(int)MatchDaylight.ClearDay]);
        // What a fire adds to the picture stays the same, however much a preset raises the exposure.
        foreach (MatchDaylight daylight in Enum.GetValues<MatchDaylight>())
        {
            SceneLightingSettings lighting = MatchDaylightPresets.Lighting(daylight, Day);
            Assert.Equal(Day.Exposure, lighting.Exposure * LocalLightSubmission.ExposureShare(lighting), 3);
        }
        float[] lamps = Enum.GetValues<MatchDaylight>().Select(x => LocalLightSubmission.LampStrength(MatchDaylightPresets.Lighting(x, Day))).ToArray();
        Assert.Equal(0, lamps[(int)MatchDaylight.ClearDay]);
        Assert.Equal(0, lamps[(int)MatchDaylight.Overcast]);
        Assert.InRange(lamps[(int)MatchDaylight.Dusk], .2f, .9f);
        Assert.True(lamps[(int)MatchDaylight.Night] > .9f);
    }
}
