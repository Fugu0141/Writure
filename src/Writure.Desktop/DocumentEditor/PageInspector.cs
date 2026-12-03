using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Publishing;

namespace Writure.Desktop.DocumentEditor;

// Optional, read-only physical-page view. It never owns or replaces input controls.
internal sealed class PageInspector : Border, IDisposable
{
    private readonly IImageAssets _assets;
    private readonly Action<Guid> _jump;
    private readonly Action<ProjectSnapshot, PageTextTarget> _jumpText;
    private readonly Action<ProjectSnapshot?, PagePartIndex?> _layoutChanged;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _pageLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _previous = new() { Content = "前", IsEnabled = false };
    private readonly Button _next = new() { Content = "次", IsEnabled = false };
    private readonly Image _image = new() { Stretch = Stretch.Uniform, MaxHeight = 480 };
    private readonly StackPanel _links = new() { Spacing = 3 };
    private ProjectSnapshot? _pending;
    private ProjectSnapshot? _rendered;
    private PreparedPublication? _publication;
    private PagePartIndex? _index;
    private Bitmap? _bitmap;
    private Guid? _selected;
    private int _page;
    private bool _disposed;
    private readonly LayoutRefreshGate _gate = new();
    private long? _renderedVersion;

    public PageInspector(IImageAssets assets, Action<Guid> jump,
        Action<ProjectSnapshot, PageTextTarget> jumpText, Action<ProjectSnapshot?, PagePartIndex?> layoutChanged)
    {
        _assets = assets; _jump = jump; _jumpText = jumpText; _layoutChanged = layoutChanged;
        IsVisible = false; Padding = new Thickness(8);
        BorderThickness = new Thickness(1); BorderBrush = Brushes.Gray;
        var refresh = new Button { Content = "再組版" };
        refresh.Click += async (_, _) => { _timer.Stop(); _gate.Invalidate(); _layoutChanged(null, null); DisableNavigation(); await RefreshAsync(); };
        _previous.Click += (_, _) => ShowPage(_page - 1);
        _next.Click += (_, _) => ShowPage(_page + 1);
        _image.PointerPressed += OnPagePressed;
        ToolTip.SetTip(_image, "文字をクリックすると原文の入力位置へ移動します。");
        var nav = new WrapPanel { Orientation = Orientation.Horizontal };
        nav.Children.Add(_previous); nav.Children.Add(_pageLabel); nav.Children.Add(_next);
        nav.Children.Add(refresh);
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock { Text = "出版時のページ構成（文字をクリックして編集位置へ）", FontWeight = FontWeight.Bold });
        body.Children.Add(nav); body.Children.Add(_status); body.Children.Add(_image);
        body.Children.Add(new TextBlock { Text = "このページのパーツ（クリックで編集へ）", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(_links);
        Child = new ScrollViewer { Content = body };
        _timer.Tick += async (_, _) => { _timer.Stop(); await RefreshAsync(); };
    }

    public void SetOpen(bool open, ProjectSnapshot snapshot, Guid? selected)
    {
        if (_disposed) return;
        IsVisible = open;
        if (!open)
        {
            _timer.Stop();
            _gate.Invalidate();
            ReleasePublication();
            _pending = null;
            _status.Text = "";
            return;
        }
        Observe(snapshot, selected);
    }

    public void Observe(ProjectSnapshot snapshot, Guid? selected)
    {
        if (_disposed || !IsVisible) return;
        var changed = _pending?.Revision != snapshot.Revision;
        var selectionChanged = _selected != selected;
        _pending = snapshot; _selected = selected;
        if (changed)
        {
            _gate.Invalidate();
            _layoutChanged(null, null);
            _status.Text = "再組版待ち（表示中のページは旧版の場合があります）";
            DisableNavigation();
            _timer.Stop(); _timer.Start();
        }
        else if (selectionChanged && IsCurrent && _index is not null)
            ShowPage(_index.PageForSelection(_selected, _page));
    }

    public void InvalidateAssets(ProjectSnapshot snapshot, Guid? selected)
    {
        if (_disposed || !IsVisible) return;
        ReleasePublication();
        _pending = null;
        Observe(snapshot, selected);
    }

    private bool IsCurrent => _pending is not null && _rendered?.Revision == _pending.Revision &&
        _renderedVersion is long version && _gate.IsLatest(version);

    private async Task RefreshAsync()
    {
        if (_disposed || !IsVisible || _pending is not { } snapshot) return;
        if (_gate.Request() is not long version) return;
        var selected = _selected;
        var preferred = _page;
        PreparedPublication? candidate = null;
        Bitmap? candidateBitmap = null;
        try
        {
            _status.Text = "再組版中（編集を続けられます）";
            DisableNavigation();
            // All heavy measurement and initial PNG encoding run on one worker.
            // It reads only immutable assets; no GUI objects are touched here.
            var result = await Task.Run(() =>
            {
                var prepared = PreparedPublication.Create(snapshot, _assets);
                try
                {
                    var index = new PagePartIndex(prepared.Pages);
                    var page = index.PageForSelection(selected, preferred);
                    return (Publication: prepared, Index: index, Page: page, Png: prepared.RenderPreview(page));
                }
                catch { prepared.Dispose(); throw; }
            });
            candidate = result.Publication;
            if (_disposed || !IsVisible || !_gate.IsLatest(version)) return;
            using (var source = new MemoryStream(result.Png)) candidateBitmap = new Bitmap(source);
            ReleasePublication();
            _publication = candidate; candidate = null;
            _bitmap = candidateBitmap; candidateBitmap = null;
            _image.Source = _bitmap;
            _rendered = snapshot; _renderedVersion = version; _index = result.Index; _page = result.Page;
            _layoutChanged(snapshot, result.Index);
            UpdateNavigation();
            // Selection may have changed while the immutable snapshot was measured.
            ShowPage(result.Index.PageForSelection(_selected, _page));
        }
        catch (Exception ex)
        {
            if (!_disposed && IsVisible && _gate.IsLatest(version))
            {
                _status.Text = "組版できません（編集・保存は継続できます）: " + ex.Message;
                DisableNavigation();
            }
        }
        finally
        {
            candidateBitmap?.Dispose(); candidate?.Dispose();
            if (_gate.Finish() && !_disposed && IsVisible)
                await RefreshAsync();
        }
    }

    private void OnPagePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_image).Properties.IsLeftButtonPressed ||
            !IsCurrent || _rendered is not { } snapshot || _publication is null || _bitmap is null) return;
        try
        {
            var position = e.GetPosition(_image);
            var point = PageHitTesting.FromUniformImage(position.X, position.Y, _image.Bounds.Width, _image.Bounds.Height,
                _bitmap.PixelSize.Width, _bitmap.PixelSize.Height, PreparedPublication.PreviewPixelsPerPoint);
            if (point is not { } paper || _publication.HitTestText(_page, paper) is not { } target) return;
            _jumpText(snapshot, target);
            e.Handled = true;
        }
        catch (Exception ex) { _status.Text = "入力位置を指定できません: " + ex.Message; }
    }

    private void ShowPage(int page)
    {
        if (!IsCurrent || _publication is null || page < 0 || page >= _publication.Pages.Length) return;
        if (page == _page) { UpdateNavigation(); return; }
        try
        {
            using var source = new MemoryStream(_publication.RenderPreview(page));
            var replacement = new Bitmap(source);
            var old = _bitmap; _bitmap = replacement;
            _image.Source = replacement; old?.Dispose();
            _page = page;
            UpdateNavigation();
        }
        catch (Exception ex) { _status.Text = "ページ表示に失敗しました: " + ex.Message; }
    }

    private void UpdateNavigation()
    {
        if (_index is null || _rendered is null) return;
        _pageLabel.Text = $"{_page + 1} / {_index.PageCount}";
        _previous.IsEnabled = _page > 0;
        _next.IsEnabled = _page + 1 < _index.PageCount;
        var selectedPages = _selected is Guid id ? _index.PagesForPart(id) : [];
        _status.Text = selectedPages.IsEmpty ? $"全 {_index.PageCount} ページ / revision {_rendered.Revision}"
            : $"選択パーツ: {selectedPages[0] + 1}〜{selectedPages[^1] + 1} ページ / revision {_rendered.Revision}";
        _links.Children.Clear();
        var parts = _rendered.Parts.ToDictionary(p => p.Id);
        foreach (var idOnPage in _index.PartsOnPage(_page))
        {
            var part = parts[idOnPage];
            var name = part.Template is { } reference ? _rendered.GetTemplate(reference).Name :
                part.Kind == PartKind.Heading ? "見出し" : "本文";
            var raw = part.FieldValues is { } fields ? string.Join(" ", fields.Select(f => f.Text)) : part.Text;
            var summary = raw.Replace('\n', ' ').Replace('\r', ' ');
            if (summary.Length > 36) summary = summary[..36] + "…";
            var button = new Button { Content = (idOnPage == _selected ? "● " : "") + name + ": " + summary };
            button.Click += (_, _) => { if (IsCurrent) _jump(idOnPage); };
            _links.Children.Add(button);
            foreach (var target in _index.TextTargets(_page).Where(t => t.PartId == idOnPage)
                .GroupBy(t => t.FieldId).Select(g => g.First()))
            {
                var capturedSnapshot = _rendered;
                var preview = target.Preview.Length > 24 ? target.Preview[..24] + "…" : target.Preview;
                var edit = new Button { Content = $"このページの入力位置: {preview}", Margin = new Thickness(12, 0, 0, 0) };
                edit.Click += (_, _) => { if (IsCurrent) _jumpText(capturedSnapshot, target); };
                _links.Children.Add(edit);
            }
        }
    }

    private void DisableNavigation()
    {
        _previous.IsEnabled = false; _next.IsEnabled = false;
        _links.Children.Clear();
    }

    private void ReleasePublication()
    {
        _image.Source = null;
        _bitmap?.Dispose(); _bitmap = null;
        _publication?.Dispose(); _publication = null;
        _rendered = null; _renderedVersion = null; _index = null;
        _layoutChanged(null, null);
        _pageLabel.Text = "";
        DisableNavigation();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop(); _gate.Invalidate();
        ReleasePublication(); _pending = null;
    }
}
