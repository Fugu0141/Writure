using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Writure.Core.Ports;

namespace Writure.Desktop.Launcher;

internal sealed class RescueWindow : Window
{
    private readonly IProjectRescue _rescue;
    private readonly TextBox _source = new() { IsReadOnly = true };
    private readonly TextBox _destination = new() { IsReadOnly = true };
    private readonly TextBox _name = new() { Watermark = "救出したプロジェクトの名前" };
    private readonly ListBox _list = new() { Height = 150 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<RescueCandidate> _candidates = [];
    private bool _busy;

    public RescueWindow(IProjectRescue rescue, string? source)
    {
        _rescue = rescue; _source.Text = source ?? "";
        Title = "プロジェクト救出 — Writure"; Width = 720; Height = 620;
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "元の文書を上書きせず、別のプロジェクトに救出します。", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_source);
        var choose = new Button { Content = "救出元フォルダを選択" };
        choose.Click += async (_, _) => await ChooseSource();
        panel.Children.Add(choose);
        var scan = new Button { Content = "保存候補を検索" };
        scan.Click += (_, _) => Scan();
        panel.Children.Add(scan); panel.Children.Add(_list);
        panel.Children.Add(new TextBlock { Text = "救出先と新しい名前" });
        panel.Children.Add(_destination);
        var dest = new Button { Content = "救出先フォルダを選択" };
        dest.Click += async (_, _) =>
        {
            if (_busy) return;
            _busy = true;
            try { _destination.Text = await PickFolder("救出先フォルダ") ?? _destination.Text; }
            catch (Exception ex) { _status.Text = ex.Message; }
            finally { _busy = false; }
        };
        panel.Children.Add(dest); panel.Children.Add(_name);
        var copy = new Button { Content = "選択した候補を別プロジェクトに救出" };
        copy.Click += (_, _) => Copy();
        panel.Children.Add(copy); panel.Children.Add(_status);
        var close = new Button { Content = "キャンセル" };
        close.Click += (_, _) => { if (!_busy) Close(null); };
        panel.Children.Add(close);
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Content = new ScrollViewer { Content = panel };
        if (!string.IsNullOrEmpty(source)) Scan();
    }

    private async Task<string?> PickFolder(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        { Title = title, AllowMultiple = false });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath()
            ?? throw new IOException("ローカルフォルダを選択してください。");
    }

    private async Task ChooseSource()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var folder = await PickFolder("救出元のプロジェクトフォルダ");
            if (folder is null) return;
            var entries = Directory.GetFiles(folder, "*.writure");
            if (entries.Length > 1) throw new IOException("複数の入口があります。一覧から対象を選択してください。");
            _source.Text = entries.Length == 1 ? entries[0] :
                Path.Combine(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) + ".writure");
        }
        catch (Exception ex) { _status.Text = ex.Message; return; }
        finally { _busy = false; }
        Scan();
    }

    private void Scan()
    {
        if (_busy) return;
        _candidates = []; _list.ItemsSource = null;
        try
        {
            var result = _rescue.Scan(_source.Text ?? "");
            _candidates = result.Candidates;
            _list.ItemsSource = _candidates.Select(c =>
                $"{(c.IsDraft ? "未保存回復" : "保存候補")} / {c.Name} / rev {c.Revision} / {c.WrittenAt.ToLocalTime():g} / {c.ProjectId}").ToArray();
            _status.Text = $"救出候補 {_candidates.Count} 件\n" + string.Join("\n", result.Diagnostics.Take(8));
            if (_candidates.Count != 0)
            {
                _list.SelectedIndex = 0;
                _name.Text = _candidates[0].Name.Length <= 110 ? _candidates[0].Name + "-Recovered" : "Recovered";
            }
        }
        catch (Exception ex) { _status.Text = "検索できません: " + ex.Message; }
    }

    private void Copy()
    {
        if (_busy || _list.SelectedIndex < 0 || _list.SelectedIndex >= _candidates.Count) return;
        try
        {
            if (string.IsNullOrWhiteSpace(_destination.Text)) throw new ArgumentException("救出先を選択してください。");
            var result = _rescue.RescueCopy(_source.Text ?? "", _candidates[_list.SelectedIndex],
                _destination.Text, _name.Text ?? "");
            Close(result);
        }
        catch (Exception ex) { _status.Text = "救出できません: " + ex.Message; }
    }
}
