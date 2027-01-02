using System.Buffers.Binary;
using System.Security.Cryptography;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Platform;
using ForgeLine.Platform.Windows;
using ForgeLine.Presentation;
using ForgeLine.UI;

namespace ForgeLine.Client;

internal interface ISeedClipboard
{
    bool Copy(string value);
    bool Paste(out string value);
}
internal sealed class WindowsSeedClipboard(nint owner) : ISeedClipboard
{
    public bool Copy(string value) => WindowsClipboard.TryWrite(owner, value);
    public bool Paste(out string value) => WindowsClipboard.TryRead(owner, out value);
}
internal sealed class PreparedGeneratedMap(GeneratedMapPackage package, MapPreviewPicture preview) : IDisposable
{
    internal MapPreviewPicture Preview { get; } = preview;
    internal GeneratedMapPackage Package { get; } = package;
    public void Dispose() { } // Immutable managed data; the coordinator still owns transfer/cancellation.
}

/// <summary>Window-owner input and copied progress; one existing construction coordinator owns preparation.</summary>
internal sealed class NewGameSelectionController : IDisposable
{
    private readonly NewGameModel _model;
    private readonly ClientGeneratedMapStore _maps;
    private readonly ISeedClipboard _clipboard;
    private readonly SkirmishSettingsStore? _settings;
    private readonly Func<GeneratedMapRecipe, Action, CancellationToken, GeneratedMapPackage>? _prepare;
    private ClientSessionLoadingCoordinator<PreparedGeneratedMap>? _worker;
    private GeneratedMapPackage? _prepared;
    private GeneratedMapRecipe? _recipe;
    internal bool SelectAll { get => _model.SeedSelectAll; private set => _model.SeedSelectAll = value; }
    internal bool ConsumedBack { get; private set; }
    internal bool Busy => _worker is not null;
    internal bool PreparationFinished => _worker?.Completed == true;

    internal NewGameSelectionController(NewGameModel model, ClientGeneratedMapStore maps, ISeedClipboard clipboard,
        Func<GeneratedMapRecipe, Action, CancellationToken, GeneratedMapPackage>? prepare = null, SkirmishSettingsStore? settings = null)
    {
        _model = model; _maps = maps; _clipboard = clipboard; _prepare = prepare; _settings = settings;
        if (_settings?.Load() is { } saved)
        {
            model.Generated.RestoreFavorites(saved.Favorites);
            // The first look at the menu in a session shows the last choice. Later the model still has the present one.
            if (saved.Last is { } last && model.Generated.State == SeededSkirmishState.Draft && model.Generated.Options == new SeededSkirmishOptions()) model.Generated.Restore(last.Seed, last.Options);
        }
        if (model.Generated.Ready) model.Generated.Invalidate();
    }
    internal void Poll()
    {
        if (_worker is null) return;
        if (_worker.Progress.Phase == ClientSessionLoadPhase.HashVerification) _model.Generated.Verifying();
        if (!_worker.Completed) return;
        if (_worker.CancellationRequested)
        {
            _model.Generated.Invalidate();
            _model.Generated.Notify(SeededSkirmishText.Get("Cancelled"));
        }
        else if (_worker.Failure is { } failure)
        {
            Console.Error.WriteLine("[map:preparation-failed] " + failure);
            string reason = failure.InnerException?.Message ?? string.Empty;
            bool map = reason.StartsWith("Generated map qualification failed", StringComparison.Ordinal) || reason.StartsWith("Generated map failed", StringComparison.Ordinal) ||
                reason.StartsWith("Operational geography validation failed", StringComparison.Ordinal);
            _model.Generated.Fail(SeededSkirmishText.Get(map ? AdviceFor(reason, _model.Generated.Options) : "PreparationError"));
        }
        else if (_worker.TryTake(out var result))
        {
            using (result)
            {
                _prepared = result!.Package;
                var manifest = _prepared.Manifest;
                if (manifest.Recipe != _recipe)
                {
                    _prepared = null;
                    _model.Generated.Fail(SeededSkirmishText.Get("PreparationError"));
                }
                else _model.Generated.Complete(new(manifest.Recipe.GeneratorVersion, manifest.GameplaySha256, manifest.VisualSha256), result.Preview);
            }
        }
        _worker.Dispose(); _worker = null;
    }

