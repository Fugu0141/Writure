using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Desktop.DocumentEditor;

// A local draft only. A failed insertion leaves every native input intact.
internal sealed class PageInsertWindow : Window
{
    private readonly ComboBox _type = new();
    private readonly StackPanel _fields = new() { Spacing = 6 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TemplateDefinition[] _templates;
    private readonly Dictionary<int, Dictionary<Guid, TextBox>> _drafts = new();
    private readonly TextBox _body = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100 };
    private readonly TextBox _heading = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70 };

    public PageInsertWindow(ProjectSnapshot snapshot, string gap,
        Action<PartKind, string, TemplateReference?, ImmutableArray<FieldValue>?> insert)
    {
        Title = "紙面にパーツを挿入 — Writure"; Width = 550; Height = 480;
        MinWidth = 360; MinHeight = 300;
        _templates = snapshot.Definitions.GroupBy(t => t.Id).Select(g => g.MaxBy(t => t.Version)!).ToArray();
        _type.ItemsSource = new[] { "本文", "見出し" }.Concat(_templates.Select(t => t.Name)).ToArray();
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = gap, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_type); panel.Children.Add(_fields);
        var actions = new WrapPanel();
        var add = new Button { Content = "挿入" };
        var cancel = new Button { Content = "キャンセル" };
        actions.Children.Add(add); actions.Children.Add(cancel);
        panel.Children.Add(actions); panel.Children.Add(_status);
        Content = new ScrollViewer { Content = panel };
        _type.SelectionChanged += (_, _) => ShowFields();
        _type.SelectedIndex = 0;
        add.Click += (_, _) =>
        {
            try
            {
                var i = _type.SelectedIndex;
                if (i == 0 || i == 1)
                    insert(i == 0 ? PartKind.Body : PartKind.Heading, (i == 0 ? _body : _heading).Text ?? "", null, null);
                else if (i >= 2 && i - 2 < _templates.Length)
                {
                    var t = _templates[i - 2];
                    var values = t.Elements.Where(e => e.IsField)
                        .Select(e => new FieldValue(e.Id, _drafts[i][e.Id].Text ?? "")).ToImmutableArray();
                    insert(PartKind.Body, "", t.Reference, values);
                }
                else throw new InvalidOperationException("パーツの種類を選択してください。");
                Close();
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        };
        cancel.Click += (_, _) => Close();
    }

    private void ShowFields()
    {
        _fields.Children.Clear();
        var i = _type.SelectedIndex;
        if (i == 0 || i == 1)
        {
            var input = i == 0 ? _body : _heading;
            _fields.Children.Add(input); input.Focus();
            return;
        }
        if (i < 2 || i - 2 >= _templates.Length) return;
        var t = _templates[i - 2];
        if (!_drafts.TryGetValue(i, out var inputs))
        {
            inputs = new();
            foreach (var e in t.Elements.Where(e => e.IsField))
                inputs.Add(e.Id, new TextBox { Text = e.Text, Watermark = e.Placeholder,
                    AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52 });
            _drafts.Add(i, inputs);
        }
        foreach (var e in t.Elements.Where(e => e.IsField))
        {
            _fields.Children.Add(new TextBlock { Text = e.FieldName });
            _fields.Children.Add(inputs[e.Id]);
        }
        if (inputs.Count == 0)
            _fields.Children.Add(new TextBlock { Text = "固定要素のみのパーツを挿入します。" });
        else
            (t.DefaultInput() is { } field ? inputs[field.Id] : inputs.Values.First()).Focus();
    }
}
