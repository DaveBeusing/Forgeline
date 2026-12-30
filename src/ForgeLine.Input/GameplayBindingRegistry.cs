using ForgeLine.Platform;
using System.Text.RegularExpressions;

namespace ForgeLine.Input;

public enum GameplayAction : byte { Build, Process, Units, Logistics, Supply, Combat, Technology, NextItem, PrimarySetting, SecondarySetting, Decrease, Increase, Activate, CancelJob, FocusBase, Formation, Overlay, Minimap, Pause, CorePlacement, PowerPlacement, ExtractorPlacement, StoragePlacement, SmelterPlacement, RotatePlacement, Demolish, Attack, AttackMove, Stop, Hold, Retreat, FireMission, CancelFireMission, RetreatToRecovery, NextAlert, SlowerGame, FasterGame, SightPreview, ReverseMove, SuppressArea, FollowSelection, Protect, Drone, AcknowledgeAlerts, ReducedInterface, HideInterface }
public enum GameplayBindingScope : byte { Global, Dock }
public readonly record struct GameplayBindingDefinition(GameplayAction Action, PlatformKey DefaultKey, string Label, GameplayBindingScope Scope);
public readonly record struct GameplayBindingOverride(GameplayAction Action, PlatformKey Key);
public sealed record GameplayBindings
{
    public IReadOnlyList<GameplayBindingOverride> Overrides { get; init; } = Array.Empty<GameplayBindingOverride>();
    public GameplayBindings WithoutRetiredFunctionKeys()
    {
        ArgumentNullException.ThrowIfNull(Overrides);
        var retained = Overrides.Where(x => !GameplayBindingRegistry.IsRetiredFunctionKey(x.Key)).ToArray();
        return retained.Length == Overrides.Count ? this : this with { Overrides = retained };
    }
    public GameplayBindings Reset(GameplayAction action) => this with
    {
        Overrides = Overrides.Where(x => x.Action != action).ToArray()
    };
    public GameplayBindings With(GameplayAction action, PlatformKey key) => new()
    {
        Overrides = Overrides.Where(x => x.Action != action).Append(new(action, key)).ToArray()
    };
}

