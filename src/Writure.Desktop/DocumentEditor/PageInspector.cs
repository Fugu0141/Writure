using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Writure.Core.Layout;
using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.IL;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Publishing;

namespace Writure.Desktop.DocumentEditor;

// Shared physical-page workspace: compact inspector or central page canvas.
internal sealed class PageInspector : Border, IDisposable
{
    private readonly IImageAssets _assets;
    private readonly Action<Guid> _jump;
    private readonly Action<ProjectSnapshot, PageTextTarget> _jumpText;
    private readonly Action<ProjectSnapshot?, PagePartIndex?> _layoutChanged;
    private readonly Func<ProjectSnapshot, PageTextTarget, PageInputRegion?, PageEditDraft> _beginEdit;
    private readonly Action<PageEditDraft, string> _applyEdit;
    private readonly Action<PageEditDraft> _finishEdit;
    private readonly Action<bool> _editingChanged;
    private readonly Func<ProjectSnapshot, PageInsertionTarget, Task> _insertPart;
    private readonly StackPanel _insertion = new() { Spacing = 3 };
    private bool _inserting;
    private readonly Func<ProjectSnapshot, Guid?, PaperGapDraft> _beginGap;
    private readonly Action<PaperGapDraft, string> _applyGap;
    private readonly Action<PaperGapDraft, Guid, string> _applyGapField;
    private readonly Action<PaperGapDraft> _convertGap;
    private readonly Action<PaperGapDraft, InputCandidate, string, int, int, int> _completeGap;
    private readonly Action<PaperGapDraft> _finishGap;
    private readonly Canvas _gapLayer = new();
    private readonly Canvas _dragPreview = new() { IsHitTestVisible = false };
    private readonly Action<ProjectSnapshot, Guid, ImmutableArray<Guid>> _commitFlow;
    private readonly Action<ProjectSnapshot, Guid, FixedPlacement> _commitFree;
    private readonly Action<PageResizeDrag, PageResizePlan> _commitResize;
    private readonly Action<PageAssistedDrag, PageAssistedPlan> _commitAssisted;
    private readonly Action<ProjectSnapshot, Guid> _toggleAssisted;
    private PageAssistedDrag? _assistedDrag;
    private PageFreeDrag? _freeDrag;
    private PageResizeDrag? _resizeDrag;
    private PageLayout? _resizePreview;
    private PageResizePlan? _resizePlan;
    private IPointer? _paperDragPointer;
    private PageFlowDrag? _paperDrag;
    private PageSpatialDrag? _spatialDrag;
    private Bitmap? _dragBitmap;
    private PageImageTransform? _dragTransform;
    private bool _ilEnabled = true;
    public bool IsDragging => _paperDrag is not null || _freeDrag is not null || _spatialDrag is not null || _resizeDrag is not null || _assistedDrag is not null;
    private PaperGapOverlay? _gapOverlay;
    private readonly Canvas _editLayer = new() { ClipToBounds = true };
    private readonly CheckBox _editMode = new() { Content = "紙面編集（試作）" };
    private readonly CheckBox _wholeField = new() { Content = "入力欄全体を編集", IsVisible = false };
    private PageEditOverlay? _overlay;
    private PageInputRegion? _overlayRegion;
    private string? _overlayFont;
    private bool _central;
    private readonly Grid _pageSurface = new() { Focusable = true };
    private readonly TextBlock _heading = new() { FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _linkHeading = new() { TextWrapping = TextWrapping.Wrap };
    public bool IsEditing => _overlay is not null || _gapOverlay is not null || IsDragging;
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
        Action<ProjectSnapshot, PageTextTarget> jumpText, Action<ProjectSnapshot?, PagePartIndex?> layoutChanged,
        Func<ProjectSnapshot, PageTextTarget, PageInputRegion?, PageEditDraft> beginEdit, Action<PageEditDraft, string> applyEdit,
        Action<PageEditDraft> finishEdit, Action<bool> editingChanged,
        Func<ProjectSnapshot, PageInsertionTarget, Task> insertPart,
        Func<ProjectSnapshot, Guid?, PaperGapDraft> beginGap, Action<PaperGapDraft, string> applyGap,
        Action<PaperGapDraft, Guid, string> applyGapField, Action<PaperGapDraft> convertGap,
        Action<PaperGapDraft, InputCandidate, string, int, int, int> completeGap,
        Action<PaperGapDraft> finishGap, Action<ProjectSnapshot, Guid, ImmutableArray<Guid>> commitFlow,
        Action<ProjectSnapshot, Guid, FixedPlacement> commitFree,
        Action<PageResizeDrag, PageResizePlan> commitResize,
        Action<PageAssistedDrag, PageAssistedPlan> commitAssisted, Action<ProjectSnapshot, Guid> toggleAssisted)
    {
        _assets = assets; _jump = jump; _jumpText = jumpText; _layoutChanged = layoutChanged;
        _beginEdit = beginEdit; _applyEdit = applyEdit; _finishEdit = finishEdit; _editingChanged = editingChanged; _insertPart = insertPart;
        _beginGap = beginGap; _applyGap = applyGap; _finishGap = finishGap;
        _applyGapField = applyGapField; _convertGap = convertGap; _completeGap = completeGap;
        _commitFlow = commitFlow; _commitFree = commitFree; _commitResize = commitResize; _commitAssisted = commitAssisted; _toggleAssisted = toggleAssisted;
        IsVisible = false; Padding = new Thickness(8);
        BorderThickness = new Thickness(1); BorderBrush = Brushes.Gray;
        var refresh = new Button { Content = "再組版" };
        refresh.Click += async (_, _) => { if (IsEditing) return; _timer.Stop(); _gate.Invalidate(); _layoutChanged(null, null); DisableNavigation(); await RefreshAsync(); };
        _previous.Click += (_, _) => ShowPage(_page - 1);
        _next.Click += (_, _) => ShowPage(_page + 1);
        _image.PointerPressed += OnPagePressed;
        ToolTip.SetTip(_image, "文字をクリックすると原文の入力位置へ移動します。");
        var nav = new WrapPanel { Orientation = Orientation.Horizontal };
        nav.Children.Add(_previous); nav.Children.Add(_pageLabel); nav.Children.Add(_next);
        nav.Children.Add(refresh);
        var body = new StackPanel { Spacing = 6 };
        _heading.Text = "出版時のページ構成（文字をクリックして編集位置へ）";
        body.Children.Add(_heading);
        body.Children.Add(nav); body.Children.Add(_editMode); body.Children.Add(_wholeField); body.Children.Add(_status);
        _editMode.Click += (_, _) => _wholeField.IsVisible = _central || _editMode.IsChecked == true;
        _pageSurface.Children.Add(_image);
        _pageSurface.Children.Add(_gapLayer);
        _pageSurface.Children.Add(_dragPreview);
        _pageSurface.Children.Add(_editLayer);
        _gapLayer.SizeChanged += (_, _) => { if (IsDragging) CancelPaperDrag(); else UpdateGapMarkers(); };
        _image.SizeChanged += (_, _) => { if (IsDragging) CancelPaperDrag(); else UpdateGapMarkers(); };
        _pageSurface.PointerMoved += OnPaperDragMove;
        _pageSurface.PointerReleased += OnPaperDragRelease;
        _pageSurface.PointerCaptureLost += (_, _) => CancelPaperDrag();
        _editLayer.IsHitTestVisible = false;
        _editLayer.SizeChanged += (_, _) => { PositionOverlay(); PositionGap(); };
        body.Children.Add(_insertion);
        body.Children.Add(_pageSurface);
        _linkHeading.Text = "このページのパーツ（クリックで編集へ）";
        body.Children.Add(_linkHeading);
        body.Children.Add(_links);
        Child = new ScrollViewer { Content = body };
        _timer.Tick += async (_, _) => { _timer.Stop(); await RefreshAsync(); };
    }

