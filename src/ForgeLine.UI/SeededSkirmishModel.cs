using System.Globalization;
using System.Resources;
using ForgeLine.Game;
using ForgeLine.Presentation;

namespace ForgeLine.UI;

public enum SkirmishMapKind { Authored, Generated, Places }
public enum SeededSkirmishState { Draft, Generating, Verifying, Cancelling, Ready, Failed }
public readonly record struct SeededSkirmishIdentity(int GeneratorVersion, string GameplaySha256, string VisualSha256);

public static class SeededSkirmishText
{
    private static readonly ResourceManager Resources = new("ForgeLine.UI.SeededSkirmishText", typeof(SeededSkirmishText).Assembly);
    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
}

/// <summary>Frontend draft and copied qualification identity. No runtime or generation ownership.</summary>
public sealed class SeededSkirmishModel
{
    public const int MaximumSeedLength = 22;
    public const int MaximumFavorites = 10;
    private readonly SkirmishMachine _machine;
    public SeededSkirmishModel(SkirmishMachine? machine = null) => _machine = machine ?? SkirmishMachine.Current;
    private bool _rejectedSeed;
    public string SeedText { get; private set; } = "17";
    public SeededSkirmishOptions Options { get; private set; } = new();
    public int SizeInChunks => Options.SizeInChunks;
    public bool CanShrink => SizeInChunks > SeededSkirmishOptions.Sizes[0];
    public bool CanGrow => SizeInChunks < SeededSkirmishOptions.Sizes[^1];
    /// <summary>What the selected size needs, if this computer has less than recommended. Otherwise null.</summary>
    public string? SizeAdvice => _machine.AdviceFor(SizeInChunks);
    public SeededSkirmishProfile Profile => Options.Profile;
    public SeededSkirmishClimate Climate => Options.Climate;
    public SeededSkirmishWater Water => Options.Water;
    public int Players { get; } = 2;
    public SeededSkirmishState State { get; private set; }
    public SeededSkirmishIdentity? Identity { get; private set; }
    public string Feedback { get; private set; } = string.Empty;
    /// <summary>The picture of the validated map. It disappears with every other choice.</summary>
    public MapPreviewPicture? Preview { get; private set; }
    public string FavoriteName { get; private set; } = string.Empty;
    public IReadOnlyList<SkirmishFavorite> Favorites => _favorites;
    /// <summary>The saved map that is chosen now, or null.</summary>
    public SkirmishFavorite? Favorite => _favorites.Find(favorite => favorite.Seed == SeedText && favorite.Options == Options);
    private readonly List<SkirmishFavorite> _favorites = [];
    public bool Busy => State is SeededSkirmishState.Generating or SeededSkirmishState.Verifying or SeededSkirmishState.Cancelling;
    public bool Ready => State == SeededSkirmishState.Ready && Identity.HasValue;

