namespace ForgeLine.Presentation;

/// <summary>Short labels with numbers in the menus. A label is only written anew when its numbers change.</summary>
internal sealed class FrontendLabels
{
    private static readonly string[] Percents = [.. Enumerable.Range(0, 101).Select(static percent => percent + "%")];
    private (int From, int To, int Of, string Note) _range;
    private string _rangeText = "", _version = "", _versionText = "", _versionWord = "";

    internal static string Percent(double share) => Percents[Math.Clamp((int)(share * 100), 0, 100)];

    internal string Range(int from, int to, int of, string note)
    {
        if (_rangeText.Length > 0 && _range == (from, to, of, note)) return _rangeText;
        _range = (from, to, of, note);
        return _rangeText = $"{from}-{to} / {of}{note}";
    }

    internal string Version(string version)
    {
        string word = HudText.Menu("VERSION");
        if (_versionText.Length > 0 && _version == version && _versionWord == word) return _versionText;
        (_version, _versionWord) = (version, word);
        return _versionText = word + " " + version;
    }
}
