using System.Text;

namespace ForgeLine.Presentation;

/// <summary>Measured bounded pages show complete before/after, costs and each target result.</summary>
internal sealed class PolicyTemplateDetailText
{
    private readonly string[] _lines = new string[6];
    private PolicyTemplatePanelView _view;
    private float _width, _size;
    private bool _initialized;
    internal IReadOnlyList<string> Lines => _lines;
    internal int PageCount { get; private set; } = 1;
    internal int Page { get; private set; }
    internal void Update(PolicyTemplatePanelView view, float width, float size)
    {
        if (_initialized && _view == view && _width == width && _size == size) return;
        _initialized = true; _view = view; _width = width; _size = size;
        var text = new StringBuilder();
        Line(HudText.Say(view.Feedback));
        Line($"{HudText.Get("Template.Place")} {view.Slot + 1}: {view.Draft.Label}");
        if (view.Rows.Count == 0) Line(HudText.Get("Template.Help"));
        else
            for (int i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                Line($"{i + 1} / {view.Rows.Count} {row.Name}: {HudText.Get("Row." + row.State)}");
                Line($"{HudText.Get("Template.Before")}: {row.Before}");
                Line($"{HudText.Get("Template.After")}: {row.After}");
                Line(row.Reason.Length == 0 ? HudText.Get("Template.Ready") : HudText.Say(row.Reason));
            }
        if (view.Omitted > 0) Line($"{view.Omitted} {HudText.Get("Template.Omitted")}");
        Line(HudText.Get("Template.Note"));
        void Line(string line) => text.Append(line).Append('\n');
        string content = text.ToString();
        int count = 0, offset = 0;
        while (offset < content.Length)
        {
            _ = NotificationText.Line(content.AsSpan(offset), MathF.Max(1, width), size, out int used, bold: true);
            if (used <= 0) break;
            offset += used; count++;
        }
        PageCount = Math.Max(1, (count + _lines.Length - 1) / _lines.Length);
        Page = view.DetailPage % PageCount;
        Array.Fill(_lines, string.Empty); offset = 0;
        for (int i = 0; i < (Page + 1) * _lines.Length && offset < content.Length; i++)
        {
            var line = NotificationText.Line(content.AsSpan(offset), MathF.Max(1, width), size, out int used, bold: true);
            if (used <= 0) break;
            if (i >= Page * _lines.Length) _lines[i - Page * _lines.Length] = line.ToString();
            offset += used;
        }
    }
}
