using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Desktop.DocumentEditor;

internal enum VersionAction { Edit, ApplySelected, ApplyAll }
internal sealed record VersionRequest(Guid TemplateId, VersionAction Action);

internal sealed class TemplateVersionsWindow : Window
{
    public TemplateVersionsWindow(ProjectSnapshot snapshot, Guid? selectedId)
    {
        Title = "パーツ定義の版管理 — Writure"; Width = 520; Height = 390;
        var definitions = snapshot.Definitions.GroupBy(d => d.Id)
            .Select(g => g.MaxBy(d => d.Version)!).OrderBy(d => d.Name).ToArray();
        var selected = snapshot.Parts.FirstOrDefault(p => p.Id == selectedId);
        var list = new ComboBox
        {
            ItemsSource = definitions.Select(d => $"{d.Name} (v{d.Version})").ToArray(),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = definitions.Length == 0 ? -1 : Math.Max(0,
                Array.FindIndex(definitions, d => d.Id == selected?.Template?.Id))
        };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var edit = new Button { Content = "最新版を編集・新版登録" };
        var individual = new Button { Content = "選択パーツだけに最新版を反映" };
        var all = new Button { Content = "この定義の全パーツに最新版を反映" };
        var cancel = new Button { Content = "閉じる" };
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "新版登録だけでは既存の紙面は変わりません。", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(list); panel.Children.Add(info);
        panel.Children.Add(edit); panel.Children.Add(individual); panel.Children.Add(all); panel.Children.Add(cancel);
        Content = new ScrollViewer { Content = panel };
        TemplateDefinition? Current() => list.SelectedIndex >= 0 && list.SelectedIndex < definitions.Length
            ? definitions[list.SelectedIndex] : null;
        void Refresh()
        {
            var d = Current();
            var count = d is null ? 0 : snapshot.Parts.Count(p => p.Template?.Id == d.Id && p.Template != d.Reference);
            edit.IsEnabled = d is not null;
            individual.IsEnabled = d is not null && selected?.Template?.Id == d.Id && selected.Template != d.Reference;
            all.IsEnabled = count > 0;
            info.Text = d is null ? "登録されたパーツ定義がありません。"
                : $"最新版 v{d.Version} / 未反映 {count} 件（このプロジェクト内）";
        }
        void Choose(VersionAction action)
        {
            if (Current() is { } d) Close(new VersionRequest(d.Id, action));
        }
        edit.Click += (_, _) => Choose(VersionAction.Edit);
        individual.Click += (_, _) => Choose(VersionAction.ApplySelected);
        all.Click += (_, _) => Choose(VersionAction.ApplyAll);
        cancel.Click += (_, _) => Close(null);
        list.SelectionChanged += (_, _) => Refresh();
        Refresh();
    }
}