    internal ClientSessionRequest? Handle(InputState input, FrontendLayout layout, bool enter, bool escape, bool pointerPressed)
    {
        bool wasPreparing = Busy;
        Poll();
        _model.VisibleCapacity = layout.Geometry.VisibleDetailRows;
        ConsumedBack = false;
        // Publish readiness/hash before a new input action may start a session.
        if (wasPreparing && !Busy) return null;
        enter |= input.WasKeyPressed(PlatformKey.Enter);
        escape |= input.WasKeyPressed(PlatformKey.Escape);
        ConsumedBack = false;
        _model.VisibleCapacity = layout.Geometry.VisibleDetailRows;
        bool generated = _model.MapKind == SkirmishMapKind.Generated, authored = _model.MapKind == SkirmishMapKind.Authored;
        bool secondary = pointerPressed && input.HasPointerPosition && FrontendHitTesting.SecondaryAction(input.PointerPosition.X, input.PointerPosition.Y, layout);
        if (Busy)
        {
            if (escape || secondary) { _worker!.Cancel(); _model.Generated.Cancel(); ConsumedBack = true; }
            return null;
        }
        if (input.FocusLostThisFrame) return null;
        bool tab = input.WasKeyPressed(PlatformKey.Tab);
        if (tab) { _model.MoveFocus(input.IsKeyDown(PlatformKey.LeftShift) || input.IsKeyDown(PlatformKey.RightShift) ? -1 : 1); SelectAll = true; }
        if (!authored)
        {
            if (input.WasKeyPressed(PlatformKey.Up) || input.WheelDelta > 0) { _model.MoveFocus(-1); SelectAll = true; }
            if (input.WasKeyPressed(PlatformKey.Down) || input.WheelDelta < 0) { _model.MoveFocus(1); SelectAll = true; }
        }
        else
        {
            if (input.WasKeyPressed(PlatformKey.Up)) _model.MoveScenario(-1);
            if (input.WasKeyPressed(PlatformKey.Down)) _model.MoveScenario(1);
        }
        if (generated && pointerPressed && input.HasPointerPosition)
            for (int group = 0; group < NewGameModel.Groups.Count; group++)
                if (layout.Geometry.SettingsTab(group).Contains(input.PointerPosition.X, input.PointerPosition.Y))
                { _model.FocusGroup(group); SelectAll = true; return null; }
        int direction = input.WasKeyPressed(PlatformKey.Left) ? -1 : input.WasKeyPressed(PlatformKey.Right) ? 1 : 0;
        if (direction != 0) Adjust(direction);
        if (pointerPressed && input.HasPointerPosition &&
            FrontendHitTesting.DetailRow(input.PointerPosition.X, input.PointerPosition.Y, layout, _model.RowCount) is { } row)
        {
            _model.FocusRow(row + _model.VisibleStart); SelectAll = true;
            int adjust = layout.Geometry.Decrease(row).Contains(input.PointerPosition.X, input.PointerPosition.Y) ? -1 : 1;
            if (_model.FocusedRow == _model.MapKindRow || _model.MapKind == SkirmishMapKind.Places && _model.FocusedRow <= NewGameModel.PlaceClimateRow || _model.FocusedRow == _model.DaylightRow || _model.FocusedRow == _model.CommanderRow || _model.FocusedRow == _model.MatchTypeRow || generated && _model.FocusedRow is >= NewGameModel.FirstChoiceRow and <= NewGameModel.LastChoiceRow or NewGameModel.FavoriteRow && generated) Adjust(adjust);
            else if (authored && _model.FocusedRow == 0) _model.MoveScenario(adjust);
            else if (!generated && _model.FocusedRow == _model.SeedRow &&
                (layout.Geometry.Decrease(row).Contains(input.PointerPosition.X, input.PointerPosition.Y) ||
                 layout.Geometry.Increase(row).Contains(input.PointerPosition.X, input.PointerPosition.Y))) Adjust(adjust);
            else if (generated && IsAction(_model.FocusedRow)) Action(_model.FocusedRow);
        }
        generated = _model.MapKind == SkirmishMapKind.Generated;
        if (generated)
        {
            if (input.WasKeyPressedWithControl(PlatformKey.A)) { _model.FocusRow(1); SelectAll = true; }
            if (input.WasKeyPressedWithControl(PlatformKey.C)) Action(NewGameModel.CopyRow);
            if (input.WasKeyPressedWithControl(PlatformKey.V)) { _model.FocusRow(1); Action(NewGameModel.PasteRow); }
            if (_model.FocusedRow == NewGameModel.FavoriteNameRow)
            {
                if (input.WasKeyPressed(PlatformKey.Delete)) _model.Generated.SetFavoriteName(string.Empty);
                foreach (char character in input.TextInput) _model.Generated.SetFavoriteName(Typed(_model.Generated.FavoriteName, character));
            }
            if (_model.FocusedRow == 1)
            {
                if (input.WasKeyPressed(PlatformKey.Delete)) _model.Generated.SetSeedText(string.Empty);
                foreach (char character in input.TextInput)
                    if (character == '\b' || !char.IsControl(character)) _model.Generated.SetSeedText(Typed(_model.Generated.SeedText, character));
            }
        }
        bool primary = pointerPressed && input.HasPointerPosition && FrontendHitTesting.PrimaryAction(input.PointerPosition.X, input.PointerPosition.Y, layout);
        if (enter && _model.FocusedRow == _model.MapKindRow) { Adjust(1); return null; }
        if (enter && generated && IsAction(_model.FocusedRow)) { Action(_model.FocusedRow); return null; }
        return enter || primary ? Primary() : null;
    }

