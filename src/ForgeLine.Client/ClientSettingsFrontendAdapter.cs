using ForgeLine.Presentation;
using ForgeLine.UI;

namespace ForgeLine.Client;

internal sealed class ClientSettingsFrontendAdapter
{
    private readonly ClientSettingsStore _store;

    internal ClientSettingsFrontendAdapter(
        ClientSettingsStore store)
    {
        _store =
            store ??
            throw new ArgumentNullException(nameof(store));
    }

    internal SettingsModel Load()
    {
        ClientSettingsLoadResult result =
            _store.Load();

        return new SettingsModel(
            ToSnapshot(result.Settings));
    }

    internal ClientUserSettings Apply(
        SettingsModel model)
    {
        ClientUserSettings settings = CreateCandidate(model);
        _store.Save(settings);
        return settings;
    }

    internal ClientUserSettings CreateCandidate(SettingsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        FrontendSettingsSnapshot snapshot =
            model.Settings;
        ClientUserSettings saved = _store.Load().Settings;
        var settings =
            saved with
            {
                WindowWidth = snapshot.WindowWidth,
                WindowHeight = snapshot.WindowHeight,
                BorderlessFullscreen =
                    snapshot.BorderlessFullscreen,
                UiScale = snapshot.UiScale,
                RenderQuality = snapshot.GraphicsSettings ?? saved.RenderQuality with { Quality = (ForgeLine.Presentation.RenderQuality)snapshot.RenderQuality },
                SceneAtmosphere = saved.SceneAtmosphere with { Quality = ForgeLine.Graphics.AtmosphereQuality.Disabled },
                Particles = ForgeLine.Presentation.ParticleSettings.Default,
                ShowOnboarding =
                    snapshot.ShowOnboarding,
                EdgeScrollEnabled =
                    snapshot.EdgeScrollEnabled,
                CameraPanSpeedMultiplier =
                    snapshot.CameraPanSpeedMultiplier,
                ZoomToPointerEnabled = snapshot.ZoomToPointerEnabled,
                CameraSmoothingEnabled = snapshot.CameraSmoothingEnabled,
                NormalSpeedOnCriticalAlert = snapshot.NormalSpeedOnCriticalAlert,
                CameraBindings =
                    snapshot.CameraBindings,
                GameplayBindings = snapshot.GameplayBindings ?? new(),
                ReducedUiMotion = snapshot.FeedbackSettings.ReducedMotion,
                TacticalDisplay = snapshot.TacticalDisplay,
                UiSoundEnabled = snapshot.FeedbackSettings.SoundEnabled,
                UiSoundVolume = snapshot.FeedbackSettings.SoundVolume,
                WorldAudio = snapshot.WorldAudio,
                Tooltips = snapshot.Tooltips,
                FramePresentation = snapshot.FramePresentation,
                Notifications = snapshot.Notifications,
                FollowsAdvice = false
            };

        settings.Validate();
        return settings;
    }

    /// <summary>Keeps what was measured. Settings that nobody has chosen yet change to what suits the machine.</summary>
    internal ClientUserSettings Remember(MachineMeasurement machine, GraphicsAdvice? advice)
    {
        ClientUserSettings saved = _store.Load().Settings with { Machine = machine };
        if (saved.FollowsAdvice)
        {
            var model = new SettingsModel(ToSnapshot(saved));
            if (advice is { } suitable) model.Follow(suitable);
            saved = saved with { RenderQuality = model.GraphicsSettings, FramePresentation = model.Settings.FramePresentation, FollowsAdvice = false };
        }
        _store.Save(saved);
        return saved;
    }

    internal static FrontendSettingsSnapshot ToSnapshot(
        ClientUserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new FrontendSettingsSnapshot(
            settings.WindowWidth,
            settings.WindowHeight,
            settings.BorderlessFullscreen,
            settings.UiScale,
            settings.ShowOnboarding,
            settings.EdgeScrollEnabled,
            settings.CameraPanSpeedMultiplier,
            settings.CameraBindings, settings.GameplayBindings, (FrontendRenderQuality)settings.RenderQuality.Quality, settings.CreateRenderQualitySettings(), settings.CreateUiFeedbackSettings()) { ZoomToPointerEnabled = settings.ZoomToPointerEnabled, CameraSmoothingEnabled = settings.CameraSmoothingEnabled, NormalSpeedOnCriticalAlert = settings.NormalSpeedOnCriticalAlert, WorldAudio = settings.WorldAudio, Tooltips = settings.Tooltips, TacticalDisplay = settings.TacticalDisplay, Notifications = settings.Notifications, FramePresentation = settings.FramePresentation };
    }
}
