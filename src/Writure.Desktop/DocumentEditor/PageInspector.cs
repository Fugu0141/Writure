using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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

    public PageInspector(IImageAssets assets, Action<Guid> jump)
    {
        _assets = assets; _jump = jump;
        IsVisible = false; Padding = new Thickness(8);
        BorderThickness = new Thickness(1); BorderBrush = Brushes.Gray;
        var refresh = new Button { Content = "再組版" };
        refresh.Click += (_, _) => { _timer.Stop(); Refresh(); };
        _previous.Click += (_, _) => ShowPage(_page - 1);
        _next.Click += (_, _) => ShowPage(_page + 1);
        var nav = new WrapPanel { Orientation = Orientation.Horizontal };
        nav.Children.Add(_previous); nav.Children.Add(_pageLabel); nav.Children.Add(_next);
        nav.Children.Add(refresh);
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(new TextBlock { Text = "出版時のページ構成", FontWeight = FontWeight.Bold });
        body.Children.Add(nav); body.Children.Add(_status); body.Children.Add(_image);
        body.Children.Add(new TextBlock { Text = "このページのパーツ（クリックで編集へ）", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(_links);
        Child = new ScrollViewer { Content = body };
        _timer.Tick += (_, _) => { _timer.Stop(); Refresh(); };
    }

    public void SetOpen(bool open, ProjectSnapshot snapshot, Guid? selected)
    {
        if (_disposed) return;
        IsVisible = open;
        if (!open)
        {
            _timer.Stop();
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

    private bool IsCurrent => _pending is not null && _rendered?.Revision == _pending.Revision;

    private void Refresh()
    {
        if (_disposed || !IsVisible || _pending is not { } snapshot) return;
        PreparedPublication? candidate = null;
        Bitmap? candidateBitmap = null;
        try
        {
            candidate = PreparedPublication.Create(snapshot, _assets);
            var index = new PagePartIndex(candidate.Pages);
            var page = index.PageForSelection(_selected, _page);
            using (var source = new MemoryStream(candidate.RenderPreview(page)))
                candidateBitmap = new Bitmap(source);
            ReleasePublication();
            _publication = candidate; candidate = null;
            _bitmap = candidateBitmap; candidateBitmap = null;
            _image.Source = _bitmap;
            _rendered = snapshot; _index = index; _page = page;
            UpdateNavigation();
        }
        catch (Exception ex)
        {
            _status.Text = "組版できません（編集・保存は継続できます）: " + ex.Message;
            DisableNavigation();
        }
        finally { candidateBitmap?.Dispose(); candidate?.Dispose(); }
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
        _rendered = null; _index = null;
        _pageLabel.Text = "";
        DisableNavigation();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _timer.Stop();
        ReleasePublication(); _pending = null;
    }
}
