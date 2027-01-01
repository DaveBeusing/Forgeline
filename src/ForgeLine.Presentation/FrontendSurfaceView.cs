using ForgeLine.Graphics;
namespace ForgeLine.Presentation;

public enum FrontendSurfaceKind : byte
{
    Loading = 1,
    MainMenu = 2,
    Detail = 3,
    PauseMenu = 4,
    StudioSplash = 5,
    Controls = 6,
    Credits = 7
}

/// <summary>Presentation-only state; progress remains authoritative in its loading owner.</summary>
public enum FrontendLoadingVisualState : byte
{
    Pending,
    Running,
    Cancelling,
    Completed,
    RecoverableError,
    FatalError
}

public enum FrontendValueKind { Text, Choice, Toggle, Slider, Binding }

public readonly record struct FrontendMenuEntryView(
    string Id,
    string Label,
    bool IsEnabled,
    bool IsFocused,
    bool IsHovered = false,
    bool IsPressed = false);

public readonly record struct FrontendDetailLineView(
    string Label,
    string Value,
    bool IsWarning = false,
    bool IsFocused = false,
    bool CanDecrease = false,
    bool CanIncrease = false,
    bool IsHovered = false,
    bool IsPressed = false,
    bool IsSelectable = false,
    FrontendValueKind ValueKind = FrontendValueKind.Text,
    bool IsOn = false,
    float NormalizedValue = 0,
    int AdjustHover = 0,
    int AdjustPress = 0);

public readonly record struct FrontendSurfaceView(
    FrontendSurfaceKind Kind,
    string Title,
    string Status,
    bool HasProgress,
    float Progress,
    IReadOnlyList<FrontendMenuEntryView> MenuEntries,
    IReadOnlyList<FrontendDetailLineView> DetailLines,
    string Footer,
    string PrimaryAction = "",
    string SecondaryAction = "BACK",
    string Feedback = "",
    float Transition = 1f,
    bool PrimaryHovered = false,
    bool PrimaryPressed = false,
    bool SecondaryHovered = false,
    bool SecondaryPressed = false,
    string ProductVersion = "",
    float SplashElapsedSeconds = 0f,
    float SplashMasterOpacity = 1f,
    bool SplashBootstrap = false)
{
    public IReadOnlyList<FrontendMenuEntryView>? SettingsTabs { get; init; }
    public RenderQuality BackgroundQuality { get; init; } = RenderQuality.Medium;
    public FrontendGeometry? Layout { get; init; }
    /// <summary>Faint grid over the menu picture. High contrast switches it off.</summary>
    public bool ScreenEffect { get; init; } = true;
    /// <summary>Brightness that is being chosen. It is shown at once and not saved yet.</summary>
    public GraphicsHdrSettings? HdrPreview { get; init; }
    /// <summary>Shows the picture that helps to find the brightest light of the display.</summary>
    public bool HdrCalibration { get; init; }
    /// <summary>A line below the footer, for example what a setting costs.</summary>
    public string Note { get; init; } = string.Empty;
    public int DetailScroll { get; init; }
    public int TotalDetailRows { get; init; }
    public int DetailRowOffset { get; init; }
    public bool PauseContext { get; init; }
    /// <summary>The short code of the page, as the panels of the battlefield interface carry one.</summary>
    public string Code { get; init; } = string.Empty;
    /// <summary>Explains the page or the focused row. It stays away if the window has no room for it.</summary>
    public FrontendPanelView? Info { get; init; }
    /// <summary>The picture of a map beside the rows. Null leaves the place empty.</summary>
    public MapPreviewView? MapPreview { get; init; }
    /// <summary>The model of a unit in the place of the map picture.</summary>
    public UnitModelView? Model { get; init; }
    public bool IsError { get; init; }
    public FrontendLoadingVisualState LoadingState { get; init; } = FrontendLoadingVisualState.Running;
    public bool LoadingIsError => IsError || LoadingState is
        FrontendLoadingVisualState.RecoverableError or FrontendLoadingVisualState.FatalError;
    public bool LoadingShowsProgress => Kind == FrontendSurfaceKind.Loading &&
        LoadingState == FrontendLoadingVisualState.Running && HasProgress && float.IsFinite(Progress);
    public string LoadingHeading => LoadingState switch
    {
        FrontendLoadingVisualState.Pending => "WAITING FOR COMMAND SYSTEMS",
        FrontendLoadingVisualState.Cancelling => "CANCELLATION REQUESTED",
        FrontendLoadingVisualState.Completed => "COMMAND SYSTEMS READY",
        FrontendLoadingVisualState.RecoverableError => "SESSION RECOVERY REQUIRED",
        FrontendLoadingVisualState.FatalError => "COMMAND SYSTEMS FAILED",
        _ => "INITIALIZING COMMAND SYSTEMS"
    };
    public string DisabledPrimaryAction { get; init; } = string.Empty;
    public UiFeedbackSettings FeedbackSettings { get; init; }
    public bool FeedbackActive { get; init; } = true;
    public UiMotionView? Motion { get; init; }

    public static FrontendSurfaceView StudioSplash(float elapsedSeconds, float masterOpacity = 1f) =>
        new(FrontendSurfaceKind.StudioSplash, string.Empty, string.Empty,
            false, 0f, [], [], string.Empty,
            SplashElapsedSeconds: elapsedSeconds,
            SplashMasterOpacity: masterOpacity);

    // Legacy view flag retained for callers; the studio compositor does not draw an overlay.
    public static FrontendSurfaceView StudioSplashBootstrap(float elapsedSeconds = 0f, float masterOpacity = 1f) =>
        StudioSplash(elapsedSeconds, masterOpacity) with { SplashBootstrap = true };

    public static FrontendSurfaceView Loading(
        string status,
        bool hasProgress,
        float progress) =>
        new(
            FrontendSurfaceKind.Loading,
            string.Empty,
            status,
            hasProgress,
            progress,
            [],
            [],
            string.Empty) { Code = "LDG" };

    public static FrontendSurfaceView MainMenu(
        IReadOnlyList<FrontendMenuEntryView> entries,
        string productVersion = "") =>
        new(
            FrontendSurfaceKind.MainMenu,
            "COMMAND POST",
            string.Empty,
            false,
            0f,
            entries,
            [],
            "ENTER  SELECT     UP/DOWN  NAVIGATE",
            ProductVersion: productVersion) { Code = "CMD" };

    public static FrontendSurfaceView PauseMenu(
        IReadOnlyList<FrontendMenuEntryView> entries) =>
        new(
            FrontendSurfaceKind.PauseMenu,
            "PAUSED",
            string.Empty,
            false,
            0f,
            entries,
            [],
            "ENTER  SELECT     UP/DOWN  NAVIGATE     ESC  RESUME") { Code = "HLD" };

    public FrontendSurfaceView WithInteraction(
        string feedback,
        float transition,
        bool primaryHovered,
        bool primaryPressed,
        bool secondaryHovered,
        bool secondaryPressed) =>
        this with
        {
            Feedback = feedback,
            Transition = transition,
            PrimaryHovered = primaryHovered,
            PrimaryPressed = primaryPressed,
            SecondaryHovered = secondaryHovered,
            SecondaryPressed = secondaryPressed
        };

    public static FrontendSurfaceView Detail(
        string title,
        IReadOnlyList<FrontendDetailLineView> lines,
        string footer,
        string primaryAction = "",
        string secondaryAction = "BACK") =>
        new(
            FrontendSurfaceKind.Detail,
            title,
            string.Empty,
            false,
            0f,
            [],
            lines,
            footer,
            primaryAction,
            secondaryAction);
}
