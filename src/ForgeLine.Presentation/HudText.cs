using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;

namespace ForgeLine.Presentation;

/// <summary>
/// Words of the battlefield interface. The read models carry fixed labels such as "PRODUCTION BLOCKED / NO INPUT",
/// and this turns them into a sentence for the player in the language of the system.
/// </summary>
internal static class HudText
{
    private const string Separator = " / ";
    private static readonly ResourceManager Resources = new("ForgeLine.Presentation.HudText", typeof(HudText).Assembly);
    private static readonly ConcurrentDictionary<string, string> States = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Table> Tables = new(StringComparer.Ordinal);

    internal static bool German => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";
    /// <summary>How large numbers are written: 6,315 or 6.315.</summary>
    internal static CultureInfo Numbers => German ? GermanNumbers : CultureInfo.InvariantCulture;
    private static readonly CultureInfo GermanNumbers = CultureInfo.GetCultureInfo("de");
    internal static ReadoutLanguage Language => German ? ReadoutLanguage.German : ReadoutLanguage.English;

    /// <summary>The words for a label, or the label itself if it has none.</summary>
    internal static string Get(string label) => Current.Words.GetValueOrDefault(label, label);

    /// <summary>Fills the words for a label. Numbers follow the language of the words.</summary>
    internal static string Format(string label, params ReadOnlySpan<object?> values) => string.Format(CultureInfo.GetCultureInfo(German ? "de-DE" : "en-US"), Get(label), values);

    /// <summary>The short words for the narrow fields of the action ring, or the usual ones. A soft hyphen shows where a word may break.</summary>
    internal static string Short(string label) => Current.Short.GetValueOrDefault(label) ?? Get(label);

    /// <summary>
    /// The words of a label in the menus. The menus keep their own list, because the same label can mean something else in a match.
    /// Numbers stand as # and the parts between " / " are looked up on their own. What has no words stays as it is.
    /// </summary>
    internal static string Menu(string label)
    {
        if (label.Length is 0 or > 400) return label;
        // Progress and typed text make new labels all the time.
        if (Current.Menu.Count > 512) Current.Menu.Clear();
        return Current.Menu.GetOrAdd(label, static label => MenuWords(label, Current));
    }

    private static string MenuWords(string label, Table table)
    {
        return Piece(label) ?? string.Join(Separator, label.Split(Separator).Select(part => Piece(part) ?? part));

        string? Piece(string part)
        {
            if (table.Words.TryGetValue("Menu." + part, out string? whole)) return whole;
            Span<char> buffer = stackalloc char[512];
            return part.Length + 5 <= MaximumPart && Fill(table.Lookup, "Menu." + part, buffer) is { IsEmpty: false } filled ? filled.ToString() : null;
        }
    }

    /// <summary>
    /// Writes a label and returns the used part of the buffer. A label without words of its own is read part by part:
    /// the first part, a colon, then the others with commas. A part can start with a number, and a part with empty words is left out.
    /// Numbers inside a part stand as # in the word list, so "HAVE 5/20" uses the words of "HAVE #/#".
    /// </summary>
    internal static ReadOnlySpan<char> Say(ReadOnlySpan<char> label, Span<char> buffer)
    {
        var words = Current.Lookup;
        if (words.TryGetValue(label, out string? whole)) return Copy(whole, buffer);
        int length = 0, parts = 0;
        Span<char> filled = stackalloc char[MaximumPart];
        if (Fill(words, label, filled) is { IsEmpty: false } sentence) return buffer[..Copy(sentence, buffer).Length];
        while (!label.IsEmpty)
        {
            int end = label.IndexOf(Separator);
            var part = end < 0 ? label : label[..end];
            label = end < 0 ? default : label[(end + Separator.Length)..];
            ReadOnlySpan<char> number = default;
            if (!words.TryGetValue(part, out string? text) && part.IndexOf(' ') is > 0 and int space &&
                IsNumber(part[..space]) && words.TryGetValue(part[(space + 1)..], out text))
                number = part[..(space + 1)];
            if (text?.Length == 0) continue;
            var spoken = text is null && Fill(words, part, filled) is { IsEmpty: false } template ? template : text ?? part;
            var output = buffer[length..];
            if (parts > 0) length += Copy(IsNumber(part) ? " / " : parts == 1 ? ": " : ", ", output).Length;
            length += Copy(number, buffer[length..]).Length;
            length += Copy(spoken, buffer[length..]).Length;
            parts++;
        }
        return buffer[..length];
    }