/// <summary>One immutable mapping and prompt catalog; dock keys intentionally replace camera keys while the dock owns focus.</summary>
public sealed class GameplayBindingRegistry
{
    public const PlatformKey CancelKey = PlatformKey.Escape;
    public static IReadOnlyList<string> FixedBindings { get; } = Array.AsReadOnly(new[]
    {
        "ESC PAUSE / CONTROLS", "ESC CANCEL / PAUSE", "LEFT SELECT / DOUBLE LEFT VISIBLE SAME TYPE",
        "SHIFT + LEFT EXTEND SELECTION / SHIFT + RIGHT APPEND",
        "RIGHT MOVE / TARGET / CTRL + RIGHT PATROL (SHIFT EXTENDS)", "RIGHT DRAG SETS FACING / GROUP LINE", "CTRL + DIGIT ASSIGN / DIGIT RECALL / DOUBLE DIGIT FOCUS",
        "CTRL + SHIFT + DIGIT CLEAR", "UNIT MENU: DIGIT ORDERS 1 / SHIFT 5 / CTRL 10 / BOTH REPEAT", "SHIFT + CLICK REPEAT ACCEPTED BUILD",
        "F1 STATISTICS SELECTOR", "SHIFT + F12 GUIDE", "R RESTART TERMINAL MATCH",
        "DELETE DEMOLISH SELECTED BUILDINGS (40% MATERIAL REFUND)"
    });
    private static readonly IReadOnlyList<string> DeveloperFixedBindings = Array.AsReadOnly(FixedBindings.Concat(new[]
        { "F2 WORLD DEBUG", "ESC PAUSE / DEVELOPER TOOLS" }).ToArray());
    public static IReadOnlyList<string> FixedBindingsFor(bool developerCapability) => developerCapability ? DeveloperFixedBindings : FixedBindings;
    private static readonly GameplayBindingDefinition[] DefinitionsArray =
    [
        new(GameplayAction.Build, PlatformKey.B, "BUILD", GameplayBindingScope.Global),
        new(GameplayAction.Process, PlatformKey.P, "PROCESS", GameplayBindingScope.Global),
        new(GameplayAction.Units, PlatformKey.U, "UNITS", GameplayBindingScope.Global),
        new(GameplayAction.Logistics, PlatformKey.L, "LOGISTICS", GameplayBindingScope.Global),
        new(GameplayAction.Supply, PlatformKey.Y, "SUPPLY", GameplayBindingScope.Global),
        new(GameplayAction.Combat, PlatformKey.K, "COMBAT", GameplayBindingScope.Global),
        new(GameplayAction.Technology, PlatformKey.H, "TECHNOLOGY", GameplayBindingScope.Global),
        new(GameplayAction.NextItem, PlatformKey.Tab, "NEXT ITEM", GameplayBindingScope.Dock),
        new(GameplayAction.PrimarySetting, PlatformKey.T, "PRIMARY SETTING", GameplayBindingScope.Dock),
        new(GameplayAction.SecondarySetting, PlatformKey.M, "SECONDARY SETTING", GameplayBindingScope.Dock),
        new(GameplayAction.Decrease, PlatformKey.Left, "DECREASE", GameplayBindingScope.Dock),
        new(GameplayAction.Increase, PlatformKey.Right, "INCREASE", GameplayBindingScope.Dock),
        new(GameplayAction.Activate, PlatformKey.Enter, "ACTIVATE", GameplayBindingScope.Dock),
        new(GameplayAction.CancelJob, PlatformKey.C, "CANCEL JOB", GameplayBindingScope.Dock),
        new(GameplayAction.FocusBase, PlatformKey.Home, "BASE FOCUS", GameplayBindingScope.Global),
        new(GameplayAction.Formation, PlatformKey.Unknown, "FORMATION", GameplayBindingScope.Global),
        new(GameplayAction.Overlay, PlatformKey.F10, "SITUATION MAP", GameplayBindingScope.Global),
        new(GameplayAction.Minimap, PlatformKey.F11, "MINIMAP", GameplayBindingScope.Global),
        new(GameplayAction.Pause, PlatformKey.Space, "PAUSE", GameplayBindingScope.Global),
        new(GameplayAction.CorePlacement, PlatformKey.Unknown, "PLACE CORE", GameplayBindingScope.Global),
        new(GameplayAction.PowerPlacement, PlatformKey.Unknown, "PLACE POWER", GameplayBindingScope.Global),
        new(GameplayAction.ExtractorPlacement, PlatformKey.Unknown, "PLACE EXTRACTOR", GameplayBindingScope.Global),
        new(GameplayAction.StoragePlacement, PlatformKey.Unknown, "PLACE STORAGE / CTRL TEMPLATE", GameplayBindingScope.Global),
        new(GameplayAction.SmelterPlacement, PlatformKey.Unknown, "PLACE SMELTER / CTRL TEMPLATE", GameplayBindingScope.Global),
        new(GameplayAction.RotatePlacement, PlatformKey.Unknown, "ROTATE BUILDING", GameplayBindingScope.Global),
        new(GameplayAction.Demolish, PlatformKey.Delete, "DEMOLISH BUILDING", GameplayBindingScope.Global),
        new(GameplayAction.Attack, PlatformKey.Unknown, "ATTACK", GameplayBindingScope.Global),
        new(GameplayAction.AttackMove, PlatformKey.Unknown, "ATTACK MOVE", GameplayBindingScope.Global),
        new(GameplayAction.Stop, PlatformKey.Unknown, "STOP", GameplayBindingScope.Global),
        new(GameplayAction.Hold, PlatformKey.Unknown, "HOLD POSITION", GameplayBindingScope.Global),
        new(GameplayAction.Retreat, PlatformKey.Unknown, "RETREAT", GameplayBindingScope.Global),
        new(GameplayAction.FireMission, PlatformKey.Unknown, "FIRE MISSION", GameplayBindingScope.Global),
        new(GameplayAction.CancelFireMission, PlatformKey.Unknown, "CANCEL FIRE MISSION", GameplayBindingScope.Global),
        new(GameplayAction.RetreatToRecovery, PlatformKey.Unknown, "RETREAT TO RECOVERY", GameplayBindingScope.Global),
        new(GameplayAction.NextAlert, PlatformKey.Unknown, "NEXT ALERT", GameplayBindingScope.Global),
        new(GameplayAction.SlowerGame, PlatformKey.I, "SLOWER GAME", GameplayBindingScope.Global),
        new(GameplayAction.FasterGame, PlatformKey.O, "FASTER GAME", GameplayBindingScope.Global),
        new(GameplayAction.SightPreview, PlatformKey.G, "HOLD FOR SIGHT AND FIRE", GameplayBindingScope.Global),
        new(GameplayAction.ReverseMove, PlatformKey.X, "HOLD TO REVERSE", GameplayBindingScope.Global),
        new(GameplayAction.SuppressArea, PlatformKey.Unknown, "SUPPRESS AREA", GameplayBindingScope.Global),
        new(GameplayAction.FollowSelection, PlatformKey.J, "FOLLOW SELECTION", GameplayBindingScope.Global),
        new(GameplayAction.Protect, PlatformKey.Unknown, "PROTECT", GameplayBindingScope.Global),
        new(GameplayAction.Drone, PlatformKey.Unknown, "DRONE", GameplayBindingScope.Global),
        new(GameplayAction.AcknowledgeAlerts, PlatformKey.N, "ACKNOWLEDGE WARNINGS", GameplayBindingScope.Global),
        new(GameplayAction.ReducedInterface, PlatformKey.Z, "REDUCED INTERFACE", GameplayBindingScope.Global),
        new(GameplayAction.HideInterface, PlatformKey.V, "HIDE INTERFACE", GameplayBindingScope.Global)
    ];
    public static IReadOnlyList<GameplayBindingDefinition> Definitions { get; } = Array.AsReadOnly(DefinitionsArray);
    public static GameplayBindingRegistry Default { get; } = new(new());
    private readonly PlatformKey[] _keys = new PlatformKey[DefinitionsArray.Length];
    private readonly string[] _prompts = new string[DefinitionsArray.Length];
    private readonly Dictionary<string, string> _text = new(StringComparer.Ordinal);
    public string Text(string englishTemplate) => _text.TryGetValue(englishTemplate, out var text) ? text : englishTemplate;
    public string DockModesPrompt { get; }
    public string PanelsHelpPrompt { get; }
    public string TacticalPrompt { get; }
    public string DockNavigationPrompt { get; }
    public GameplayBindingRegistry(GameplayBindings bindings, RtsCameraBindings? camera = null)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(bindings.Overrides);
        for (int i = 0; i < _keys.Length; i++) _keys[i] = DefinitionsArray[i].DefaultKey;
        var seen = new HashSet<GameplayAction>();
        foreach (var item in bindings.Overrides)
        {
            if (!Enum.IsDefined(item.Action) || !seen.Add(item.Action)) throw new InvalidDataException("Unknown or duplicate gameplay action.");
            if (!IsAssignable(item.Key)) throw new InvalidDataException("Unknown, modifier, group, retired F3-F9 or developer key is reserved.");
            if (DefinitionsArray[(int)item.Action].Scope == GameplayBindingScope.Global && UsesCamera(camera, item.Key))
                throw new InvalidDataException("Gameplay binding conflicts with a saved camera key; change the gameplay key.");
            _keys[(int)item.Action] = item.Key;
        }
        // These defaults came later. A saved binding that already uses the key keeps it.
        foreach (GameplayAction added in new[] { GameplayAction.SlowerGame, GameplayAction.FasterGame, GameplayAction.SightPreview, GameplayAction.ReverseMove, GameplayAction.FollowSelection,
            GameplayAction.AcknowledgeAlerts, GameplayAction.ReducedInterface, GameplayAction.HideInterface })
            if (!seen.Contains(added) && bindings.Overrides.Any(item => item.Key == _keys[(int)added]))
                _keys[(int)added] = PlatformKey.Unknown;
        for (int i = 0; i < _keys.Length; i++)
        {
            for (int j = 0; j < i; j++)
                if (_keys[i] != PlatformKey.Unknown && _keys[i] == _keys[j]) throw new InvalidDataException($"{DefinitionsArray[i].Label} / conflicts with / {DefinitionsArray[j].Label}");
            // Legacy camera mappings win over conflicting default global shortcuts without rewriting the saved camera.
            bool blocked = DefinitionsArray[i].Scope == GameplayBindingScope.Global && UsesCamera(camera, _keys[i]);
            _prompts[i] = blocked ? "CAMERA KEY" : KeyLabel(_keys[i]);
            if (blocked) _keys[i] = PlatformKey.Unknown;
        }
        var substitutions = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < DefinitionsArray.Length; i++)
            if (DefinitionsArray[i].DefaultKey != PlatformKey.Unknown && DefinitionsArray[i].Action is not (GameplayAction.Decrease or GameplayAction.Increase or GameplayAction.PrimarySetting or GameplayAction.SecondarySetting or GameplayAction.CancelJob))
                substitutions.Add(KeyLabel(DefinitionsArray[i].DefaultKey), _prompts[i]);
        string pattern = @"\b(?:" + string.Join("|", substitutions.Keys.Select(Regex.Escape)) + @")\b";
        foreach (string template in GameplayPromptCatalog.English)
            _text.Add(template, Regex.Replace(template, pattern, match => substitutions[match.Value], RegexOptions.CultureInvariant));
        DockModesPrompt = string.Join(" ", _prompts.Take(7));
        PanelsHelpPrompt = string.Join("  ", DefinitionsArray.Take(7).Select(x => Prompt(x.Action) + " " + x.Label));
        TacticalPrompt = $"{Prompt(GameplayAction.Combat)} / {Prompt(GameplayAction.NextItem)} / {Prompt(GameplayAction.Activate)}";
        DockNavigationPrompt = $"{Prompt(GameplayAction.NextItem)} NEXT  {Prompt(GameplayAction.Activate)} ACT  {Prompt(GameplayAction.CancelJob)} CANCEL  {Prompt(GameplayAction.PrimarySetting)} PRIMARY  {Prompt(GameplayAction.SecondarySetting)} SECONDARY  {Prompt(GameplayAction.Decrease)}/{Prompt(GameplayAction.Increase)} ADJUST";
    }
    // Item order is shared by the existing tactical ring and keyboard activation.
    public static GameplayAction TacticalAction(int itemIndex) => itemIndex switch
    {
        0 => GameplayAction.Attack, 1 => GameplayAction.AttackMove,
        2 => GameplayAction.Stop, 3 => GameplayAction.Hold,
        4 => GameplayAction.Retreat, 5 => GameplayAction.FireMission,
        6 => GameplayAction.CancelFireMission, 7 => GameplayAction.RetreatToRecovery,
        11 => GameplayAction.SuppressArea,
        26 => GameplayAction.Protect,
        33 => GameplayAction.Drone,
        _ => throw new ArgumentOutOfRangeException(nameof(itemIndex))
    };
    /// <summary>The three engagement settings between the orders have no keys of their own.</summary>
    public static bool HasTacticalAction(int itemIndex) => itemIndex is >= 0 and < 8 or 11 or 26 or 33;
    public string TacticalShortcut(int itemIndex) => Key(TacticalAction(itemIndex)) == PlatformKey.Unknown
        ? TacticalPrompt : Prompt(TacticalAction(itemIndex));
    public PlatformKey Key(GameplayAction action) => _keys[(int)action];
    public string Prompt(GameplayAction action) => _prompts[(int)action];
    public static bool IsRetiredFunctionKey(PlatformKey key) => key is >= PlatformKey.F3 and <= PlatformKey.F9;
    public static bool IsAssignable(PlatformKey key) => !IsRetiredFunctionKey(key) && Enum.IsDefined(key) && key != PlatformKey.Unknown &&
        key is not (PlatformKey.LeftShift or PlatformKey.RightShift or PlatformKey.LeftControl or PlatformKey.RightControl or
        PlatformKey.F1 or PlatformKey.F2 or PlatformKey.F12 or PlatformKey.Escape) && key is not (>= PlatformKey.D0 and <= PlatformKey.D9);
    public static string KeyLabel(PlatformKey key) => key switch
    {
        PlatformKey.Unknown => "UNBOUND",
        PlatformKey.LeftControl or PlatformKey.RightControl => "CTRL",
        PlatformKey.LeftShift or PlatformKey.RightShift => "SHIFT",
        _ => key.ToString().ToUpperInvariant()
    };
    public static bool UsesCamera(RtsCameraBindings? b, PlatformKey key) => b is not null &&
        (b.PanForward == key || b.PanForwardAlternate == key || b.PanBackward == key || b.PanBackwardAlternate == key ||
        b.PanLeft == key || b.PanLeftAlternate == key || b.PanRight == key || b.PanRightAlternate == key ||
        b.RotateLeft == key || b.RotateRight == key || b.PitchUp == key || b.PitchDown == key);
}