    public void SetIlEnabled(bool enabled)
    {
        _ilEnabled = enabled;
        if (IsDragging) CancelPaperDrag();
        else if (IsCurrent && !IsEditing) UpdateGapMarkers();
    }

    public void SetPresentation(bool central)
    {
        if (IsEditing) throw new InvalidOperationException("紙面編集を反映または取り消してください。");
        _central = central;
        _image.MaxHeight = central ? 1123 : 480;
        _pageSurface.MaxWidth = central ? 794 : double.PositiveInfinity;
        _editMode.IsVisible = !central;
        _wholeField.IsVisible = central || _editMode.IsChecked == true;
        _heading.Text = central ? "組版紙面（試作）：文字をクリックして編集" : "出版時のページ構成（文字をクリックして編集位置へ）";
        _linkHeading.Text = central ? "このページの入力欄・連続編集への移動" : "このページのパーツ（クリックで編集へ）";
        ToolTip.SetTip(_image, central ? "オレンジのハンドルをドラッグして幅・高さを変更。文字をクリックして紙面編集を開始" : "文字をクリックすると原文の入力位置へ移動します。");
        if (IsCurrent) UpdateNavigation();
    }

    public void SetOpen(bool open, ProjectSnapshot snapshot, Guid? selected)
    {
        if (_disposed || (!open && IsEditing)) return;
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
            if (IsDragging) ClearPaperDrag();
            if (_overlay is { } edit && !ReferenceEquals(edit.Draft.CurrentSnapshot, snapshot))
                edit.Report("別の操作で文書が変更されました。未反映入力をコピーしてから終了してください。");
            if (_gapOverlay is { } gap && !ReferenceEquals(gap.Draft.CurrentSnapshot, snapshot))
                gap.Report("別の操作で文書が変更されました。未反映入力をコピーしてから終了してください。");
        }
        if (changed)
        {
            _gate.Invalidate();
            _layoutChanged(null, null);
            _status.Text = "再組版待ち（表示中のページは旧版の場合があります）";
            DisableNavigation();
            _timer.Stop(); _timer.Start();
        }
        else if (!IsEditing && selectionChanged && IsCurrent && _index is not null)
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
        if (_disposed || !IsVisible || IsDragging || _pending is not { } snapshot) return;
        if (_gate.Request() is not long version) return;
        var selected = IsEditing ? null : _selected;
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
            // Keep the existing visual tree and native overlay attached.
            // Swap only the completed bitmap/resources; never clear the image
            // while composition is taking place.
            var oldPublication = _publication;
            var oldBitmap = _bitmap;
            _publication = candidate; candidate = null;
            _bitmap = candidateBitmap; candidateBitmap = null;
            _image.Source = _bitmap;
            oldBitmap?.Dispose(); oldPublication?.Dispose();
            _rendered = snapshot; _renderedVersion = version; _index = result.Index; _page = result.Page;
            _layoutChanged(snapshot, result.Index);
            if (IsEditing)
            {
                _pageLabel.Text = $"{_page + 1} / {result.Index.PageCount}";
                _status.Text = $"紙面更新済み / revision {snapshot.Revision}";
                UpdateOverlayRegion(); PositionGap();
            }
            else
            {
                UpdateNavigation();
                ShowPage(result.Index.PageForSelection(_selected, _page));
            }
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
            IsEditing || !IsCurrent || _rendered is not { } snapshot || _publication is null || _bitmap is null) return;
        try
        {
            var position = e.GetPosition(_image);
            var point = PageHitTesting.FromUniformImage(position.X, position.Y, _image.Bounds.Width, _image.Bounds.Height,
                _bitmap.PixelSize.Width, _bitmap.PixelSize.Height, PreparedPublication.PreviewPixelsPerPoint);
            if (point is not { } paper || _publication.HitTestText(_page, paper) is not { } target) return;
            if (_central || _editMode.IsChecked == true) BeginOverlay(snapshot, target, position.Y);
            else _jumpText(snapshot, target);
            e.Handled = true;
        }
        catch (Exception ex) { _status.Text = "入力位置を指定できません: " + ex.Message; }
    }

    private void BeginOverlay(ProjectSnapshot snapshot, PageTextTarget target, double y)
    {
        var region = _wholeField.IsChecked == true ? null : _publication?.InputRegion(_page, target.PartId, target.FieldId);
        var draft = _beginEdit(snapshot, target, region);
        var overlay = CreateOverlay(draft, y);
        _timer.Stop();
        _gate.Invalidate(); // A late result must not replace the frozen page.
        _overlay = overlay;
        _editLayer.Children.Add(overlay); _editLayer.IsHitTestVisible = true;
        _editMode.IsEnabled = false; _wholeField.IsEnabled = false;
        DisableNavigation();
        _editingChanged(true);
        _status.Text = draft.IsPageRange ? "紙面編集：開始ページの範囲を保持して逐次反映します。" :
            "紙面編集：入力欄全体を編集します（範囲指定なし、または安全に分割できない境界）。";
        UpdateOverlayRegion();
        _timer.Start(); // Make even an unchanged edit ready for navigation.
        Dispatcher.UIThread.Post(() => { if (_overlay == overlay) overlay.FocusAtSource(); });
    }

    private PageEditOverlay CreateOverlay(PageEditDraft draft, double y) =>
        new(draft, y, ChangeOverlay, FinishOverlay, RestoreOverlay, DiscardPendingOverlay,
            (overlay, direction) => NavigateOverlay(overlay, direction),
            (overlay, direction) => NavigateOverlay(overlay, direction, true));

    private void NavigateOverlay(PageEditOverlay overlay, int direction, bool field = false)
    {
        if (_overlay != overlay) return;
        Bitmap? replacement = null;
        try
        {
            // Explicit button action: flush native text before computing offsets.
            // No automatic plain-arrow/Enter interception during IME composition.
            _applyEdit(overlay.Draft, overlay.Text);
            if (!IsCurrent || _publication is null || _rendered is not { } snapshot ||
                !ReferenceEquals(snapshot, overlay.Draft.CurrentSnapshot))
            {
                _timer.Stop(); _timer.Start();
                overlay.Notice("最新の再組版後にもう一度移動してください。入力は保持しています。");
                return;
            }
            var source = overlay.Draft.Target;
            PageFragmentTarget? destination;
            if (field)
            {
                var adjacent = WritingNavigation.AdjacentField(snapshot, new(source.PartId, source.FieldId), direction < 0);
                if (adjacent is not { PartId: Guid partId, FieldId: Guid fieldId })
                {
                    overlay.Notice("同じパーツに移動先の入力欄がありません。");
                    return;
                }
                destination = PageFragmentNavigation.Endpoint(_publication.Pages, partId, fieldId, direction < 0);
                if (destination is null)
                {
                    overlay.Notice("移動先は非印刷の入力欄です。編集終了後に連続編集から入力できます。");
                    return;
                }
            }
            else destination = direction == 0
                ? PageFragmentNavigation.AtCaret(_publication.Pages, source.PartId, source.FieldId, overlay.SourceCaret, _page)
                : PageFragmentNavigation.Adjacent(_publication.Pages, source.PartId, source.FieldId, _page, direction < 0);
            if (destination is null)
            {
                overlay.Notice("同じ入力欄に移動先の断片がありません。");
                return;
            }
            var page = destination.PageIndex;
            var region = _wholeField.IsChecked == true ? null :
                _publication.InputRegion(page, destination.Text.PartId, destination.Text.FieldId);
            // Create from the exact accepted snapshot; the normal begin callback
            // cannot run while the continuous editor is intentionally locked.
            var draft = new PageEditDraft(snapshot, destination.Text, region);
            if (page == _page && draft.Target.PartId == source.PartId && draft.Target.FieldId == source.FieldId &&
                draft.RangeStart == overlay.Draft.RangeStart &&
                draft.CurrentEditableText == overlay.Draft.CurrentEditableText)
            {
                overlay.Notice("現在の編集範囲にカーソルがあります。");
                return;
            }
            var next = CreateOverlay(draft, _pageSurface.Bounds.Height / 2);
            using (var png = new MemoryStream(_publication.RenderPreview(page))) replacement = new Bitmap(png);

            // Prepare all fallible model/rendering work before changing the UI.
            // The old text has already been accepted; the new editor starts a
            // separate restore scope while retaining global document history.
            _editLayer.Children.Add(next);
            _overlay = next;
            _editLayer.Children.Remove(overlay);
            var old = _bitmap;
            _bitmap = replacement; replacement = null;
            _image.Source = _bitmap; old?.Dispose();
            _page = page;
            _pageLabel.Text = $"{_page + 1} / {_publication.Pages.Length}";
            _status.Text = field ? "同じパーツの別の入力欄へ移動しました。" : "同じ論理入力欄の別の編集範囲へ移動しました。";
            UpdateOverlayRegion();
            Dispatcher.UIThread.Post(() => { if (_overlay == next) next.FocusAtSource(); });
        }
        catch (Exception ex)
        {
            if (_overlay is { } active) active.Report("移動できません: " + ex.Message);
        }
        finally { replacement?.Dispose(); }
    }

    private void UpdateOverlayRegion()
    {
        _overlayRegion = null; _overlayFont = null;
        if (_overlay is not { } overlay || _publication is null) return;
        try
        {
            var target = overlay.Draft.Target;
            _overlayRegion = _publication.InputRegion(_page, target.PartId, target.FieldId);
            if (_overlayRegion is { } region) _overlayFont = _publication.InputFontFamily(region.Style);
        }
        catch (Exception ex) { _status.Text = "編集位置を再計測できません（入力は継続できます）: " + ex.Message; }
        PositionOverlay();
    }

    private void PositionOverlay()
    {
        if (_overlay is not { } overlay) return;
        var width = _editLayer.Bounds.Width;
        var height = _editLayer.Bounds.Height;
        if (width <= 0 || height <= 0) return;
        // Small fields/compact inspectors require a usable editor rather than
        // clipping the entire logical input. Keep the original paper region
        // separately from the expanded UI panel.
        var left = 4d; var top = overlay.AnchorY - 24;
        var panelWidth = Math.Max(1, width - 8);
        var panelHeight = Math.Min(_central ? 320 : 210, height);
        var inputHeight = 88d;
        var scale = 1d;
        var fallback = true;
        if (_overlayRegion is { } region && _bitmap is { } bitmap &&
            PageImageTransform.Create(_image.Bounds.Width, _image.Bounds.Height, bitmap.PixelSize.Width,
                bitmap.PixelSize.Height, PreparedPublication.PreviewPixelsPerPoint) is { } transform)
        {
            scale = transform.Scale;
            var rect = transform.ToView(region.Bounds);
            var x = rect.X + _image.Bounds.X - _editLayer.Bounds.X;
            var y = rect.Y + _image.Bounds.Y - _editLayer.Bounds.Y;
            var minWidth = Math.Min(220, width);
            panelWidth = Math.Clamp(rect.Width + 14, minWidth, width);
            left = Math.Clamp(x - 7, 0, Math.Max(0, width - panelWidth));
            top = y;
            inputHeight = Math.Clamp(rect.Height, 64, _central ? 210 : 112);
            panelHeight = Math.Min(inputHeight + 110, height);
            fallback = rect.Width + 14 < minWidth || rect.Height < 64 || rect.Height > inputHeight;
        }
        overlay.Width = panelWidth;
        overlay.Height = panelHeight;
        Canvas.SetLeft(overlay, Math.Clamp(left, 0, Math.Max(0, width - panelWidth)));
        Canvas.SetTop(overlay, Math.Clamp(top, 0, Math.Max(0, height - panelHeight)));
        overlay.SetRegion(_overlayRegion, _overlayFont, scale, inputHeight, fallback);
    }

    private void ChangeOverlay(PageEditOverlay overlay)
    {
        if (_overlay != overlay) return;
        try
        {
            _applyEdit(overlay.Draft, overlay.Text);
            overlay.Accepted();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void FinishOverlay(PageEditOverlay overlay)
    {
        if (_overlay != overlay) return;
        try
        {
            // Flush any deferred TextChanged before ending.
            _applyEdit(overlay.Draft, overlay.Text);
            _finishEdit(overlay.Draft);
            EndOverlay();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void RestoreOverlay(PageEditOverlay overlay)
    {
        if (_overlay != overlay) return;
        try
        {
            _applyEdit(overlay.Draft, overlay.Draft.OriginalEditableText);
            _finishEdit(overlay.Draft);
            EndOverlay();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void DiscardPendingOverlay(PageEditOverlay overlay)
    {
        if (_overlay != overlay) return;
        try
        {
            // Explicitly discard only text not yet accepted by the session.
            // Never roll back unrelated or already accepted model changes.
            _finishEdit(overlay.Draft);
            EndOverlay();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void EndOverlay()
    {
        _overlay = null; _gapOverlay = null; _overlayRegion = null; _overlayFont = null;
        _editLayer.Children.Clear(); _editLayer.IsHitTestVisible = false;
        _editMode.IsEnabled = !_central; _wholeField.IsEnabled = true;
        _editingChanged(false);
        _layoutChanged(null, null);
        _status.Text = "再組版待ち";
        if (!_disposed && IsVisible) { _timer.Stop(); _timer.Start(); }
    }

    private void ShowPage(int page)
    {
        if (IsEditing || !IsCurrent || _publication is null || page < 0 || page >= _publication.Pages.Length) return;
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
        if (IsEditing || _index is null || _rendered is null) return;
        _pageLabel.Text = $"{_page + 1} / {_index.PageCount}";
        _previous.IsEnabled = _page > 0;
        _next.IsEnabled = _page + 1 < _index.PageCount;
        var selectedPages = _selected is Guid id ? _index.PagesForPart(id) : [];
        _status.Text = selectedPages.IsEmpty ? $"全 {_index.PageCount} ページ / revision {_rendered.Revision}"
            : $"選択パーツ: {selectedPages[0] + 1}〜{selectedPages[^1] + 1} ページ / revision {_rendered.Revision}";
        UpdateInsertion(); UpdateGapMarkers();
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
            var button = new Button { Content = (_central ? "連続編集: " : "") + (idOnPage == _selected ? "● " : "") + name + (part.Placement?.Assisted == true ? " [補助配置]" : "") + ": " + summary };
            button.Click += (_, _) => { if (IsCurrent) _jump(idOnPage); };
            _links.Children.Add(button);
            if (_central && _publication!.Pages[_page].Roots.Any(r => r.PartId == idOnPage))
            {
                var captured = _rendered;
                var changeMode = new Button { Content = part.Placement?.Assisted == true
                    ? "補助配置 → 自由配置" : "補助配置に変更", Margin = new Thickness(12, 0, 0, 0) };
                changeMode.Click += (_, _) =>
                {
                    if (IsCurrent && !IsEditing && ReferenceEquals(captured, _rendered))
                        _toggleAssisted(captured, idOnPage);
                };
                _links.Children.Add(changeMode);
            }
            foreach (var target in _index.TextTargets(_page).Where(t => t.PartId == idOnPage)
                .GroupBy(t => t.FieldId).Select(g => g.First()))
            {
                var capturedSnapshot = _rendered;
                var preview = target.Preview.Length > 24 ? target.Preview[..24] + "…" : target.Preview;
                var edit = new Button { Content = $"このページの入力位置: {preview}", Margin = new Thickness(12, 0, 0, 0) };
                edit.Click += (_, _) =>
                {
                    if (!IsCurrent || IsEditing) return;
                    try
                    {
                        if (_central || _editMode.IsChecked == true)
                            BeginOverlay(capturedSnapshot, target, _pageSurface.Bounds.Height / 2);
                        else _jumpText(capturedSnapshot, target);
                    }
                    catch (Exception ex) { _status.Text = "入力位置を指定できません: " + ex.Message; }
                };
                _links.Children.Add(edit);
            }
        }
    }

    private void UpdateGapMarkers()
    {
        _gapLayer.Children.Clear();
        if (!_central || IsEditing || !IsCurrent || _rendered is not { } snapshot ||
            _publication is null || _bitmap is null) return;
        var page = _publication.Pages[_page];
        if (PageImageTransform.Create(_image.Bounds.Width, _image.Bounds.Height, _bitmap.PixelSize.Width,
                _bitmap.PixelSize.Height, PreparedPublication.PreviewPixelsPerPoint) is not { } transform) return;
        var x = transform.OffsetX + _image.Bounds.X - _gapLayer.Bounds.X;
        var margin = page.Paper.Margin * transform.Scale;
        // Spatial grips are attached to actual roots rather than the margin.
        if (_ilEnabled && snapshot.SpatialFlow) AddSpatialHandles(snapshot, page, transform);
        // Resize handles live on the actual root bounds, independently of the
        // IL move mode. Flow roots keep their top-left anchor; fixed roots can
        // resize from any edge.
        AddResizeHandles(snapshot, page, transform);
        if (_ilEnabled) AddAssistedHandles(snapshot, page, transform);
        // Keep the other controls inside the paper margin.
        if (margin < 24) return;
        var lastY = double.NegativeInfinity;
        foreach (var gap in (page.FlowGaps.IsDefault ? ImmutableArray<FlowGap>.Empty : page.FlowGaps).OrderBy(g => g.Y))
        {
            var y = transform.ToView(new PaperRect(0, gap.Y, 0, 0)).Y + _image.Bounds.Y - _gapLayer.Bounds.Y;
            var top = Math.Clamp(y - 10, 0, Math.Max(0, _gapLayer.Bounds.Height - 22));
            if (top - lastY < 23) continue; // crowded boundaries remain in the selector
            var marker = new Button
            {
                Content = "＋", Width = 24, Height = 22, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(marker, "この論理境界に本文を直接入力");
            marker.Click += (_, _) =>
            {
                if (!IsEditing && IsCurrent && ReferenceEquals(snapshot, _rendered) && !_inserting)
                    BeginGap(snapshot, gap);
            };
            Canvas.SetLeft(marker, Math.Max(0, x + margin - 24));
            Canvas.SetTop(marker, top);
            _gapLayer.Children.Add(marker);
            lastY = top;
        }
        if (_ilEnabled && !snapshot.SpatialFlow) AddFlowHandles(snapshot, page, transform);
        else if (!_ilEnabled) AddFreeHandles(snapshot, page, transform);
    }

    private void AddSpatialHandles(ProjectSnapshot snapshot, PageLayout page, PageImageTransform transform)
    {
        if (page.Roots.IsDefaultOrEmpty) return;
        foreach (var root in page.Roots)
        {
            if (PageSpatialDrag.Group(snapshot, page, root.PartId).Length < 2) continue;
            var box = transform.ToView(root.Bounds);
            if (box.Width < 12 || box.Height < 12) continue;
            var grip = new Border { Width = Math.Min(20, box.Width), Height = Math.Min(18, box.Height),
                Background = Brushes.SteelBlue, Opacity = 0.9,
                Child = new TextBlock { Text = "✥", Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            ToolTip.SetTip(grip, "二次元IL：このパーツを持ち、他の占有域へ移動（Escで取消）");
            Canvas.SetLeft(grip, box.X + box.Width - grip.Width + _image.Bounds.X - _gapLayer.Bounds.X);
            Canvas.SetTop(grip, box.Y + _image.Bounds.Y - _gapLayer.Bounds.Y);
            grip.PointerPressed += (_, e) => BeginSpatialDrag(snapshot, page, root.PartId, transform, e);
            _gapLayer.Children.Add(grip);
        }
    }

    private void AddAssistedHandles(ProjectSnapshot snapshot, PageLayout page, PageImageTransform transform)
    {
        foreach (var root in page.Roots)
        {
            if (snapshot.Parts.Single(p => p.Id == root.PartId).Placement?.Assisted != true) continue;
            var box = transform.ToView(root.Bounds);
            // Place the move grip inside the root, away from the edge grips.
            // For very small roots use the center instead of hiding the action.
            var width = Math.Min(20, Math.Max(6, box.Width * .5));
            var height = Math.Min(18, Math.Max(6, box.Height * .5));
            var grip = new Border { Width = width, Height = height,
                Background = Brushes.Teal, Opacity = 0.9,
                Child = new TextBlock { Text = "✥", Foreground = Brushes.White,
                    FontSize = Math.Min(13, height), HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center } };
            ToolTip.SetTip(grip, "補助配置：ドラッグして吸着・近傍調整（Escで取消）");
            Canvas.SetLeft(grip, box.X + Math.Min(8, (box.Width - width) / 2) + _image.Bounds.X - _gapLayer.Bounds.X);
            Canvas.SetTop(grip, box.Y + Math.Min(8, (box.Height - height) / 2) + _image.Bounds.Y - _gapLayer.Bounds.Y);
            grip.PointerPressed += (_, e) => BeginAssistedDrag(snapshot, page, root, transform, e);
            _gapLayer.Children.Add(grip);
        }
    }

    private void BeginAssistedDrag(ProjectSnapshot snapshot, PageLayout page, PageRoot root,
        PageImageTransform transform, PointerPressedEventArgs e)
    {
        if (!_central || !_ilEnabled || IsEditing || _inserting || !IsCurrent ||
            !ReferenceEquals(snapshot, _rendered) || _publication is null ||
            !e.GetCurrentPoint(_pageSurface).Properties.IsLeftButtonPressed) return;
        try
        {
            var position = e.GetPosition(_image);
            _assistedDrag = new(snapshot, page, _page, root, transform.ToPaper(position.X, position.Y));
            StartPaperCapture(e, transform);
            DrawAssistedDrag();
            e.Handled = true;
        }
        catch (Exception ex) { CancelPaperDrag(); _status.Text = "補助移動を開始できません: " + ex.Message; }
    }

    private void DrawAssistedDrag()
    {
        if (_assistedDrag is not { } drag || _dragTransform is not { } transform ||
            _publication is null || drag.Plan.Page is not { } page) return;
        using var png = new MemoryStream(_publication.RenderLayout(page));
        var replacement = new Bitmap(png);
        var old = _dragBitmap; _dragBitmap = replacement;
        _image.Source = replacement; old?.Dispose();
        _dragPreview.Children.Clear();
        foreach (var root in page.Roots.Where(r => r.PartId == drag.PartId || drag.Plan.Moves.Any(m => m.Id == r.PartId)))
        {
            var box = transform.ToView(root.Bounds);
            var outline = new Border { Width = box.Width, Height = box.Height,
                BorderBrush = root.PartId == drag.PartId ? Brushes.Teal : Brushes.DarkOrange,
                BorderThickness = new Thickness(2) };
            Canvas.SetLeft(outline, box.X + _image.Bounds.X - _dragPreview.Bounds.X);
            Canvas.SetTop(outline, box.Y + _image.Bounds.Y - _dragPreview.Bounds.Y);
            _dragPreview.Children.Add(outline);
        }
        _status.Text = $"補助配置プレビュー / 近傍移動 {drag.Plan.Moves.Length} 個";
    }

    private void AddResizeHandles(ProjectSnapshot snapshot, PageLayout page, PageImageTransform transform)
    {
        foreach (var root in page.Roots)
        {
            var part = snapshot.Parts.FirstOrDefault(p => p.Id == root.PartId);
            if (part is null) continue;
            var box = transform.ToView(root.Bounds);
            if (box.Width < 12 || box.Height < 10) continue;
            PageResizeHandle[] handles = part.Placement is null
                ? [PageResizeHandle.East, PageResizeHandle.South, PageResizeHandle.SouthEast]
                : Enum.GetValues<PageResizeHandle>();
            foreach (var handle in handles)
            {
                var (x, y) = handle switch
                {
                    PageResizeHandle.NorthWest => (box.X, box.Y),
                    PageResizeHandle.North => (box.X + box.Width / 2, box.Y),
                    PageResizeHandle.NorthEast => (box.X + box.Width, box.Y),
                    PageResizeHandle.East => (box.X + box.Width, box.Y + box.Height / 2),
                    PageResizeHandle.SouthEast => (box.X + box.Width, box.Y + box.Height),
                    PageResizeHandle.South => (box.X + box.Width / 2, box.Y + box.Height),
                    PageResizeHandle.SouthWest => (box.X, box.Y + box.Height),
                    _ => (box.X, box.Y + box.Height / 2)
                };
                var grip = new Border
                {
                    Width = 12, Height = 12, Background = Brushes.DarkOrange,
                    BorderBrush = Brushes.White, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(2)
                };
                var direction = handle switch
                {
                    PageResizeHandle.NorthWest => "左上", PageResizeHandle.North => "上",
                    PageResizeHandle.NorthEast => "右上", PageResizeHandle.East => "右",
                    PageResizeHandle.SouthEast => "右下", PageResizeHandle.South => "下",
                    PageResizeHandle.SouthWest => "左下", _ => "左"
                };
                ToolTip.SetTip(grip, $"{direction}のハンドルをドラッグして寸法変更");
                grip.PointerPressed += (_, e) => BeginResize(snapshot, page, root, transform, handle, e);
                Canvas.SetLeft(grip, x + _image.Bounds.X - _gapLayer.Bounds.X - 6);
                Canvas.SetTop(grip, y + _image.Bounds.Y - _gapLayer.Bounds.Y - 6);
                _gapLayer.Children.Add(grip);
            }
        }
    }

    private void BeginResize(ProjectSnapshot snapshot, PageLayout page, PageRoot root,
        PageImageTransform transform, PageResizeHandle handle, PointerPressedEventArgs e)
    {
        if (!_central || IsEditing || _inserting || !IsCurrent ||
            !ReferenceEquals(snapshot, _rendered) || _publication is null ||
            !e.GetCurrentPoint(_pageSurface).Properties.IsLeftButtonPressed) return;
        try
        {
            var position = e.GetPosition(_image);
            _resizeDrag = new PageResizeDrag(snapshot, page.Paper, _page, root,
                transform.ToPaper(position.X, position.Y), handle);
            _resizePreview = page;
            _resizePlan = new(page, [], null);
            StartPaperCapture(e, transform);
            DrawResizeDrag();
            e.Handled = true;
        }
        catch (Exception ex)
        {
            CancelPaperDrag();
            _status.Text = "リサイズを開始できません: " + ex.Message;
        }
    }

    private string? ValidateResize(PageResizeDrag drag, PaperRect desired, PreparedPublication publication)
    {
        try
        {
            if (!ReferenceEquals(drag.Snapshot, _rendered) || !IsCurrent)
                return "文書が変更されました。最新の紙面からやり直してください。";

            var plan = publication.ArrangeAssistedResize(drag, desired, _ilEnabled);
            if (!plan.IsSuccess) return plan.Diagnostic ?? "この寸法では組版できません。";
            _resizePlan = plan;
            _resizePreview = plan.Page;
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private void DrawResizeDrag()
    {
        if (_resizeDrag is not { } drag || _dragTransform is not { } transform ||
            _publication is null || _resizePreview is not { } page) return;
        using var png = new MemoryStream(_publication.RenderLayout(page));
        var replacement = new Bitmap(png);
        var old = _dragBitmap; _dragBitmap = replacement;
        _image.Source = replacement; old?.Dispose();
        _dragPreview.Children.Clear();
        var root = page.Roots.FirstOrDefault(r => r.PartId == drag.PartId);
        if (root is not null)
        {
            var box = transform.ToView(root.Bounds);
            var outline = new Border { Width = box.Width, Height = box.Height,
                BorderBrush = Brushes.DarkOrange, BorderThickness = new Thickness(2) };
            Canvas.SetLeft(outline, box.X + _image.Bounds.X - _dragPreview.Bounds.X);
            Canvas.SetTop(outline, box.Y + _image.Bounds.Y - _dragPreview.Bounds.Y);
            _dragPreview.Children.Add(outline);
        }
        _status.Text = drag.Diagnostic ?? $"リサイズ候補: {drag.Candidate.Width:0.#} × {drag.Candidate.Height:0.#} pt" +
            (_resizePlan is { Moves.Length: > 0 } plan ? $" / 近傍移動 {plan.Moves.Length} 個" : "");
    }

    private void BeginSpatialDrag(ProjectSnapshot snapshot, PageLayout page, Guid id,
        PageImageTransform transform, PointerPressedEventArgs e)
    {
        if (!_central || !_ilEnabled || IsEditing || _inserting || !IsCurrent ||
            !ReferenceEquals(snapshot, _rendered) || _publication is null ||
            !e.GetCurrentPoint(_pageSurface).Properties.IsLeftButtonPressed) return;
        try
        {
            var position = e.GetPosition(_image);
            _spatialDrag = new PageSpatialDrag(snapshot, page, id, transform.ToPaper(position.X, position.Y));
            StartPaperCapture(e, transform);
            DrawSpatialDrag();
            e.Handled = true;
        }
        catch (Exception ex) { CancelPaperDrag(); _status.Text = "二次元ILを開始できません: " + ex.Message; }
    }

    private void DrawSpatialDrag()
    {
        if (_spatialDrag is not { } drag || _dragTransform is not { } transform || _publication is null) return;
        using var png = new MemoryStream(_publication.RenderLayout(drag.Preview));
        var replacement = new Bitmap(png);
        var old = _dragBitmap; _dragBitmap = replacement;
        _image.Source = replacement; old?.Dispose();
        _dragPreview.Children.Clear();
        var root = drag.Preview.Roots.Single(r => r.PartId == drag.DraggedId);
        var box = transform.ToView(root.Bounds);
        var outline = new Border { Width = box.Width, Height = box.Height,
            BorderBrush = Brushes.SteelBlue, BorderThickness = new Thickness(2) };
        Canvas.SetLeft(outline, box.X + _image.Bounds.X - _dragPreview.Bounds.X);
        Canvas.SetTop(outline, box.Y + _image.Bounds.Y - _dragPreview.Bounds.Y);
        _dragPreview.Children.Add(outline);
        _status.Text = "二次元IL：仮組版（未確定）";
    }

    private void AddFlowHandles(ProjectSnapshot snapshot, PageLayout page, PageImageTransform transform)
    {
        if (_index is null) return;
        var blocks = PageFlowDrag.Blocks(snapshot, page, _index, _page);
        var lastY = double.NegativeInfinity;
        for (var i = 0; i < blocks.Length; i++)
        {
            if (!PageFlowDrag.CanMove(blocks, i)) continue;
            var block = blocks[i];
            var view = transform.ToView(new PaperRect(page.Paper.Width - page.Paper.Margin,
                (block.Top + block.Bottom) / 2, 0, 0));
            var y = view.Y + _image.Bounds.Y - _gapLayer.Bounds.Y;
            var top = Math.Clamp(y - 10, 0, Math.Max(0, _gapLayer.Bounds.Height - 20));
            if (top - lastY < 21) continue;
            var grip = new Border
            {
                Width = 24, Height = 20, Background = Brushes.SteelBlue,
                Child = new TextBlock { Text = "↕", Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            ToolTip.SetTip(grip, "IL：同一ページ内の連続パーツを移動（Escで取消）");
            grip.PointerPressed += (_, e) => BeginPaperDrag(snapshot, blocks, block.Id, transform, e);
            Canvas.SetLeft(grip, Math.Clamp(view.X + _image.Bounds.X - _gapLayer.Bounds.X,
                0, Math.Max(0, _gapLayer.Bounds.Width - 24)));
            Canvas.SetTop(grip, top);
            _gapLayer.Children.Add(grip); lastY = top;
        }
    }

    private void AddFreeHandles(ProjectSnapshot snapshot, PageLayout page, PageImageTransform transform)
    {
        if (page.Roots.IsDefaultOrEmpty) return;
        var lastY = double.NegativeInfinity;
        foreach (var root in page.Roots.OrderBy(r => r.Bounds.Y + r.Bounds.Height / 2))
        {
            var view = transform.ToView(new PaperRect(page.Paper.Width - page.Paper.Margin,
                root.Bounds.Y + root.Bounds.Height / 2, 0, 0));
            var top = Math.Clamp(view.Y + _image.Bounds.Y - _gapLayer.Bounds.Y - 10,
                0, Math.Max(0, _gapLayer.Bounds.Height - 20));
            if (top - lastY < 21) continue;
            var grip = new Border { Width = 24, Height = 20, Background = Brushes.DarkSlateBlue,
                Child = new TextBlock { Text = "✥", Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            var number = snapshot.Parts.IndexOf(snapshot.Parts.First(p => p.Id == root.PartId)) + 1;
            ToolTip.SetTip(grip, $"パーツ {number}：自由配置（Escで取消）");
            grip.PointerPressed += (_, e) => BeginFreeDrag(snapshot, page.Paper, root, transform, e);
            Canvas.SetLeft(grip, Math.Clamp(view.X + _image.Bounds.X - _gapLayer.Bounds.X,
                0, Math.Max(0, _gapLayer.Bounds.Width - 24)));
            Canvas.SetTop(grip, top); _gapLayer.Children.Add(grip); lastY = top;
        }
    }

    private void BeginFreeDrag(ProjectSnapshot snapshot, PaperSize paper, PageRoot root,
        PageImageTransform transform, PointerPressedEventArgs e)
    {
        if (!_central || _ilEnabled || IsEditing || _inserting || !IsCurrent ||
            !ReferenceEquals(snapshot, _rendered) || !e.GetCurrentPoint(_pageSurface).Properties.IsLeftButtonPressed) return;
        try
        {
            var point = e.GetPosition(_image);
            _freeDrag = new PageFreeDrag(snapshot, paper, _page, root, transform.ToPaper(point.X, point.Y));
            StartPaperCapture(e, transform);
            DrawFreeDrag();
            e.Handled = true;
        }
        catch (Exception ex) { CancelPaperDrag(); _status.Text = "自由配置を開始できません: " + ex.Message; }
    }

    private void StartPaperCapture(PointerPressedEventArgs e, PageImageTransform transform)
    {
        _dragTransform = transform; _paperDragPointer = e.Pointer;
        e.Pointer.Capture(_pageSurface);
        _timer.Stop(); _previous.IsEnabled = false; _next.IsEnabled = false;
        // Keep controls above the paper mounted so its coordinate origin
        // does not jump when the drag starts.
        _insertion.IsEnabled = false; _links.IsEnabled = false; _gapLayer.Children.Clear();
        _editingChanged(true); _pageSurface.Focus();
    }

    private void DrawFreeDrag()
    {
        if (_freeDrag is not { } drag || _dragTransform is not { } transform) return;
        _dragPreview.Children.Clear();
        var box = transform.ToView(drag.Preview);
        var outline = new Border { Width = box.Width, Height = box.Height, BorderBrush = Brushes.DarkSlateBlue,
            BorderThickness = new Thickness(2), Background = new SolidColorBrush(Color.FromArgb(70, 70, 70, 140)) };
        Canvas.SetLeft(outline, box.X + _image.Bounds.X - _dragPreview.Bounds.X);
        Canvas.SetTop(outline, box.Y + _image.Bounds.Y - _dragPreview.Bounds.Y);
        _dragPreview.Children.Add(outline);
        _status.Text = "自由配置の移動先を表示中（確定後に再組版）";
    }

    private void BeginPaperDrag(ProjectSnapshot snapshot, ImmutableArray<PageFlowBlock> blocks, Guid id,
        PageImageTransform transform, PointerPressedEventArgs e)
    {
        if (!_central || !_ilEnabled || IsEditing || _inserting || !IsCurrent ||
            !ReferenceEquals(snapshot, _rendered) || !e.GetCurrentPoint(_pageSurface).Properties.IsLeftButtonPressed) return;
        try
        {
            var y = transform.ToPaper(0, e.GetPosition(_image).Y).Y;
            var drag = new PageFlowDrag(snapshot, blocks, id, y);
            _paperDrag = drag;
            StartPaperCapture(e, transform);
            DrawPaperDrag();
            e.Handled = true;
        }
        catch (Exception ex) { CancelPaperDrag(); _status.Text = "移動を開始できません: " + ex.Message; }
    }

    private void DrawPaperDrag()
    {
        if (_paperDrag is not { } drag || _dragTransform is not { } transform || _publication is null) return;
        _dragPreview.Children.Clear();
        var paper = _publication.Pages[_page].Paper;
        foreach (var block in drag.Preview())
        {
            var box = transform.ToView(new PaperRect(paper.Margin, block.Top,
                paper.Width - 2 * paper.Margin, block.Bottom - block.Top));
            var outline = new Border
            {
                Width = box.Width, Height = box.Height,
                BorderBrush = block.Id == drag.DraggedId ? Brushes.SteelBlue : Brushes.Gray,
                BorderThickness = new Thickness(block.Id == drag.DraggedId ? 2 : 1),
                Background = block.Id == drag.DraggedId ? new SolidColorBrush(Color.FromArgb(70, 70, 130, 180)) : null,
                Child = new TextBlock { Text = (block.Index + 1).ToString(), Foreground = Brushes.SteelBlue,
                    Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right }
            };
            Canvas.SetLeft(outline, box.X + _image.Bounds.X - _dragPreview.Bounds.X);
            Canvas.SetTop(outline, box.Y + _image.Bounds.Y - _dragPreview.Bounds.Y);
            _dragPreview.Children.Add(outline);
        }
        _status.Text = "IL 移動先の枠を表示中（本文は確定後に再組版）";
    }

    private void OnPaperDragMove(object? sender, PointerEventArgs e)
    {
        if (_paperDragPointer != e.Pointer || _dragTransform is not { } transform) return;
        try
        {
            var position = e.GetPosition(_image);
            var point = transform.ToPaper(position.X, position.Y);
            if (_spatialDrag is { } spatial && _publication is { } publication &&
                spatial.Move(point, order => publication.ArrangeFlowPreview(order, _page))) DrawSpatialDrag();
            else if (_paperDrag is { } drag && drag.Move(point.Y)) DrawPaperDrag();
            else if (_freeDrag is { } free && free.Move(point)) DrawFreeDrag();
            else if (_assistedDrag is { } assisted && _publication is { } assistedPublication)
            {
                if (assisted.Move(point, bounds => assistedPublication.ArrangeAssistedMove(assisted, bounds))) DrawAssistedDrag();
                else if (assisted.Diagnostic is { } error) _status.Text = "補助移動できません: " + error;
            }
            else if (_resizeDrag is { } resize && _publication is { } resizePublication)
            {
                if (resize.Move(point, bounds => ValidateResize(resize, bounds, resizePublication))) DrawResizeDrag();
                else if (resize.Diagnostic is { } diagnostic) _status.Text = "リサイズできません: " + diagnostic;
                else _status.Text = $"リサイズ候補: {resize.Candidate.Width:0.#} × {resize.Candidate.Height:0.#} pt";
            }
        }
        catch (Exception ex) { CancelPaperDrag(); _status.Text = "移動を中止しました: " + ex.Message; }
        e.Handled = true;
    }

    private void OnPaperDragRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_paperDragPointer != e.Pointer || _dragTransform is not { } transform) return;
        try
        {
            var position = e.GetPosition(_image);
            var point = transform.ToPaper(position.X, position.Y);
            var flow = _paperDrag; var free = _freeDrag; var spatial = _spatialDrag; var resize = _resizeDrag; var assisted = _assistedDrag;
            flow?.Move(point.Y); free?.Move(point);
            if (spatial is not null && _publication is { } publication)
                spatial.Move(point, order => publication.ArrangeFlowPreview(order, _page));
            if (resize is not null && _publication is { } resizePublication)
                resize.Move(point, bounds => ValidateResize(resize, bounds, resizePublication));
            if (assisted is not null && _publication is { } assistedPublication)
                assisted.Move(point, bounds => assistedPublication.ArrangeAssistedMove(assisted, bounds));
            var valid = IsCurrent && (assisted is not null
                ? _ilEnabled && assisted.LastAttemptValid && ReferenceEquals(assisted.Snapshot, _rendered)
                : resize is not null
                ? resize.LastAttemptValid && ReferenceEquals(resize.Snapshot, _rendered)
                : spatial is not null
                    ? _ilEnabled && ReferenceEquals(spatial.Snapshot, _rendered)
                    : flow is not null ? _ilEnabled && ReferenceEquals(flow.Snapshot, _rendered)
                    : free is not null && !_ilEnabled && ReferenceEquals(free.Snapshot, _rendered));
            var resizePlan = _resizePlan;
            ClearPaperDrag();
            if (!valid) throw new InvalidOperationException(assisted?.Diagnostic ?? resize?.Diagnostic ?? "紙面が変更されました。");
            if (spatial is { Changed: true }) _commitFlow(spatial.Snapshot, spatial.DraggedId, spatial.Order);
            else if (flow is { Changed: true }) _commitFlow(flow.Snapshot, flow.DraggedId, flow.Order);
            else if (free is { Changed: true }) _commitFree(free.Snapshot, free.PartId, free.Candidate);
            else if (assisted is { Changed: true }) _commitAssisted(assisted, assisted.Plan);
            else if (resize is { Changed: true })
                _commitResize(resize, resizePlan ?? throw new InvalidOperationException("リサイズ候補がありません。"));
            if (IsCurrent) UpdateNavigation();
        }
        catch (Exception ex) { ClearPaperDrag(); if (IsCurrent) UpdateNavigation(); _status.Text = "移動できません: " + ex.Message; }
        e.Handled = true;
    }

    private void ClearPaperDrag()
    {
        if (!IsDragging) return;
        var pointer = _paperDragPointer;
        _freeDrag = null; _paperDrag = null; _spatialDrag = null; _resizeDrag = null; _resizePreview = null; _resizePlan = null; _assistedDrag = null;
        _paperDragPointer = null; _dragTransform = null;
        if (_dragBitmap is { } transient)
        {
            _dragBitmap = null; _image.Source = _bitmap; transient.Dispose();
        }
        _dragPreview.Children.Clear();
        _insertion.IsEnabled = true; _links.IsEnabled = true;
        if (pointer?.Captured == _pageSurface) pointer.Capture(null);
        _editingChanged(false);
    }

    public void CancelPaperDrag()
    {
        if (!IsDragging) return;
        ClearPaperDrag();
        if (IsCurrent && !_disposed) UpdateNavigation();
        _status.Text = "紙面の移動を取り消しました。";
    }

    private void BeginGap(ProjectSnapshot snapshot, FlowGap gap)
    {
        try
        {
            var draft = _beginGap(snapshot, gap.After);
            var overlay = new PaperGapOverlay(draft, gap.Y, ChangeGap, ChangeGapField, ConvertGap, CompleteGap, FinishGap, DiscardGap);
            _timer.Stop(); _gate.Invalidate();
            _gapOverlay = overlay;
            _editLayer.Children.Add(overlay); _editLayer.IsHitTestVisible = true;
            _editMode.IsEnabled = false; _wholeField.IsEnabled = false;
            DisableNavigation(); _editingChanged(true);
            PositionGap();
            _status.Text = "空欄では文書を変更しません。本文・入力記号・@パーツ名を入力できます。";
            Dispatcher.UIThread.Post(() => { if (_gapOverlay == overlay) overlay.FocusInput(); });
        }
        catch (Exception ex) { _status.Text = "挿入カーソルを開けません: " + ex.Message; }
    }

    private void PositionGap()
    {
        if (_gapOverlay is not { } overlay || _editLayer.Bounds.Width <= 0 || _editLayer.Bounds.Height <= 0) return;
        var width = _editLayer.Bounds.Width;
        var height = _editLayer.Bounds.Height;
        var top = height / 2; var left = 4d; var panelWidth = Math.Max(1, width - 8);
        if (_bitmap is { } bitmap && _publication is not null &&
            PageImageTransform.Create(_image.Bounds.Width, _image.Bounds.Height, bitmap.PixelSize.Width,
                bitmap.PixelSize.Height, PreparedPublication.PreviewPixelsPerPoint) is { } transform)
        {
            var paper = _publication.Pages[_page].Paper;
            var rect = transform.ToView(new PaperRect(paper.Margin, overlay.PaperY, paper.Width - 2 * paper.Margin, 0));
            top = rect.Y + _image.Bounds.Y - _editLayer.Bounds.Y;
            left = rect.X + _image.Bounds.X - _editLayer.Bounds.X;
            panelWidth = Math.Clamp(rect.Width, Math.Min(220, width), width);
        }
        overlay.Width = panelWidth; overlay.Height = Math.Min(220, height);
        Canvas.SetLeft(overlay, Math.Clamp(left, 0, Math.Max(0, width - panelWidth)));
        Canvas.SetTop(overlay, Math.Clamp(top, 0, Math.Max(0, height - overlay.Height)));
    }

    private void ChangeGap(PaperGapOverlay overlay)
    {
        if (_gapOverlay != overlay) return;
        try
        {
            if (overlay.Draft.CurrentPart?.Template is null)
                _applyGap(overlay.Draft, overlay.Text);
            overlay.SyncFromDraft(); overlay.Accepted();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void ChangeGapField(PaperGapOverlay overlay, Guid field, string text)
    {
        if (_gapOverlay != overlay) return;
        try { _applyGapField(overlay.Draft, field, text); overlay.Accepted(); }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void FlushGap(PaperGapOverlay overlay)
    {
        if (overlay.Draft.CurrentPart?.Template is null)
            _applyGap(overlay.Draft, overlay.Text);
        overlay.SyncFromDraft();
        foreach (var field in overlay.FieldTexts)
            _applyGapField(overlay.Draft, field.Id, field.Text);
    }

    private void ConvertGap(PaperGapOverlay overlay)
    {
        if (_gapOverlay != overlay) return;
        try
        {
            FlushGap(overlay);
            if (overlay.Draft.CurrentPart?.Template is null) _convertGap(overlay.Draft);
            overlay.SyncFromDraft(); overlay.Accepted();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void CompleteGap(PaperGapOverlay overlay, InputCandidate candidate)
    {
        if (_gapOverlay != overlay) return;
        try
        {
            // Never flush a changed prefix before applying a stale candidate.
            _completeGap(overlay.Draft, candidate, overlay.Text, overlay.Caret,
                overlay.SelectionStart, overlay.SelectionEnd);
            overlay.SyncAfterCompletion(); overlay.Accepted();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void FinishGap(PaperGapOverlay overlay)
    {
        if (_gapOverlay != overlay) return;
        try
        {
            FlushGap(overlay);
            _finishGap(overlay.Draft);
            EndOverlay();
        }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void DiscardGap(PaperGapOverlay overlay)
    {
        if (_gapOverlay != overlay) return;
        try { _finishGap(overlay.Draft); EndOverlay(); }
        catch (Exception ex) { overlay.Report(ex.Message); }
    }

    private void UpdateInsertion()
    {
        _insertion.Children.Clear();
        _insertion.IsVisible = _central;
        if (!_central || IsEditing || !IsCurrent || _rendered is not { } snapshot || _index is null) return;
        var gaps = PageInsertion.Gaps(snapshot, _index, _page);
        if (gaps.IsEmpty)
        {
            _insertion.Children.Add(new TextBlock { Text = "このページはパーツの途中です。挿入はパーツの境界で行えます。", TextWrapping = TextWrapping.Wrap });
            return;
        }
        var selector = new ComboBox { ItemsSource = gaps.Select(g => g.Label).ToArray(), SelectedIndex = 0 };
        var add = new Button { Content = "＋ この位置にパーツを挿入", IsEnabled = !_inserting };
        add.Click += async (_, _) =>
        {
            if (_inserting || IsEditing || !IsCurrent || !ReferenceEquals(snapshot, _rendered) ||
                selector.SelectedIndex < 0 || selector.SelectedIndex >= gaps.Length) return;
            _inserting = true; add.IsEnabled = false;
            try { await _insertPart(snapshot, gaps[selector.SelectedIndex]); }
            catch (Exception ex) { _status.Text = "挿入できません: " + ex.Message; }
            finally { _inserting = false; if (!_disposed && IsCurrent) UpdateInsertion(); }
        };
        _insertion.Children.Add(selector);
        _insertion.Children.Add(add);
    }

    private void DisableNavigation()
    {
        _previous.IsEnabled = false; _next.IsEnabled = false;
        _links.Children.Clear(); _insertion.Children.Clear(); _gapLayer.Children.Clear();
    }

    private void ReleasePublication()
    {
        ClearPaperDrag();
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
        _overlay = null; _gapOverlay = null; _editLayer.Children.Clear();
        ReleasePublication(); _pending = null;
    }
}
