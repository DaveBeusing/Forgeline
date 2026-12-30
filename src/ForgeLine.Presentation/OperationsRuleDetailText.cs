using System.Text;
using System.Globalization;
using ForgeLine.Game;
using ForgeLine.Input;

namespace ForgeLine.Presentation;

/// <summary>Bounded measured pages retain full rule values and feedback on narrow Operations panels.</summary>
internal sealed class OperationsRuleDetailText
{
    private readonly string[] _lines = new string[6];
    private OperationsRulePanelView _view;
    private float _width, _size;
    private bool _initialized;
    internal IReadOnlyList<string> Lines => _lines;
    internal int PageCount { get; private set; } = 1;
    internal int Page { get; private set; }

    internal void Update(in OperationsRulePanelView view, float width, float size)
    {
        if (_initialized && _view == view && _width == width && _size == size) return;
        _initialized = true; _view = view; _width = width; _size = size;
        var text = new StringBuilder();
        if (view.Feedback.Length > 0) Line(HudText.Say(view.Feedback));
        if (view.Data is null) Line(HudText.Get("Rule.Help"));
        else
        {
            if (view.Observed is { } row)
            {
                Line(HudText.Get(!row.Enabled ? "Rule.Off" : row.Result == OperationsRuleResult.ManualOverride ? "Rule.Manual" : "Rule.On"));
                Line(row.ActionCount == 0 ? HudText.Get("Rule.Never") : $"{HudText.Get("Rule.Acted")}: {row.ActionCount}");
                if (row.ManagedProductionRequest.IsValid)
                {
                    string name = HudText.Get("Rule.OrderGone");
                    foreach (var request in view.Data.ManagedRequests)
                        if (request.RequestEntity == row.ManagedProductionRequest) name = request.DisplayName;
                    Line($"{HudText.Get("Rule.Pauses")}: {name}");
                }
            }
            else Line(HudText.Get("Rule.New"));
            var d = view.Draft;
            if (d.Template == OperationsRuleTemplate.EnsureInputStockPolicy)
            {
                string resource = HudText.Get("Rule.NoMaterial");
                foreach (var input in view.Data.Inputs) if (input.ResourceId == d.Resource) resource = HudText.Get(input.DisplayName);
                Line($"{HudText.Get("Rule.Material")}: {resource}");
                Line(FormattableString.Invariant($"{HudText.Get("Rule.Minimum")} {d.Minimum:G}, {HudText.Get("Rule.Target")} {d.Target:G}, {HudText.Get("Rule.Maximum")} {d.Maximum:G}"));
            }
            Line(FormattableString.Invariant($"{HudText.Get("Rule.Priority")} {d.Priority}, {HudText.Get("Rule.Pause")} {d.CooldownTicks * view.Data.TickDuration.TotalSeconds:0.#} s"));
            Line(HudText.Get(d.Template == OperationsRuleTemplate.EnsureInputStockPolicy ? "Rule.InputHelp" : "Rule.OutputHelp"));
            var bindings = view.Bindings ?? GameplayBindingRegistry.Default;
            Line($"{HudText.Get("Rule.Keys")}: {bindings.Prompt(GameplayAction.NextItem)} {HudText.Get("Rule.KeyNext")}, " +
                $"{bindings.Prompt(GameplayAction.Activate)} {HudText.Get("Rule.KeyActivate")}, " +
                $"{bindings.Prompt(GameplayAction.PrimarySetting)} {HudText.Get("Rule.KeyField")}, " +
                $"{bindings.Prompt(GameplayAction.Decrease)} / {bindings.Prompt(GameplayAction.Increase)} {HudText.Get("Rule.KeyAdjust")}, " +
                $"{bindings.Prompt(GameplayAction.CancelJob)} {HudText.Get("Rule.KeyRemove")}");
            Line(HudText.Get("Rule.Limits"));
        }
        void Line(string line) => text.Append(line).Append('\n');
        string content = text.ToString();
        int count = 0, offset = 0;
        while (offset < content.Length)
        { _ = NotificationText.Line(content.AsSpan(offset), MathF.Max(1, width), size, out int used, bold: true); offset += used; count++; }
        PageCount = Math.Max(1, (count + _lines.Length - 1) / _lines.Length);
        Page = Math.Max(0, view.DetailPage) % PageCount;
        Array.Fill(_lines, string.Empty); offset = 0;
        for (int i = 0; i < (Page + 1) * _lines.Length && offset < content.Length; i++)
        {
            var line = NotificationText.Line(content.AsSpan(offset), MathF.Max(1, width), size, out int used, bold: true);
            if (i >= Page * _lines.Length) _lines[i - Page * _lines.Length] = line.ToString();
            offset += used;
        }
    }
}
