using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Writure.Infrastructure.Publishing;

namespace Writure.Desktop.DocumentEditor;

internal sealed class PublicationWindow : Window
{
    private readonly PreparedPublication _publication;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _export = new() { Content = "PDFとして保存" };

    public PublicationWindow(PreparedPublication publication, bool unsaved)
    {
        _publication = publication;
        Title = "出版プレビュー — Writure";
        Width = 900; Height = 800;
        Bitmap? bitmap = null;
        var pageIndex = 0;
        Closed += (_, _) => bitmap?.Dispose();
        var picture = new Image
        {
            Stretch = Stretch.Uniform,
            Width = publication.Page.Paper.Width * 96 / 72,
            Height = publication.Page.Paper.Height * 96 / 72,
            Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top
        };
        var scroll = new ScrollViewer
        {
            Content = picture, Background = Brushes.LightGray,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        _export.Click += async (_, _) => await ExportAsync();
        bar.Children.Add(_export);
        var previous = new Button { Content = "前のページ" };
        var next = new Button { Content = "次のページ" };
        var pageLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        void ShowPage(int index)
        {
            if (index < 0 || index >= publication.Pages.Length) return;
            try
            {
                using var source = new MemoryStream(publication.RenderPreview(index));
                var replacement = new Bitmap(source);
                var old = bitmap;
                bitmap = replacement;
                picture.Source = replacement;
                old?.Dispose();
                pageIndex = index;
                pageLabel.Text = $"{pageIndex + 1} / {publication.Pages.Length}";
                previous.IsEnabled = pageIndex > 0;
                next.IsEnabled = pageIndex + 1 < publication.Pages.Length;
                _status.Text = $"A4 / {publication.Pages.Length}ページ / revision {publication.Revision} / {publication.FontDescription}" +
                    (unsaved ? " / 未保存の編集内容を含みます" : "");
            }
            catch (Exception ex) { _status.Text = "プレビューを表示できません: " + ex.Message; }
        }
        previous.Click += (_, _) => ShowPage(pageIndex - 1);
        next.Click += (_, _) => ShowPage(pageIndex + 1);
        bar.Children.Add(previous); bar.Children.Add(pageLabel); bar.Children.Add(next);
        var close = new Button { Content = "閉じる" };
        close.Click += (_, _) => { if (_export.IsEnabled) Close(); };
        bar.Children.Add(close);
        Closing += (_, e) => { if (!_export.IsEnabled) e.Cancel = true; };
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(bar);
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        Content = root;
        ShowPage(0);
    }

    private async Task ExportAsync()
    {
        if (!_export.IsEnabled) return;
        _export.IsEnabled = false;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "PDFとして保存", SuggestedFileName = "document.pdf", DefaultExtension = "pdf",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }]
            });
            if (file is null) return;
            var path = file.TryGetLocalPath() ?? throw new IOException("ローカルファイルを選択してください。");
            _publication.ExportPdf(path);
            _status.Text = "PDFを保存しました: " + path;
        }
        catch (Exception ex) { _status.Text = "PDFを保存できません: " + ex.Message; }
        finally { _export.IsEnabled = true; }
    }
}
