using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using ForgeLine.Audio;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Presentation;
using ForgeLine.Graphics;
using ForgeLine.World;

namespace ForgeLine.Client;

internal sealed record ClientUserSettings
{
    internal const int CurrentSchemaVersion = 5;
    // Defaults before version 0.1.558. Settings files store them even if the player never chose them.
    private const float LegacyDefaultSceneExposure = 1.15f;
    private const float LegacyDefaultAtmosphereDensity = 0.0012f;
    private const int MinimumWindowWidth = 1_024;
    private const int MinimumWindowHeight = 720;
    private const int MaximumWindowWidth = 7_680;
    private const int MaximumWindowHeight = 4_320;
    private const float MinimumUiScale = 0.75f;
    private const float MaximumUiScale = 2.0f;
    private const float MinimumCameraPanSpeedMultiplier = 0.5f;
    private const float MaximumCameraPanSpeedMultiplier = 2.5f;
    private const float MinimumSceneExposure = 0.25f;
    private const float MaximumSceneExposure = 4.0f;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public int WindowWidth { get; init; } = 1_600;

    public int WindowHeight { get; init; } = 900;

    public bool BorderlessFullscreen { get; init; }

    public float UiScale { get; init; } = 1.0f;

    public bool ShowOnboarding { get; init; } = true;

    public bool ShowStudioSplash { get; init; } = true;

    public bool ReducedUiMotion { get; init; }
    public TacticalDisplaySettings TacticalDisplay { get; init; } = new();
    public bool UiSoundEnabled { get; init; } = true;
    public float UiSoundVolume { get; init; } = .35f;
    public UiFeedbackSettings CreateUiFeedbackSettings() => new(ReducedUiMotion, UiSoundEnabled, UiSoundVolume);

    public WorldAudioSettings WorldAudio { get; init; } = WorldAudioSettings.Default;

    public NotificationPreferences Notifications { get; init; } = NotificationPreferences.Default;
    /// <summary>A critical alert brings a faster game back to normal speed.</summary>
    public bool NormalSpeedOnCriticalAlert { get; init; } = true;
    public HoverTooltipSettings Tooltips { get; init; } = HoverTooltipSettings.Default;

    public bool EdgeScrollEnabled { get; init; } = true;

    public float CameraPanSpeedMultiplier { get; init; } = 1.0f;

    public bool ZoomToPointerEnabled { get; init; } = true;

    public bool CameraSmoothingEnabled { get; init; } = true;

    [JsonIgnore]
    public float CameraSmoothingTimeSeconds => CameraSmoothingEnabled && !ReducedUiMotion
        ? RtsVisualReference.GameplaySmoothingTimeSeconds : 0.0f;

    public float SceneExposure { get; init; } =
        SceneLightingSettings.Default.Exposure;

    public RtsCameraBindings CameraBindings { get; init; } = new();
    public SceneAtmosphereSettings SceneAtmosphere { get; init; } = SceneAtmosphereSettings.Default;
    public ParticleSettings Particles { get; init; } = ParticleSettings.Default;
    public RenderQualitySettings RenderQuality { get; init; } = new();
    public FramePresentationSettings FramePresentation { get; init; } = FramePresentationSettings.Default;

    public GameplayBindings GameplayBindings { get; init; } = new();

    /// <summary>What was measured for the graphics card, so that it is measured only once.</summary>
    public MachineMeasurement? Machine { get; init; }
    /// <summary>The player has not chosen anything yet, so the advice for this machine is taken over as soon as it is known.</summary>
    public bool FollowsAdvice { get; init; }

    /// <summary>
    /// Low and Ultra mean something else since version 5. Players keep the picture they know until they choose a level again.
    /// </summary>
    internal static RenderQualitySettings KeepEarlierLook(RenderQualitySettings settings) => settings.Quality switch
    {
        ForgeLine.Presentation.RenderQuality.Low when settings.ResolutionScale is null => settings with
        {
            ResolutionScale = 1, Antialiasing = settings.Antialiasing ?? (settings.HeldFrameRate > 0 ? null : AntialiasingMode.Disabled)
        },
        ForgeLine.Presentation.RenderQuality.Ultra => settings with
        {
            Shadows = settings.Shadows ?? DirectionalShadowQuality.High, AmbientOcclusion = settings.AmbientOcclusion ?? AmbientOcclusionQuality.High,
            GroundCover = settings.GroundCover ?? GroundCoverDensity.High,
            Antialiasing = settings.Antialiasing ?? (settings.HeldFrameRate > 0 || settings.ResolutionScale < 1 ? null : AntialiasingMode.High)
        },
        _ => settings
    };