    private void Adjust(int direction)
    {
        if (_model.FocusedRow == _model.MapKindRow)
        {
            _model.MoveMapKind(direction);
            SelectAll = true;
        }
        else if (_model.FocusedRow == _model.DaylightRow) _model.AdjustDaylight(direction);
        else if (_model.FocusedRow == _model.CommanderRow) _model.AdjustCommander(direction);
        else if (_model.FocusedRow == _model.MatchTypeRow) _model.AdjustMatchType(direction);
        else if (_model.MapKind == SkirmishMapKind.Places && _model.FocusedRow == NewGameModel.PlaceRow) _model.MovePlace(direction);
        else if (_model.MapKind == SkirmishMapKind.Places && _model.FocusedRow == NewGameModel.PlaceClimateRow) _model.AdjustPlaceClimate(direction);
        else if (_model.MapKind != SkirmishMapKind.Generated)
        {
            ulong seed = _model.Configuration.Seed;
            _model.SetSeed(direction < 0 ? seed == 0 ? 0 : seed - 1 : seed == ulong.MaxValue ? seed : seed + 1);
        }
        else
        {
            var draft = _model.Generated;
            switch (_model.FocusedRow)
            {
                case NewGameModel.PresetRow: draft.AdjustPreset(direction); break;
                case NewGameModel.SizeRow: draft.AdjustSize(direction); break;
                case NewGameModel.ProfileRow: draft.AdjustProfile(direction); break;
                case NewGameModel.SettlementsRow: draft.AdjustSettlements(direction); break;
                case NewGameModel.ClimateRow: draft.AdjustClimate(direction); break;
                case NewGameModel.ForestRow: draft.AdjustForest(direction); break;
                case NewGameModel.HillsRow: draft.AdjustHills(direction); break;
                case NewGameModel.WaterRow: draft.AdjustWater(direction); break;
                case NewGameModel.StartsRow: draft.AdjustStarts(direction); break;
                case NewGameModel.FavoriteRow: draft.AdjustFavorite(direction); break;
            }
        }
    }
    private static bool IsAction(int row) => row is NewGameModel.RandomizeRow or NewGameModel.RandomCombinationRow or NewGameModel.SaveFavoriteRow or
        NewGameModel.RemoveFavoriteRow or NewGameModel.CopyRow or NewGameModel.PasteRow;

    private string Typed(string text, char character)
    {
        if (character == '\b') text = SelectAll || text.Length == 0 ? string.Empty : text[..^1];
        else if (!char.IsControl(character)) text = (SelectAll ? string.Empty : text) + character;
        else return text;
        SelectAll = false;
        return text;
    }

