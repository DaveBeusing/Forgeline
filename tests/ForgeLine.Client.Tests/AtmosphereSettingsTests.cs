using ForgeLine.Graphics;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Client.Tests;

public sealed class AtmosphereSettingsTests
{
    [Fact]
    public void AtmosphericValuesRoundTripAndOlderFilesKeepDisabledDefaults()
    {
        string root=Path.Combine(Path.GetTempPath(),"forgeline-atmosphere-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new ClientSettingsStore(root);
            var atmosphere=SceneAtmosphereSettings.Default with { Quality=AtmosphereQuality.Height,
                ColorRed=0.2f,ColorGreen=0.3f,ColorBlue=0.4f,Density=0.002f,BaseHeight=42,
                HeightFalloff=0.04f,StartDistance=80,MaximumOpacity=0.4f,ZoomCompensation=0.25f };
            store.Save(new() { SceneAtmosphere=atmosphere });
            var loaded=store.Load();
            Assert.False(loaded.RecoveredInvalidSettings);
            Assert.Equal(atmosphere,loaded.Settings.SceneAtmosphere);
            File.WriteAllText(store.SettingsPath,"{\"schemaVersion\":2}");
            var older=store.Load();
            Assert.False(older.RecoveredInvalidSettings);
            Assert.Equal(SceneAtmosphereSettings.Default,older.Settings.SceneAtmosphere);
            Assert.Equal(AtmosphereQuality.Disabled,older.Settings.SceneAtmosphere.Quality);
        }
        finally { Directory.Delete(root,true); }
    }

    [Theory]
    [InlineData(1.15f, 0.0012f, true)]
    [InlineData(1.35f, 0.002f, false)]
    public void StoredEarlierDaylightDefaultsMoveToTheCurrentOnes(float exposure, float density, bool moved)
    {
        string root=Path.Combine(Path.GetTempPath(),"forgeline-daylight-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new ClientSettingsStore(root);
            store.Save(new() { UiScale=1.5f, SceneExposure=exposure,
                SceneAtmosphere=SceneAtmosphereSettings.Default with { Density=density, StartDistance=80 } });
            for(int load=0;load<2;load++)
            {
                var loaded=store.Load();
                Assert.False(loaded.RecoveredInvalidSettings);
                Assert.Equal(moved?SceneLightingSettings.Default.Exposure:exposure,loaded.Settings.SceneExposure);
                Assert.Equal(moved?SceneAtmosphereSettings.Default.Density:density,loaded.Settings.SceneAtmosphere.Density);
                Assert.Equal(80,loaded.Settings.SceneAtmosphere.StartDistance);
                Assert.Equal(1.5f,loaded.Settings.UiScale);
            }
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void OutOfRangeAtmosphereCannotBeSaved()
    {
        var settings=new ClientUserSettings { SceneAtmosphere=SceneAtmosphereSettings.Default with { MaximumOpacity=1 } };
        Assert.Throws<ArgumentOutOfRangeException>(settings.Validate);
    }
}