    public static bool TryParseSeed(string? text, out ulong seed)
    {
        seed = 0;
        if (string.IsNullOrEmpty(text) || text.Length > MaximumSeedLength) return false;
        bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        ReadOnlySpan<char> digits = hex ? text.AsSpan(2) : text.AsSpan();
        if (digits.IsEmpty || hex && digits.Length > 16 || !hex && digits.Length > 20) return false;
        foreach (char digit in digits)
            if (!(digit is >= '0' and <= '9' || hex && digit is >= 'a' and <= 'f' or >= 'A' and <= 'F')) return false;
        return ulong.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out seed);
    }

    public void SetSeedText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Busy) return;
        if (text.Length > MaximumSeedLength) { Invalidate(); _rejectedSeed = true; Feedback = SeededSkirmishText.Get("SeedError"); return; }
        _rejectedSeed = false;
        SeedText = text;
        Invalidate();
        if (!TryParseSeed(text, out _)) Feedback = SeededSkirmishText.Get("SeedError");
    }
    public void AdjustSize(int direction)
    {
        if (direction == 0) return;
        var sizes = SeededSkirmishOptions.Sizes;
        int at = 0;
        while (sizes[at] != SizeInChunks) at++;
        Choose(Options with { SizeInChunks = sizes[Math.Clamp(at + Math.Sign(direction), 0, sizes.Count - 1)] });
    }
    public void AdjustProfile(int direction) => Choose(Options with { Profile = Next(Options.Profile, direction) });
    public void AdjustClimate(int direction) => Choose(Options with { Climate = Next(Options.Climate, direction) });
    public void AdjustWater(int direction) => Choose(Options with { Water = Next(Options.Water, direction) });
    public void AdjustSettlements(int direction) { if (Options.HasSettlements) Choose(Options with { Settlements = Next(Options.Settlements, direction) }); }
    public void AdjustForest(int direction) => Choose(Options with { Forest = Next(Options.Forest, direction) });
    public void AdjustHills(int direction) => Choose(Options with { Hills = Next(Options.Hills, direction) });
    public void AdjustStarts(int direction) { if (Options.ChoosesStarts) Choose(Options with { Starts = Next(Options.Starts, direction) }); }

    /// <summary>From own choices the first step leads to the first or the last preset.</summary>
    public void AdjustPreset(int direction)
    {
        if (direction == 0) return;
        var presets = SeededSkirmishOptions.Presets;
        int at = direction > 0 ? -1 : presets.Count;
        for (int i = 0; i < presets.Count; i++) if (presets[i].Options == Options) at = i;
        Choose(presets[(at + Math.Sign(direction) + presets.Count) % presets.Count].Options);
    }

    /// <summary>Another combination of all choices. Sizes that this computer is too small for or that take long to load stay out.</summary>
    public void ChooseRandom(Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        int[] sizes = [.. SeededSkirmishOptions.Sizes.Where(size => size <= 16 && _machine.AdviceFor(size) is null)];
        SeededSkirmishOptions next;
        do
        {
            next = new()
            {
                SizeInChunks = sizes.Length == 0 ? SeededSkirmishOptions.Sizes[0] : sizes[random.Next(sizes.Length)],
                Profile = Any<SeededSkirmishProfile>(), Settlements = Any<SeededSkirmishSettlements>(), Climate = Any<SeededSkirmishClimate>(),
                Forest = Any<SeededSkirmishForest>(), Hills = Any<SeededSkirmishHills>(), Water = Any<SeededSkirmishWater>(), Starts = Any<SeededSkirmishStarts>()
            };
        }
        while (next == Options);
        Choose(next);
        SetSeedText(((ulong)random.NextInt64()).ToString(CultureInfo.InvariantCulture));

        T Any<T>() where T : struct, Enum { var values = Enum.GetValues<T>(); return values[random.Next(values.Length)]; }
    }

    /// <summary>Takes over a complete choice, for example the last one of the previous session.</summary>
    public void Restore(string seed, SeededSkirmishOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (Busy || !options.IsValid || !TryParseSeed(seed, out _)) return;
        Take(options);
        SetSeedText(seed);
    }

    public void RestoreFavorites(IEnumerable<SkirmishFavorite> favorites)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        _favorites.Clear();
        foreach (var favorite in favorites)
            if (favorite.IsValid && _favorites.Count < MaximumFavorites && !_favorites.Exists(other => SameName(other.Name, favorite.Name))) _favorites.Add(favorite);
    }

    public void SetFavoriteName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Busy) return;
        FavoriteName = new([.. name.Where(SkirmishFavorite.IsNameCharacter).Take(SkirmishFavorite.MaximumNameLength)]);
    }

    /// <summary>Goes to the next saved map and takes over its seed and its choices.</summary>
    public void AdjustFavorite(int direction)
    {
        if (Busy || direction == 0 || _favorites.Count == 0) return;
        int at = _favorites.FindIndex(favorite => favorite == Favorite);
        if (at < 0) at = direction > 0 ? -1 : _favorites.Count;
        var next = _favorites[(at + Math.Sign(direction) + _favorites.Count) % _favorites.Count];
        Restore(next.Seed, next.Options);
        FavoriteName = next.Name;
    }

    /// <summary>Saves the present choice under the typed name, or under one made of the landscape and the seed. A known name is replaced.</summary>
    public bool SaveFavorite()
    {
        if (Busy) return false;
        if (_rejectedSeed || !TryParseSeed(SeedText, out _)) { Notify(SeededSkirmishText.Get("SeedError")); return false; }
        string name = FavoriteName.Trim();
        if (name.Length == 0)
        {
            string kind = SeededSkirmishText.Get(Options.Preset ?? Profile.ToString());
            name = new string([.. $"{kind} {SeedText}".Where(SkirmishFavorite.IsNameCharacter).Take(SkirmishFavorite.MaximumNameLength)]).Trim();
        }
        int at = _favorites.FindIndex(favorite => SameName(favorite.Name, name));
        if (at < 0 && _favorites.Count >= MaximumFavorites) { Notify(SeededSkirmishText.Get("FavoritesFull")); return false; }
        var saved = new SkirmishFavorite(name, SeedText, Options);
        // The same map under a new name is the old entry with that name.
        _favorites.RemoveAll(favorite => favorite.Seed == saved.Seed && favorite.Options == saved.Options || SameName(favorite.Name, name));
        _favorites.Insert(at < 0 ? _favorites.Count : Math.Min(at, _favorites.Count), saved);
        FavoriteName = name;
        Notify(SeededSkirmishText.Get("FavoriteSaved"));
        return true;
    }

    public bool RemoveFavorite()
    {
        if (Busy || Favorite is not { } favorite) return false;
        _favorites.Remove(favorite);
        FavoriteName = string.Empty;
        Notify(SeededSkirmishText.Get("FavoriteRemoved"));
        return true;
    }

    public bool TryCreateRecipe(out GeneratedMapRecipe? recipe)
    {
        recipe = _rejectedSeed || !TryParseSeed(SeedText, out ulong seed) ? null : Options.CreateRecipe(seed);
        return recipe is not null;
    }

    // Whoever changes an old favorite gets a new map anyway, and that one has resource fields.
    private void Choose(SeededSkirmishOptions options) => Take(options with { OldDeposits = false });

    private void Take(SeededSkirmishOptions options)
    {
        if (Busy || options == Options) return;
        Options = options;
        Invalidate();
    }

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static T Next<T>(T value, int direction) where T : struct, Enum
    {
        var values = Enum.GetValues<T>();
        return values[(Array.IndexOf(values, value) + Math.Sign(direction) + values.Length) % values.Length];
    }
    public void Begin() { State = SeededSkirmishState.Generating; Identity = null; Preview = null; Feedback = string.Empty; }
    public void Verifying() { if (Busy && State != SeededSkirmishState.Cancelling) State = SeededSkirmishState.Verifying; }
    public void Cancel() { if (Busy) State = SeededSkirmishState.Cancelling; }
    public void Complete(SeededSkirmishIdentity identity, MapPreviewPicture? preview = null) { Identity = identity; Preview = preview; State = SeededSkirmishState.Ready; Feedback = string.Empty; }
    public void Fail(string message) { Identity = null; Preview = null; State = SeededSkirmishState.Failed; Feedback = message; }
    public void Invalidate() { State = SeededSkirmishState.Draft; Identity = null; Preview = null; Feedback = string.Empty; }
    public void Notify(string message) => Feedback = message;
}
