using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Writure.Core.Ports;
using Writure.Desktop.DocumentEditor;
using Writure.Infrastructure.Storage;

namespace Writure.Desktop.Launcher;

public sealed class LauncherWindow : Window
{
    private readonly IProjectStore _store;
    private readonly RecentProjects _recent;
    private readonly ListBox _list = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _name = new() { Watermark = "プロジェクト名" };
    private readonly TextBox _folder = new() { IsReadOnly = true, Watermark = "保存場所を選択" };
    private readonly StackPanel _createPanel = new() { Spacing = 8, IsVisible = false };
    private bool _busy;

    public LauncherWindow(IProjectStore store, RecentProjects recent)
    {
        _store = store;
        _recent = recent;
        Title = "Writure";
        Width = 780; Height = 520; MinWidth = 520; MinHeight = 400;
        var root = new Grid
        {
            Margin = new Thickness(24),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto")
        };
        var header = new TextBlock { Text = "Writure", FontSize = 30, FontWeight = FontWeight.SemiBold };
        root.Children.Add(header);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 16) };
        actions.Children.Add(MakeButton("作成", () => _createPanel.IsVisible = !_createPanel.IsVisible));
        var add = new Button { Content = "追加" };
        add.Click += async (_, _) => await AddAsync();
        actions.Children.Add(add);
        actions.Children.Add(MakeButton("開く", OpenSelected));
        actions.Children.Add(MakeButton("一覧から解除", RemoveSelected));
        var rescue = new Button { Content = "救出", IsEnabled = _store is IProjectRescue };
        rescue.Click += async (_, _) => await RescueAsync();
        actions.Children.Add(rescue);
        Grid.SetRow(actions, 1); root.Children.Add(actions);

        _createPanel.Children.Add(_name);
        _createPanel.Children.Add(_folder);
        var choose = new Button { Content = "保存場所を選択" };
        choose.Click += async (_, _) => await PickFolderAsync();
        var createActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        createActions.Children.Add(choose);
        createActions.Children.Add(MakeButton("作成して開く", CreateProject));
        createActions.Children.Add(MakeButton("キャンセル", () => _createPanel.IsVisible = false));
        _createPanel.Children.Add(createActions);
        Grid.SetRow(_createPanel, 2); root.Children.Add(_createPanel);

        _list.Margin = new Thickness(0, 12);
        _list.DoubleTapped += (_, _) => OpenSelected();
        Grid.SetRow(_list, 3); root.Children.Add(_list);
        Grid.SetRow(_status, 4); root.Children.Add(_status);
        Content = root;

        try { _recent.Load(); }
        catch (Exception ex) { _status.Text = "一覧を読み込めません。追加から開けます: " + ex.Message; }
        Refresh();
    }

    private static Button MakeButton(string label, Action action)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => action();
        return button;
    }

    private void Refresh() => _list.ItemsSource = _recent.Items.ToArray();

    private async Task PickFolderAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "プロジェクトの保存場所", AllowMultiple = false
            });
            if (folders.Count != 0)
                _folder.Text = folders[0].TryGetLocalPath() ?? throw new IOException("ローカルフォルダを選択してください。");
        }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally { _busy = false; }
    }

    private async Task AddAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Writure プロジェクトを追加", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Writure") { Patterns = ["*.writure"] }]
            });
            if (files.Count != 0)
                StartEditor(_store.Open(files[0].TryGetLocalPath() ??
                    throw new IOException("ローカルファイルを選択してください。")));
        }
        catch (Exception ex) { _status.Text = "追加できません: " + ex.Message; }
        finally { _busy = false; }
    }

    private void CreateProject()
    {
        if (_busy) return;
        try
        {
            if (string.IsNullOrEmpty(_folder.Text)) throw new ArgumentException("保存場所を選択してください。");
            StartEditor(_store.Create(_folder.Text, _name.Text ?? ""));
            _createPanel.IsVisible = false;
            _name.Text = "";
        }
        catch (Exception ex) { _status.Text = "作成できません: " + ex.Message; }
    }

    private void OpenSelected()
    {
        if (_busy || _list.SelectedItem is not RecentProject selected) return;
        try { StartEditor(_store.Open(selected.EntryPath)); }
        catch (Exception ex) { _status.Text = "開けません: " + ex.Message; }
    }

    private void RemoveSelected()
    {
        if (_busy || _list.SelectedItem is not RecentProject selected) return;
        try { _recent.Remove(selected.EntryPath); _status.Text = "一覧から解除しました。ファイルは削除していません。"; }
        catch (Exception ex) { _status.Text = "一覧を保存できません: " + ex.Message; }
        finally { Refresh(); }
    }

    private async Task RescueAsync()
    {
        if (_busy || _store is not IProjectRescue rescue) return;
        _busy = true;
        try
        {
            var source = (_list.SelectedItem as RecentProject)?.EntryPath;
            var result = await new RescueWindow(rescue, source).ShowDialog<RescueResult?>(this);
            if (result is null) return;
            var warning = result.MissingAssets.Count == 0 ? "別プロジェクトとして救出しました。"
                : $"救出しました。読み込めない画像素材 {result.MissingAssets.Count} 件があります。";
            StartEditor(result.Lease, warning);
        }
        catch (Exception ex) { _status.Text = "救出できません: " + ex.Message; }
        finally { _busy = false; }
    }

    private void StartEditor(IProjectLease lease, string? warning = null)
    {
        try
        {
            try { _recent.Register(lease.Snapshot.Name, lease.EntryPath); }
            catch (Exception ex) { warning = (warning is null ? "" : warning + "\n") + "一覧の保存に失敗しました。編集は継続できます: " + ex.Message; }
            Refresh();
            var editor = new EditorWindow(lease, warning);
            editor.Closed += (_, _) => { Show(); Activate(); };
            editor.Show();
            Hide();
            _status.Text = warning ?? "";
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }
}