    /// <summary>The key of the text that names the choice which most likely stands in the way.</summary>
    internal static string AdviceFor(string reason, SeededSkirmishOptions options)
    {
        // The country and the bases were good, and only the settlements made the ways unequal.
        if (!reason.StartsWith("Generated map qualification", StringComparison.Ordinal) && options.HasSettlements)
            return options.Settlements == SeededSkirmishSettlements.FewSettlements ? "ChangeProfile" : "ChangeSettlements";
        if (reason.Contains("PlacementExhausted", StringComparison.Ordinal) && options.Hills == SeededSkirmishHills.HighHills) return "ChangeHills";
        if (options.Water is SeededSkirmishWater.OneRiver or SeededSkirmishWater.TwoRivers) return "ChangeWater";
        if (options.ChoosesStarts && options.Starts != SeededSkirmishStarts.OppositeStarts) return "ChangeStarts";
        return options.Hills == SeededSkirmishHills.HighHills ? "ChangeHills" : "QualificationError";
    }

    private void SaveSettings() => _settings?.Save(new(new(_model.Generated.SeedText, _model.Generated.Options), _model.Generated.Favorites));

    private void Action(int row)
    {
        if (row == NewGameModel.RandomCombinationRow)
            _model.Generated.ChooseRandom(new Random(BinaryPrimitives.ReadInt32LittleEndian(RandomNumberGenerator.GetBytes(4))));
        if (row == NewGameModel.SaveFavoriteRow && _model.Generated.SaveFavorite()) SaveSettings();
        if (row == NewGameModel.RemoveFavoriteRow && _model.Generated.RemoveFavorite()) SaveSettings();
        if (row == NewGameModel.RandomizeRow)
        {
            ulong seed = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));
            _model.Generated.SetSeedText(seed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (row == NewGameModel.CopyRow) _model.Generated.Notify(SeededSkirmishText.Get(_clipboard.Copy(_model.Generated.SeedText) ? "Copied" : "ClipboardError"));
        if (row == NewGameModel.PasteRow)
        {
            if (_clipboard.Paste(out string value)) _model.Generated.SetSeedText(value.Trim());
            else { _model.Generated.SetSeedText(string.Empty); _model.Generated.Notify(SeededSkirmishText.Get("ClipboardError")); }
            SelectAll = true;
        }
    }
    private OpponentCommanderId Commander(ulong seed) => _model.Configuration.Commander ?? OpponentCommanders.Draw(seed);

    internal ClientSessionRequest? Primary()
    {
        if (Busy) return null;
        if (_model.MapKind != SkirmishMapKind.Generated)
            return _model.CanStartSelectedScenario ? ClientSessionRequest.NewGame(_model.Configuration.Seed, _model.MapKind == SkirmishMapKind.Places ? _model.SelectedClimate!.Value.Key : _model.SelectedScenario.Key) with
                { Daylight = _model.Configuration.Daylight, Commander = Commander(_model.Configuration.Seed), PointGoal = _model.Configuration.PointGoal, HoldTheLine = _model.Configuration.HoldTheLine } : null;
        if (!_model.Generated.TryCreateRecipe(out var recipe)) { _model.Generated.Notify(SeededSkirmishText.Get("SeedError")); return null; }
        if (_model.Generated.Ready && _prepared is not null && _recipe == recipe)
            return ClientSessionRequest.NewGame(recipe!.Terrain.Generation.Seed, _prepared.CompositionKey) with
            { Identity = _prepared.CreateComposition().Identity, GeneratedManifestSha256 = _prepared.ManifestSha256,
                Daylight = _model.Configuration.Daylight, Commander = Commander(recipe.Terrain.Generation.Seed), PointGoal = _model.Configuration.PointGoal, HoldTheLine = _model.Configuration.HoldTheLine };
        _recipe = recipe; _prepared = null;
        SaveSettings();
        _model.Generated.Begin();
        _worker = new((token, report) =>
        {
            report(new(ClientSessionLoadPhase.ScenarioAssembly));
            var package = (_prepare ?? _maps.Prepare)(recipe!, () => report(new(ClientSessionLoadPhase.HashVerification)), token);
            token.ThrowIfCancellationRequested();
            return new PreparedGeneratedMap(package, GeneratedMapPreview.Create(package, token, _maps.Assets));
        });
        return null;
    }
    public void Dispose() { _worker?.Dispose(); _worker = null; _prepared = null; }
}