    [JsonIgnore]
    public RtsReferenceZoom ReferenceZoom { get; init; } = RtsReferenceZoom.CloseTactical;

    /// <summary>Starts the match with the complete map on screen instead of at <see cref="ReferenceZoom"/>.</summary>
    [JsonIgnore]
    public bool StartInOverview { get; init; }

    /// <summary>Lets the camera zoom out and in again by itself, to measure the whole zoom range.</summary>
    [JsonIgnore]
    public bool ZoomSweep { get; init; }

    /// <summary>Moves stored earlier daylight defaults to the current ones and keeps values the player changed.</summary>
    internal ClientUserSettings WithCurrentDaylightDefaults() => this with
    {
        SceneExposure = SceneExposure == LegacyDefaultSceneExposure
            ? SceneLightingSettings.Default.Exposure : SceneExposure,
        SceneAtmosphere = SceneAtmosphere.Density == LegacyDefaultAtmosphereDensity
            ? SceneAtmosphere with { Density = SceneAtmosphereSettings.Default.Density } : SceneAtmosphere
    };

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported settings schema version {SchemaVersion}. Expected {CurrentSchemaVersion}.");
        }

        if (WindowWidth < MinimumWindowWidth ||
            WindowWidth > MaximumWindowWidth)
        {
            throw new InvalidDataException(
                $"WindowWidth must be between {MinimumWindowWidth} and {MaximumWindowWidth}.");
        }

        if (WindowHeight < MinimumWindowHeight ||
            WindowHeight > MaximumWindowHeight)
        {
            throw new InvalidDataException(
                $"WindowHeight must be between {MinimumWindowHeight} and {MaximumWindowHeight}.");
        }

        RequireRange(
            UiScale,
            MinimumUiScale,
            MaximumUiScale,
            nameof(UiScale));
        RequireRange(
            CameraPanSpeedMultiplier,
            MinimumCameraPanSpeedMultiplier,
            MaximumCameraPanSpeedMultiplier,
            nameof(CameraPanSpeedMultiplier));
        RequireRange(
            SceneExposure,
            MinimumSceneExposure,
            MaximumSceneExposure,
            nameof(SceneExposure));

        CreateUiFeedbackSettings().Validate();
        TacticalDisplay.Validate();
        WorldAudio.Validate();
        ArgumentNullException.ThrowIfNull(Tooltips);
        Tooltips.Validate();
        if (Notifications is null) throw new InvalidDataException("Notification preferences are missing.");
        Notifications.Validate();
        ArgumentNullException.ThrowIfNull(CameraBindings);
        SceneAtmosphere.Validate();
        Particles.Validate();
        RenderQuality.Validate();
        Machine?.Validate();
        if (FramePresentation is null) throw new InvalidDataException("Presentation settings are missing.");
        FramePresentation.Validate();
        ValidateBindings(CameraBindings);
        _ = new GameplayBindingRegistry(GameplayBindings, CameraBindings);
    }

    public RenderQualitySettings CreateRenderQualitySettings() => RenderQuality with
    {
        Atmosphere = RenderQuality.Atmosphere ?? (SceneAtmosphere.Quality != AtmosphereQuality.Disabled ? SceneAtmosphere.Quality : null),
        Particles = RenderQuality.Particles ?? (Particles != ParticleSettings.Default ? Particles.Quality : null)
    };
    public WindowConfiguration CreateWindowConfiguration() =>
        new(
            "FORGELINE",
            WindowWidth,
            WindowHeight,
            resizable: true,
            BorderlessFullscreen
                ? WindowMode.BorderlessFullscreen
                : WindowMode.Windowed);

    public SceneLightingSettings CreateSceneLightingSettings() =>
        SceneLightingSettings.Default with
        {
            Exposure =
                SceneExposure
        };

    /// <summary>Gameplay camera whose maximum distance shows the complete map.</summary>
    public RtsCameraSettings CreateCameraSettings(
        Vector3 initialTarget,
        AxisAlignedBounds map)
    {
        RtsCameraSettings settings = CreateCameraSettings(initialTarget).WithOverviewOf(map);
        return StartInOverview ? settings with { InitialDistance = settings.MaximumDistance } :
            ZoomSweep ? settings with { InitialDistance = settings.MinimumDistance } : settings;
    }

    public RtsCameraSettings CreateCameraSettings(
        Vector3 initialTarget) =>
        RtsVisualReference.CreateCameraSettings(initialTarget, ReferenceZoom) with
        {
            BasePanSpeedUnitsPerSecond =
                42.0f *
                CameraPanSpeedMultiplier,
            EdgeScrollEnabled = EdgeScrollEnabled,
            ZoomToPointerEnabled = ZoomToPointerEnabled,
            SmoothingTimeSeconds = CameraSmoothingTimeSeconds
        };

    private static void ValidateBindings(
        RtsCameraBindings bindings)
    {
        PlatformKey[] keys =
        [
            bindings.PanForward,
            bindings.PanForwardAlternate,
            bindings.PanBackward,
            bindings.PanBackwardAlternate,
            bindings.PanLeft,
            bindings.PanLeftAlternate,
            bindings.PanRight,
            bindings.PanRightAlternate,
            bindings.RotateLeft,
            bindings.RotateRight,
            bindings.PitchUp,
            bindings.PitchDown
        ];

        if (keys.Any(static key => key == PlatformKey.Unknown || GameplayBindingRegistry.IsRetiredFunctionKey(key)))
        {
            throw new InvalidDataException(
                "Camera bindings cannot use Unknown or retired F3-F9 keys.");
        }

        if (bindings.DragPanButton == PlatformMouseButton.None)
        {
            throw new InvalidDataException(
                "DragPanButton cannot use the None mouse button.");
        }

        PlatformKey[] primaryKeys =
        [
            bindings.PanForward,
            bindings.PanBackward,
            bindings.PanLeft,
            bindings.PanRight,
            bindings.RotateLeft,
            bindings.RotateRight,
            bindings.PitchUp,
            bindings.PitchDown
        ];

        if (primaryKeys.Distinct().Count() !=
            primaryKeys.Length)
        {
            throw new InvalidDataException(
                "Primary camera bindings must be unique.");
        }
    }

    private static void RequireRange(
        float value,
        float minimum,
        float maximum,
        string name)
    {
        if (!float.IsFinite(value) ||
            value < minimum ||
            value > maximum)
        {
            throw new InvalidDataException(
                $"{name} must be finite and between {minimum} and {maximum}.");
        }
    }
}

