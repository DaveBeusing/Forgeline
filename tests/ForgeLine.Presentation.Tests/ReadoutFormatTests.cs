using System.Globalization;
using ForgeLine.Presentation;
using Xunit;

namespace ForgeLine.Presentation.Tests;

public sealed class ReadoutFormatTests
{
    private delegate int Writer(Span<char> target);

    [Fact]
    public void NumbersFollowTheLanguageAndNotTheComputer()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "en-US", "de-DE", "fr-FR" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Both("17,840", "17.840", (t, l) => ReadoutFormat.Amount(t, 17840, 0, l));
                Both("0.24", "0,24", (t, l) => ReadoutFormat.Amount(t, .24, 2, l));
                Both("9840", "9840", (t, l) => ReadoutFormat.ShortAmount(t, 9840, l));
                Both("17.8K", "17,8K", (t, l) => ReadoutFormat.ShortAmount(t, 17840, l));
                Both("2.4M", "2,4M", (t, l) => ReadoutFormat.ShortAmount(t, 2_400_000, l));
                Both("82%", "82 %", (t, l) => ReadoutFormat.Percent(t, .82, l));
                Both("850 m", "850 m", (t, l) => ReadoutFormat.Distance(t, 847, l));
                Both("1.00 km", "1,00 km", (t, l) => ReadoutFormat.Distance(t, 996, l));
                Both("1.24 km", "1,24 km", (t, l) => ReadoutFormat.Distance(t, 1240, l));
            }
        }
        finally { CultureInfo.CurrentCulture = before; }

        static void Both(string english, string german, Func2 write)
        {
            Assert.Equal(english, Text(t => write(t, ReadoutLanguage.English)));
            Assert.Equal(german, Text(t => write(t, ReadoutLanguage.German)));
        }
    }

    private delegate int Func2(Span<char> target, ReadoutLanguage language);

    [Fact]
    public void ClockAndGridAreTheSameInAllLanguages()
    {
        Assert.Equal("00:42:17", Text(t => ReadoutFormat.Clock(t, TimeSpan.FromSeconds(42 * 60 + 17.9))));
        Assert.Equal("100:00:00", Text(t => ReadoutFormat.Clock(t, TimeSpan.FromHours(100))));
        Assert.Equal("E5", Text(t => ReadoutFormat.GridSquare(t, 4, 4)));
        Assert.Equal("Z1", Text(t => ReadoutFormat.GridSquare(t, 25, 0)));
        Assert.Equal("AA12", Text(t => ReadoutFormat.GridSquare(t, 26, 11)));
    }

    [Fact]
    public void ShortBuffersAndBrokenValuesStaySafe()
    {
        Span<char> tiny = stackalloc char[3];
        Assert.Equal(0, ReadoutFormat.Amount(tiny, 17840));
        Assert.Equal(0, ReadoutFormat.Distance(tiny, 850));
        Assert.Equal(0, ReadoutFormat.Clock(tiny, TimeSpan.Zero));
        Assert.Equal("0", Text(t => ReadoutFormat.Amount(t, double.NaN)));
    }

    private static string Text(Writer write)
    {
        Span<char> buffer = stackalloc char[24];
        return buffer[..write(buffer)].ToString();
    }
}
