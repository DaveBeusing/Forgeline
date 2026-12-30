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
    internal static ReadoutLanguage Language => German ? ReadoutLanguage.German : ReadoutLanguage.English;

    /// <summary>The words for a label, or the label itself if it has none.</summary>
    internal static string Get(string label) => Current.Words.GetValueOrDefault(label, label);

    /// <summary>Fills the words for a label. Numbers follow the language of the words.</summary>
    internal static string Format(string label, params ReadOnlySpan<object?> values) => string.Format(CultureInfo.GetCultureInfo(German ? "de-DE" : "en-US"), Get(label), values);

    /// <summary>
    /// Writes a label and returns the used part of the buffer. A label without words of its own is read part by part:
    /// the first part, a colon, then the others with commas. A part can start with a number, and a part with empty words is left out.
    /// </summary>
    internal static ReadOnlySpan<char> Say(ReadOnlySpan<char> label, Span<char> buffer)
    {
        var words = Current.Lookup;
        if (words.TryGetValue(label, out string? whole)) return Copy(whole, buffer);
        int length = 0, parts = 0;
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
            var output = buffer[length..];
            if (parts > 0) length += Copy(parts == 1 ? ": " : ", ", output).Length;
            length += Copy(number, buffer[length..]).Length;
            length += Copy(text ?? part, buffer[length..]).Length;
            parts++;
        }
        return buffer[..length];
    }

    internal static string Say(string label)
    {
        if (Current.Words.TryGetValue(label, out string? whole)) return whole;
        Span<char> buffer = stackalloc char[512];
        return label.Length > 400 ? label : Say(label, buffer).ToString();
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

    private static bool IsNumber(ReadOnlySpan<char> text)
    {
        foreach (char letter in text) if (!char.IsAsciiDigit(letter)) return false;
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
        return new(words, words.GetAlternateLookup<ReadOnlySpan<char>>());
    });

    private sealed record Table(Dictionary<string, string> Words, Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup);
}
