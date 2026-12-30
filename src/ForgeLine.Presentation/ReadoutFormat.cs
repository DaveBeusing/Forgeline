using System.Globalization;

namespace ForgeLine.Presentation;

public enum ReadoutLanguage { English, German }

/// <summary>One way to write every number of the interface. All methods fill a caller buffer and return the used length, or 0 if it is too short.</summary>
public static class ReadoutFormat
{
    private static readonly NumberFormatInfo s_english = new() { NumberGroupSeparator = ",", NumberDecimalSeparator = ".", NegativeSign = "-" };
    private static readonly NumberFormatInfo s_german = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = ",", NegativeSign = "-" };

    /// <summary>Full amount with thousands: 17,840 or 17.840.</summary>
    public static int Amount(Span<char> target, double value, int decimals = 0, ReadoutLanguage language = ReadoutLanguage.English)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 2);
        return Write(target, value, decimals switch { 0 => "N0", 1 => "N1", _ => "N2" }, "", language);
    }

    /// <summary>Amount for narrow fields: 9840, 17.8K, 2.4M.</summary>
    public static int ShortAmount(Span<char> target, double value, ReadoutLanguage language = ReadoutLanguage.English) => Math.Abs(value) switch
    {
        >= 1e12 => Write(target, value, "0.#E0", "", language),
        >= 1e9 => Write(target, value / 1e9, "F1", "B", language),
        >= 1e6 => Write(target, value / 1e6, "F1", "M", language),
        >= 1e4 => Write(target, value / 1e3, "F1", "K", language),
        _ => Write(target, value, "F0", "", language)
    };

    /// <summary>Share from 0 to 1: 82% or 82 %.</summary>
    public static int Percent(Span<char> target, double share, ReadoutLanguage language = ReadoutLanguage.English) =>
        Write(target, share * 100, "F0", language == ReadoutLanguage.German ? " %" : "%", language);

    /// <summary>Whole tens below one kilometer, then kilometers with two decimals: 850 m, 1.24 km.</summary>
    public static int Distance(Span<char> target, double meters, ReadoutLanguage language = ReadoutLanguage.English)
    {
        double tens = Math.Round(meters / 10, MidpointRounding.AwayFromZero) * 10;
        return Math.Abs(tens) < 1000 ? Write(target, tens, "F0", " m", language) : Write(target, meters / 1000, "F2", " km", language);
    }

    /// <summary>Game time, the same in all languages: 00:42:17.</summary>
    public static int Clock(Span<char> target, TimeSpan time)
    {
        long seconds = Math.Max(0, (long)time.TotalSeconds);
        // An interpolated string would box every number until the runtime has optimized it, and this runs in every frame.
        if (!(seconds / 3600).TryFormat(target, out int hours, "00", CultureInfo.InvariantCulture) || target.Length < hours + 6) return 0;
        Pair(target[hours..], seconds / 60 % 60);
        Pair(target[(hours + 3)..], seconds % 60);
        return hours + 6;

        static void Pair(Span<char> part, long value) => (part[0], part[1], part[2]) = (':', (char)('0' + value / 10), (char)('0' + value % 10));
    }

    /// <summary>Minutes and seconds, and hours only if there are any.</summary>
    public static int ShortClock(Span<char> target, TimeSpan time)
    {
        int length = Clock(target, time);
        if (time.TotalHours >= 1) return length;
        target[3..length].CopyTo(target);
        return length - 3;
    }

    /// <summary>Grid square, column first: E5. Columns count A to Z, then AA.</summary>
    public static int GridSquare(Span<char> target, int column, int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, 26 * 27);
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        char last = (char)('A' + column % 26);
        bool fits = column < 26 ? target.TryWrite($"{last}{row + 1}", out int written)
            : target.TryWrite($"{(char)('A' + column / 26 - 1)}{last}{row + 1}", out written);
        return fits ? written : 0;
    }

    private static int Write(Span<char> target, double value, string format, string unit, ReadoutLanguage language)
    {
        if (!double.IsFinite(value)) value = 0;
        var numbers = language == ReadoutLanguage.German ? s_german : s_english;
        if (!value.TryFormat(target, out int written, format, numbers) || !unit.AsSpan().TryCopyTo(target[written..])) return 0;
        return written + unit.Length;
    }
}
