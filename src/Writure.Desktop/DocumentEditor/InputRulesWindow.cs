using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;

namespace Writure.Desktop.DocumentEditor;

internal sealed class InputRulesWindow : Window
{
    private readonly DocumentSession _draft;
    private readonly TextBox _token = new() { Watermark = "!point" };
    private readonly ComboBox _target = new();
    private readonly ListBox _list = new() { MinHeight = 150 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly (Guid? Id, string Name)[] _targets;
    private InputRule[] _shown = [];

    public InputRulesWindow(ProjectSnapshot snapshot)
    {
        _draft = new DocumentSession(snapshot);
        _targets = new[] { ((Guid?)null, "標準の見出し") }
            .Concat(snapshot.Definitions.GroupBy(d => d.Id)
                .Select(g => g.MaxBy(d => d.Version)!)
                .Select(d => ((Guid?)d.Id, d.Name))).ToArray();
        _target.ItemsSource = _targets.Select(t => t.Name).ToArray();
        _target.SelectedIndex = 0;
        Title = "入力規則 — Writure"; Width = 530; Height = 480; MinWidth = 350; MinHeight = 360;
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "入力記号 + 半角スペースでパーツを展開", FontWeight = FontWeight.Bold });
        panel.Children.Add(_list);
        panel.Children.Add(new TextBlock { Text = "入力記号（空白なし）" });
        panel.Children.Add(_token);
        panel.Children.Add(new TextBlock { Text = "展開するパーツ" });
        panel.Children.Add(_target);
        var actions = new WrapPanel();
        AddButton(actions, "新規登録", () => Edit(() => _draft.SetInputRule(ReadRule())));
        AddButton(actions, "既存規則を変更", () => Edit(() => _draft.SetInputRule(ReadRule(), true)));
        AddButton(actions, "削除 / # を初期化", () => Edit(() => _draft.RemoveInputRule(_token.Text ?? "")));
        panel.Children.Add(actions);
        panel.Children.Add(_status);
        var finish = new WrapPanel();
        AddButton(finish, "適用", () => Close((ImmutableArray<InputRule>?)_draft.Snapshot.RuleOverrides));
        AddButton(finish, "キャンセル", () => Close(null));
        panel.Children.Add(finish);
        Content = new ScrollViewer { Content = panel };
        _list.SelectionChanged += (_, _) =>
        {
            var i = _list.SelectedIndex;
            if (i < 0 || i >= _shown.Length) return;
            _token.Text = _shown[i].Token;
            _target.SelectedIndex = Array.FindIndex(_targets, t => t.Id == _shown[i].TemplateId);
        };
        Refresh();
    }

    private InputRule ReadRule()
    {
        if (_target.SelectedIndex < 0) throw new InvalidOperationException("パーツを選択してください。");
        return new(_token.Text ?? "", _targets[_target.SelectedIndex].Id);
    }

    private void Refresh()
    {
        _shown = InputRules.Effective(_draft.Snapshot).ToArray();
        _list.ItemsSource = _shown.Select(r => r.Token + " → " +
            _targets.First(t => t.Id == r.TemplateId).Name).ToArray();
    }

    private void Edit(Action action)
    {
        try { action(); Refresh(); _status.Text = "下書きに反映しました。適用で確定します。"; }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 4, 4) };
        button.Click += (_, _) => action(); panel.Children.Add(button);
    }
}
