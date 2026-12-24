using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Graphics;

namespace Writure.Desktop.DocumentEditor;

internal sealed class ImageAssetsWindow : Window
{
    private readonly IImageAssetRepair _repair;
    private readonly ProjectSnapshot _snapshot;
    private readonly ListBox _list = new() { Height = 230 };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _restore = new() { Content = "元の画像を指定して修復", IsEnabled = false };
    private ImageAssetHealth[] _health = [];
    private bool _changed;
    private bool _busy;

    public ImageAssetsWindow(IImageAssetRepair repair, ProjectSnapshot snapshot)
    {
        _repair = repair; _snapshot = snapshot;
        Title = "画像素材の管理 — Writure"; Width = 680; Height = 530;
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        panel.Children.Add(new TextBlock { Text = "全テンプレート版の参照素材を確認します。同じ画像の復元だけが可能です。", TextWrapping = TextWrapping.Wrap });
        var refresh = new Button { Content = "再検査" };
        refresh.Click += (_, _) => Scan();
        panel.Children.Add(refresh); panel.Children.Add(_list); panel.Children.Add(_details);
        _list.SelectionChanged += (_, _) => UpdateSelection();
        _restore.Click += async (_, _) => await RestoreAsync();
        panel.Children.Add(_restore); panel.Children.Add(_status);
        var close = new Button { Content = "閉じる" };
        close.Click += (_, _) => { if (!_busy) Close(_changed); };
        panel.Children.Add(close);
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        Content = new ScrollViewer { Content = panel };
        Scan();
    }

    public bool Changed => _changed;

    private void Scan()
    {
        if (_busy) return;
        var selected = Selected()?.Id;
        _health = _snapshot.Definitions.SelectMany(d => d.Elements).Select(e => e.ImageId)
            .OfType<string>().Distinct().OrderBy(id => id).Select(id =>
            {
                try { return _repair.InspectImage(id); }
                catch (Exception ex) { return new ImageAssetHealth(id, ImageAssetState.Unavailable, ex.Message); }
            }).ToArray();
        _list.ItemsSource = _health.Select(h => $"{Label(h.State)} / {h.Id}").ToArray();
        _list.SelectedIndex = Array.FindIndex(_health, h => h.Id == selected);
        if (_list.SelectedIndex < 0 && _health.Length != 0) _list.SelectedIndex = 0;
        _status.Text = $"全 {_health.Length} 件 / 要確認 {_health.Count(h => h.State != ImageAssetState.Healthy)} 件";
        UpdateSelection();
    }

    private static string Label(ImageAssetState state) => state switch
    {
        ImageAssetState.Healthy => "正常",
        ImageAssetState.Missing => "欠損",
        ImageAssetState.Corrupt => "破損",
        _ => "アクセス不可"
    };

    private ImageAssetHealth? Selected() => _list.SelectedIndex >= 0 && _list.SelectedIndex < _health.Length
        ? _health[_list.SelectedIndex] : null;

    private void UpdateSelection()
    {
        var asset = Selected();
        _restore.IsEnabled = !_busy && asset?.State is ImageAssetState.Missing or ImageAssetState.Corrupt;
        _details.Text = asset is null ? "参照素材がありません。" :
            string.Join(", ", _snapshot.Definitions.Where(d => d.Elements.Any(e => e.ImageId == asset.Id))
                .Select(d => $"{d.Name} v{d.Version}")) + "\n" + asset.Diagnostic;
    }

    private async Task RestoreAsync()
    {
        if (_busy || Selected() is not { } asset || asset.State is not (ImageAssetState.Missing or ImageAssetState.Corrupt)) return;
        _busy = true; UpdateSelection();
        string? message = null;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "元の画像または保存済みPNGを選択", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("画像") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? throw new IOException("ローカルファイルを選択してください。");
            var bytes = ImageCodec.ReadSourceBytes(path);
            // A previously stored PNG is accepted byte-for-byte; otherwise try
            // the original import normalization (never accept a different hash).
            if (ImageAssetId.FromBytes(bytes) != asset.Id) bytes = ImageCodec.Normalize(bytes);
            _changed |= _repair.RepairImage(asset.Id, bytes);
            message = "素材を修復しました。";
        }
        catch (Exception ex) { message = "修復できません: " + ex.Message; }
        finally
        {
            _busy = false; Scan();
            if (message is not null) _status.Text = message;
        }
    }
}