    /// <summary>The same for a narrow field of the action ring.</summary>
    internal static ReadOnlySpan<char> SayShort(ReadOnlySpan<char> label, Span<char> buffer) =>
        Current.ShortLookup.TryGetValue(label, out string? text) ? Copy(text, buffer) : Say(label, buffer);

    internal static string Say(string label)
    {
        var table = Current;
        if (table.Words.TryGetValue(label, out string? whole)) return whole;
        if (label.Length > 400) return label;
        // Labels with numbers in them are new all the time.
        if (table.Spoken.Count > 512) table.Spoken.Clear();
        return table.Spoken.GetOrAdd(label, static label => { Span<char> buffer = stackalloc char[512]; return Say(label, buffer).ToString(); });
    }

    /// <summary>The name of a state from the simulation, such as "NoInput". A state without words is written as separate words.</summary>
    internal static string State(string name)
    {
        if (Current.Words.TryGetValue(name, out string? text)) return text;
        return States.GetOrAdd(name, static name => name.Any(char.IsLower)
            ? string.Concat(name.Select((letter, i) => i > 0 && char.IsUpper(letter) && char.IsLower(name[i - 1]) ? " " + char.ToLowerInvariant(letter) : letter.ToString()))
            : name);
    }

    internal static IEnumerable<string> Labels => Current.Words.Keys;

    private const int MaximumPart = 160;

    /// <summary>The words of a label with numbers in it, with these numbers in their places. Empty if there are none.</summary>
    private static ReadOnlySpan<char> Fill(in Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> words, ReadOnlySpan<char> part, Span<char> buffer)
    {
        if (part.Length > MaximumPart) return default;
        Span<char> pattern = stackalloc char[MaximumPart];
        Span<Range> numbers = stackalloc Range[8];
        int length = 0, count = 0;
        for (int i = 0; i < part.Length;)
        {
            if (!char.IsAsciiDigit(part[i])) { pattern[length++] = part[i++]; continue; }
            int start = i;
            while (i < part.Length && (char.IsAsciiDigit(part[i]) || part[i] is '.' or ',' && i + 1 < part.Length && char.IsAsciiDigit(part[i + 1]))) i++;
            if (count == numbers.Length) return default;
            numbers[count++] = start..i;
            pattern[length++] = '#';
        }
        if (count == 0 || !words.TryGetValue(pattern[..length], out string? text)) return default;
        int written = 0, next = 0;
        foreach (char letter in text)
        {
            if (letter == '#' && next < count) written += Copy(part[numbers[next++]], buffer[written..]).Length;
            else if (written < buffer.Length) buffer[written++] = letter;
        }
        return buffer[..written];
    }

    private static bool IsNumber(ReadOnlySpan<char> text)
    {
        foreach (char letter in text) if (!char.IsAsciiDigit(letter) && letter is not ('.' or ',')) return false;
        return true;
    }

    private static ReadOnlySpan<char> Copy(ReadOnlySpan<char> text, Span<char> buffer)
    {
        int length = Math.Min(text.Length, buffer.Length);
        text[..length].CopyTo(buffer);
        return buffer[..length];
    }

    private static Table Current => Tables.GetOrAdd(German ? "de" : "", static name =>
    {
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo(name) })
            if (Resources.GetResourceSet(culture, true, false) is { } set)
                foreach (System.Collections.DictionaryEntry entry in set) words[(string)entry.Key] = (string?)entry.Value ?? "";
        return new(words, words.GetAlternateLookup<ReadOnlySpan<char>>(), words.Where(static word => word.Key.StartsWith("Ring.", StringComparison.Ordinal))
            .ToDictionary(static word => word.Key["Ring.".Length..], static word => word.Value, StringComparer.OrdinalIgnoreCase));
    });

    private sealed record Table(Dictionary<string, string> Words, Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup, Dictionary<string, string> Short)
    {
        public ConcurrentDictionary<string, string> Menu { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, string> Spoken { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> ShortLookup { get; } = Short.GetAlternateLookup<ReadOnlySpan<char>>();
    }
}