internal readonly record struct ClientSettingsLoadResult(
    ClientUserSettings Settings,
    string Path,
    bool CreatedDefaults,
    bool RecoveredInvalidSettings,
    string? RecoveryMessage);

internal sealed class ClientSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions =
        CreateJsonOptions();

    private readonly string _path;

    internal ClientSettingsStore(
        string? settingsRoot = null)
    {
        string root =
            string.IsNullOrWhiteSpace(settingsRoot)
                ? Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData)
                : settingsRoot;

        _path =
            Path.Combine(
                root,
                "FORGELINE",
                "settings.json");
    }

    internal string SettingsPath => _path;

    internal ClientSettingsLoadResult Load() => LoadCancellable(CancellationToken.None);

    internal ClientSettingsLoadResult LoadCancellable(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(_path))
        {
            var defaults =
                new ClientUserSettings { FollowsAdvice = true };
            defaults.Validate();
            cancellationToken.ThrowIfCancellationRequested();
            Save(defaults);

            return new ClientSettingsLoadResult(
                defaults,
                _path,
                CreatedDefaults: true,
                RecoveredInvalidSettings: false,
                RecoveryMessage: null);
        }

        try
        {
            string json =
                File.ReadAllText(_path);
            cancellationToken.ThrowIfCancellationRequested();
            var document = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("Settings object is missing.");
            string? gameplayProperty = document.Select(x => x.Key).FirstOrDefault(x => string.Equals(x, "gameplayBindings", StringComparison.OrdinalIgnoreCase));
            JsonNode? gameplay = gameplayProperty is null ? null : document[gameplayProperty];
            if (gameplayProperty is not null) document.Remove(gameplayProperty);
            string? graphicsProperty = document.Select(x => x.Key).FirstOrDefault(x => string.Equals(x, "renderQuality", StringComparison.OrdinalIgnoreCase));
            JsonNode? graphics = graphicsProperty is null ? null : document[graphicsProperty];
            if (graphicsProperty is not null) document.Remove(graphicsProperty);
            string? tooltipProperty = document.Select(x => x.Key).FirstOrDefault(x => string.Equals(x, "tooltips", StringComparison.OrdinalIgnoreCase));
            JsonNode? tooltip = tooltipProperty is null ? null : document[tooltipProperty];
            if (tooltipProperty is not null) document.Remove(tooltipProperty);
            string? displayProperty = document.Select(x => x.Key).FirstOrDefault(x => string.Equals(x, "tacticalDisplay", StringComparison.OrdinalIgnoreCase));
            JsonNode? display = displayProperty is null ? null : document[displayProperty];
            if (displayProperty is not null) document.Remove(displayProperty);
            string? presentationProperty = document.Select(x => x.Key).FirstOrDefault(x => string.Equals(x, "framePresentation", StringComparison.OrdinalIgnoreCase));
            JsonNode? presentation = presentationProperty is null ? null : document[presentationProperty];
            if (presentationProperty is not null) document.Remove(presentationProperty);
            ClientUserSettings settings =
                JsonSerializer.Deserialize<ClientUserSettings>(
                    document.ToJsonString(),
                    JsonOptions) ??
                throw new InvalidDataException(
                    "Settings file did not contain a settings object.");

            bool legacyGraphics = settings.SchemaVersion is 1 or 2;
            bool earlierLevels = settings.SchemaVersion is 1 or 2 or 3 or 4;
            bool migrated = earlierLevels;
            if (migrated) settings = settings with { SchemaVersion = ClientUserSettings.CurrentSchemaVersion };
            ArgumentNullException.ThrowIfNull(settings.CameraBindings);
            var normalizedCamera = settings.CameraBindings.WithoutRetiredFunctionKeys();
            migrated |= !ReferenceEquals(normalizedCamera, settings.CameraBindings);
            settings = settings with { CameraBindings = normalizedCamera };
            var currentDaylight = settings.WithCurrentDaylightDefaults();
            migrated |= currentDaylight != settings;
            settings = currentDaylight;
            settings.Validate();
            string? graphicsRecovery = null;
            if (graphicsProperty is not null)
            {
                try
                {
                    RenderQualitySettings parsed = graphics?.Deserialize<RenderQualitySettings>(JsonOptions) ?? throw new InvalidDataException("Graphics settings are missing.");
                    parsed.Validate();
                    settings = settings with { RenderQuality = parsed };
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException)
                {
                    graphicsRecovery = $"Graphics settings reset: {exception.Message} Display and input settings were preserved.";
                    _ = TryQuarantineInvalidSettings();
                    settings = settings with { SceneAtmosphere = SceneAtmosphereSettings.Default, Particles = ParticleSettings.Default };
                }
            }
            if (legacyGraphics && graphicsRecovery is null)
            {
                var converted = settings.CreateRenderQualitySettings();
                settings = settings with
                {
                    RenderQuality = converted with { Textures = converted.Textures ?? TextureDetailQuality.Full, VegetationMotion = converted.VegetationMotion ?? true },
                    SceneAtmosphere = settings.SceneAtmosphere with { Quality = AtmosphereQuality.Disabled },
                    Particles = ParticleSettings.Default
                };
            }
            if (earlierLevels && graphicsRecovery is null) settings = settings with { RenderQuality = ClientUserSettings.KeepEarlierLook(settings.RenderQuality) };
            string? tooltipRecovery = null;
            if (tooltipProperty is not null)
            {
                try
                {
                    var parsed = tooltip?.Deserialize<HoverTooltipSettings>(JsonOptions) ?? throw new InvalidDataException("Tooltip settings are missing.");
                    parsed.Validate();
                    settings = settings with { Tooltips = parsed };
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException)
                {
                    tooltipRecovery = $"Tooltip settings reset: {exception.Message} Other settings were preserved.";
                    _ = TryQuarantineInvalidSettings();
                }
            }
            string? bindingRecovery = null;
            string? displayRecovery = null;
            string? presentationRecovery = null;
            if (presentationProperty is not null)
            {
                try
                {
                    var parsed = presentation?.Deserialize<FramePresentationSettings>(JsonOptions) ?? throw new InvalidDataException("Presentation settings are missing.");
                    parsed.Validate();
                    settings = settings with { FramePresentation = parsed };
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException)
                {
                    presentationRecovery = $"Vertical sync, frame limit and low delay reset: {exception.Message} Other settings were preserved.";
                    _ = TryQuarantineInvalidSettings();
                }
            }
            if (displayProperty is not null)
            {
                try
                {
                    var parsed = display?.Deserialize<TacticalDisplaySettings>(JsonOptions) ?? throw new InvalidDataException("Tactical display settings are missing.");
                    parsed.Validate();
                    settings = settings with { TacticalDisplay = parsed };
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException)
                {
                    displayRecovery = $"Tactical display settings reset: {exception.Message} Other settings were preserved.";
                    _ = TryQuarantineInvalidSettings();
                }
            }
            if (gameplayProperty is not null)
            {
                try
                {
                    GameplayBindings parsed = gameplay?.Deserialize<GameplayBindings>(JsonOptions) ?? throw new InvalidDataException("Gameplay bindings are missing.");
                    var normalizedBindings = parsed.WithoutRetiredFunctionKeys();
                    migrated |= !ReferenceEquals(normalizedBindings, parsed);
                    parsed = normalizedBindings;
                    _ = new GameplayBindingRegistry(parsed, settings.CameraBindings);
                    settings = settings with { GameplayBindings = parsed };
                }
                catch (Exception exception) when (exception is JsonException or InvalidDataException or ArgumentException)
                {
                    bindingRecovery = $"Gameplay bindings reset: {exception.Message} Saved camera/display settings were preserved.";
                    _ = TryQuarantineInvalidSettings();
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (migrated || bindingRecovery is not null || graphicsRecovery is not null || tooltipRecovery is not null || displayRecovery is not null || presentationRecovery is not null) Save(settings);

            return new ClientSettingsLoadResult(
                settings,
                _path,
                CreatedDefaults: false,
                RecoveredInvalidSettings: bindingRecovery is not null || graphicsRecovery is not null || tooltipRecovery is not null || displayRecovery is not null || presentationRecovery is not null,
                RecoveryMessage: graphicsRecovery is null && bindingRecovery is null && tooltipRecovery is null && displayRecovery is null && presentationRecovery is null ? null :
                    string.Join(" ", new[] { graphicsRecovery, bindingRecovery, tooltipRecovery, displayRecovery, presentationRecovery }.Where(message => message is not null)));
        }
        catch (Exception exception)
            when (exception is JsonException or
                  ArgumentException or
                  InvalidDataException or
                  IOException or
                  UnauthorizedAccessException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? recoveryPath =
                TryQuarantineInvalidSettings();
            var defaults =
                new ClientUserSettings();
            defaults.Validate();
            Save(defaults);

            string recoveryMessage =
                recoveryPath is null
                    ? exception.Message
                    : $"{exception.Message} Invalid settings were moved to {recoveryPath}.";

            return new ClientSettingsLoadResult(
                defaults,
                _path,
                CreatedDefaults: false,
                RecoveredInvalidSettings: true,
                recoveryMessage);
        }
    }

    internal void Save(
        ClientUserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();

        string? directory =
            System.IO.Path.GetDirectoryName(_path);

        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string temporaryPath =
            _path +
            ".tmp";
        string json =
            JsonSerializer.Serialize(
                settings,
                JsonOptions);

        try
        {
            File.WriteAllText(
                temporaryPath,
                json);
            File.Move(
                temporaryPath,
                _path,
                overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private string? TryQuarantineInvalidSettings()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        try
        {
            string invalidPath =
                _path +
                $".invalid-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
            File.Move(
                _path,
                invalidPath,
                overwrite: false);
            return invalidPath;
        }
        catch (Exception exception)
            when (exception is IOException or
                  UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options =
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy =
                    JsonNamingPolicy.CamelCase,
                WriteIndented = true,
                IncludeFields = true
            };
        options.Converters.Add(
            new JsonStringEnumConverter());
        return options;
    }
}
