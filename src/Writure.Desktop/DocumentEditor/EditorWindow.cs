using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Input;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Core.Templates;
using Writure.Desktop.PartEditor;
using Writure.Infrastructure.Publishing;

namespace Writure.Desktop.DocumentEditor;

public sealed class EditorWindow : Window
{
    private readonly IProjectLease _lease;
    private readonly TemplateImageCache _imageCache;
    private readonly DocumentSession _session;
    private readonly PageInspector _pageInspector;
    private readonly CheckBox _pageToggle = new() { Content = "ページ構成" };
    private readonly CheckBox _paperToggle = new() { Content = "組版紙面で執筆（試作）" };
    private readonly ScrollViewer _nativeScroll;
    private bool _centralPage;
    private ProjectSnapshot? _pageLabelSnapshot;
    private PagePartIndex? _pageLabels;
    private readonly RecoveryController _recovery;
    private readonly TextBlock _recoveryStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _suggestions = new() { IsVisible = false };
    private Guid? _completionPart;
    private ImmutableArray<InputCandidate> _completionCandidates = [];
    private int _completionIndex;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private const double DipPerPoint = 96.0 / 72;
    private const double GapHeight = 24;
    private readonly StackPanel _parts = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _surface = new();
    private readonly Canvas _fixed = new();
    private readonly Canvas _pageGuides = new() { IsHitTestVisible = false };
    private int _guideCount;
    private readonly TextBox _placementPage = new() { Text = "1", Width = 70 };
    private bool _guideVisible;
    private readonly Dictionary<Guid, Grid> _rows = new();
    private readonly CheckBox _ilToggle = new() { Content = "IL", IsChecked = true };
    private IPointer? _dragPointer;
    private Guid _dragId;
    private long _dragRevision;
    private FlowDrag? _flowDrag;
    private FixedPlacement? _freeCandidate;
    private Border? _ghost;
    private Point _grabOffset;
    private Point _dragStart;
    private bool _dragMoved;
    private readonly Dictionary<Guid, TextBox> _inputs = new();
    private readonly Dictionary<Guid, TextBox> _gapInputs = new();
    private readonly Dictionary<Guid, Canvas> _templateCanvases = new();
    private readonly Dictionary<Guid, string> _sizingDiagnostics = new();
    private readonly Dictionary<(Guid PartId, Guid FieldId), TextBox> _fieldInputs = new();
    private readonly Button _undo = new() { Content = "元に戻す" };
    private readonly Button _redo = new() { Content = "やり直す" };
    private readonly Button _discardButton = new() { Content = "破棄して閉じる", IsVisible = false };
    private Guid? _selected;
    private bool _discard;
    private bool _rendering;

    public EditorWindow(IProjectLease lease, string? warning)
    {
        _lease = lease;
        _imageCache = new TemplateImageCache(lease.ReadImage);
        _session = new DocumentSession(lease.Snapshot);
        _pageInspector = new PageInspector(lease, JumpToPart, JumpToText, UpdatePageLabels,
            BeginPageEdit, ApplyPageEdit, FinishPageEdit, active => _surface.IsEnabled = !active, InsertFromPaperAsync,
            BeginPaperGap, ApplyPaperGap, ApplyPaperGapField, ConvertPaperGap, CompletePaperGap, FinishPaperGap,
            CommitPaperFlow, CommitPaperFree, CommitPaperResize, CommitPaperAssisted, TogglePaperAssisted);
        _recovery = new RecoveryController(lease, _session, message => _recoveryStatus.Text = message);
        Width = 1080; Height = 800; MinWidth = 540; MinHeight = 400;
        var toolbar = new WrapPanel();
        AddButton(toolbar, "保存 (Ctrl+S)", Save);
        var recovery = new Button { Content = "復旧", IsEnabled = _recovery.Store is not null };
        recovery.Click += async (_, _) => await RecoverAsync();
        toolbar.Children.Add(recovery);
        var publish = new Button { Content = "出版プレビュー / PDF", Margin = new Thickness(0, 0, 4, 4) };
        publish.Click += async (_, _) => await PreviewAsync();
        toolbar.Children.Add(publish);
        _pageToggle.Click += (_, _) => ChangeWorkspace(false, _pageToggle.IsChecked == true);
        _paperToggle.Click += (_, _) => ChangeWorkspace(_paperToggle.IsChecked == true, _pageToggle.IsChecked == true);
        toolbar.Children.Add(_pageToggle);
        toolbar.Children.Add(_paperToggle);
        AddButton(toolbar, "＋本文", () => Insert(PartKind.Body));
        AddButton(toolbar, "＋見出し", () => Insert(PartKind.Heading));
        var designer = new Button { Content = "パーツ制作", Margin = new Thickness(0, 0, 4, 4) };
        designer.Click += async (_, _) => await DesignPartAsync();
        toolbar.Children.Add(designer);
        var versions = new Button { Content = "パーツ版管理", Margin = new Thickness(0, 0, 4, 4) };
        versions.Click += async (_, _) => await ManageTemplateVersionsAsync();
        toolbar.Children.Add(versions);
        var assets = new Button { Content = "画像素材", IsEnabled = lease is IImageAssetRepair, Margin = new Thickness(0, 0, 4, 4) };
        assets.Click += async (_, _) => await ManageAssetsAsync();
        toolbar.Children.Add(assets);
        var rules = new Button { Content = "入力規則", Margin = new Thickness(0, 0, 4, 4) };
        rules.Click += async (_, _) => await EditInputRulesAsync();
        toolbar.Children.Add(rules);
        AddButton(toolbar, "名前付き入力を変換", ConvertNamedInput);
        AddButton(toolbar, "本文に変更", () => ChangeKind(PartKind.Body));
        AddButton(toolbar, "見出しに変更", () => ChangeKind(PartKind.Heading));
        var splitBody = new Button { Content = "本文を分割" };
        ToolTip.SetTip(splitBody, "カーソル位置（選択中は選択範囲の先頭）で本文を分割します。文字は削除しません。");
        splitBody.Click += (_, _) => SplitSelectedBody();
        toolbar.Children.Add(splitBody);
        AddButton(toolbar, "選択パーツを削除", Delete);
        toolbar.Children.Add(_ilToggle);
        _ilToggle.Click += (_, _) =>
        {
            CancelDrag();
            _pageInspector.SetIlEnabled(_ilToggle.IsChecked == true);
            RefreshPageGuides();
            _status.Text = _ilToggle.IsChecked == true
                ? "IL ON：流し込みパーツをドラッグして並べ替えます。"
                : "IL OFF：ハンドルをドラッグして自由配置します。切替だけでは配置は変わりません。";
        };
        AddButton(toolbar, "流し込みへ戻す", ReturnToFlow);
        AddButton(toolbar, "選択パーツの補助配置 ON/OFF", ToggleAssistedPlacement);
        AddButton(toolbar, "横並び組版 ON/OFF", ToggleSpatialFlow);
        var guides = new CheckBox { Content = "配置境界" };
        guides.Click += (_, _) =>
        {
            _guideVisible = guides.IsChecked == true;
            RefreshPageGuides();
        };
        toolbar.Children.Add(guides);
        toolbar.Children.Add(new TextBlock { Text = "配置先ページ", VerticalAlignment = VerticalAlignment.Center });
        toolbar.Children.Add(_placementPage);
        AddButton(toolbar, "ページへ自由配置", PlaceOnPage);
        _undo.Click += (_, _) => History(false);
        _redo.Click += (_, _) => History(true);
        toolbar.Children.Add(_undo);
        toolbar.Children.Add(_redo);
        AddButton(toolbar, "閉じる", Close);
        _discardButton.Click += (_, _) => { _discard = true; Close(); };
        toolbar.Children.Add(_discardButton);

        // Continuous native editor with printable-height placement bands.
        // Exact publication page breaks are shown by PageInspector.
        var printable = PaperSize.A4;
        _surface.MinHeight = (printable.Height - 2 * printable.Margin) * DipPerPoint;
        _surface.Children.Add(_parts);
        _surface.Children.Add(_pageGuides);
        _surface.Children.Add(_fixed);
        _parts.SizeChanged += (_, _) => RefreshPageGuides();
        _surface.PointerMoved += OnDragMove;
        _surface.PointerReleased += OnDragRelease;
        _surface.PointerCaptureLost += (_, _) => CancelDrag();
        var paper = new Border
        {
            Width = 210 * 96 / 25.4, MinHeight = 297 * 96 / 25.4,
            Padding = new Thickness(printable.Margin * DipPerPoint), Margin = new Thickness(24),
            Background = Brushes.White, BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = _surface
        };
        _nativeScroll = new ScrollViewer
        {
            Content = paper,
            Background = new SolidColorBrush(Color.Parse("#E4E7EB")),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(toolbar);
        var editorArea = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _pageInspector.Width = 280;
        Grid.SetColumn(_pageInspector, 1);
        editorArea.Children.Add(_nativeScroll);
        editorArea.Children.Add(_pageInspector);
        Grid.SetRow(editorArea, 1); root.Children.Add(editorArea);
        var footer = new StackPanel { Spacing = 4 };
        footer.Children.Add(_suggestions); footer.Children.Add(_status); footer.Children.Add(_recoveryStatus);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        Content = root;

        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Closing += (_, e) =>
        {
            if (_pageInspector.IsEditing)
            {
                e.Cancel = true; _discard = false;
                _status.Text = "紙面編集を終了してから閉じてください。"; return;
            }
            CancelDrag();
            if (!_discard)
            {
                try { FlushInputs(); }
                catch (Exception ex) { e.Cancel = true; _status.Text = "入力を確定できません: " + ex.Message; return; }
            }
            if (!_discard && _session.IsDirty)
            {
                e.Cancel = true;
                _discardButton.IsVisible = true;
                _status.Text = "未保存の変更があります。保存するか、変更を破棄して閉じてください。";
            }
            else _recovery.OnSavedOrDiscarded();
        };
        Closed += (_, _) => { _recovery.Dispose(); _pageInspector.Dispose(); _imageCache.Dispose(); _lease.Dispose(); };
        _status.Text = warning ?? "紙面を直接編集できます。入力規則または @パーツ名 + 半角スペースでパーツに変換。";
        RenderParts(null, false);
    }

    private void ChangeWorkspace(bool central, bool inspectorOpen)
    {
        if (_pageInspector.IsEditing)
        {
            _paperToggle.IsChecked = _centralPage;
            _pageToggle.IsChecked = _pageInspector.IsVisible && !_centralPage;
            _status.Text = "紙面編集を終了するか、開始時の内容に戻してください。";
            return;
        }
        try
        {
            CancelDrag(); FlushInputs();
            SetWorkspace(central, inspectorOpen);
        }
        catch (Exception ex)
        {
            _paperToggle.IsChecked = _centralPage;
            _pageToggle.IsChecked = _pageInspector.IsVisible && !_centralPage;
            _status.Text = "画面を切り替えられません: " + ex.Message;
        }
    }

    private void SetWorkspace(bool central, bool inspectorOpen)
    {
        if (_pageInspector.IsEditing) throw new InvalidOperationException("紙面編集を終了するか、開始時の内容に戻してください。");
        _centralPage = central;
        _paperToggle.IsChecked = central;
        _pageToggle.IsChecked = !central && inspectorOpen;
        _pageToggle.IsEnabled = !central;
        _nativeScroll.IsVisible = !central;
        Grid.SetColumn(_pageInspector, central ? 0 : 1);
        Grid.SetColumnSpan(_pageInspector, central ? 2 : 1);
        _pageInspector.Width = central ? double.NaN : 280;
        _pageInspector.SetPresentation(central);
        _pageInspector.SetOpen(central || inspectorOpen, _session.Snapshot, _selected);
        _status.Text = central
            ? "組版紙面モード：文字をクリックして編集。右余白のハンドルで同一ページ内のIL移動・自由配置ができます。"
            : "連続編集モード";
    }

    private void ReturnToNativeForInput()
    {
        if (_centralPage) SetWorkspace(false, true);
    }

    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 4, 4) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }

    private void RenderParts(Guid? focus, bool restoreFocus = true)
    {
        if (restoreFocus) ReturnToNativeForInput();
        _rendering = true;
        try
        {
            _inputs.Clear();
            _templateCanvases.Clear();
            _sizingDiagnostics.Clear();
            _fieldInputs.Clear();
            _rows.Clear();
            _parts.Children.Clear();
            _fixed.Children.Clear();
            foreach (var part in _session.Snapshot.Parts)
            {
                var id = part.Id;
                Control input;
                if (part.Template is { } reference)
                {
                    var definition = _session.Snapshot.GetInstanceTemplate(part);
                    var canvas = TemplateCanvas.Create(definition, e => definition.ResolveText(e, part),
                        e => CreateFieldInput(part, definition, e), _imageCache.Get);
                    _templateCanvases.Add(id, canvas);
                    input = canvas;
                    RefreshTemplateSizing(id);
                    input.PointerPressed += (_, _) => Select(id);
                }
                else
                {
                    var standard = new TextBox
                    {
                        Text = part.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                        Foreground = Brushes.Black, Background = Brushes.Transparent,
                        BorderThickness = new Thickness(1), Padding = new Thickness(4), IsUndoEnabled = false
                    };
                    StylePart(standard, part.Kind);
                    if (part.Size is { } textSize)
                    {
                        standard.Width = textSize.Width * DipPerPoint;
                        standard.MinHeight = textSize.Height * DipPerPoint;
                        standard.HorizontalAlignment = HorizontalAlignment.Left;
                    }
                    standard.GotFocus += (_, _) => Select(id);
                    standard.TextChanged += (_, _) => OnTextChanged(id, standard);
                    _inputs.Add(id, standard);
                    input = standard;
                }
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*"), MinHeight = 36 };
                var handle = new Border
                {
                    Focusable = true,
                    Background = Brushes.Gainsboro, CornerRadius = new CornerRadius(3),
                    Margin = new Thickness(0, 3, 4, 3),
                    Child = new TextBlock
                    {
                        Text = "⋮⋮", Foreground = Brushes.DimGray,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                ToolTip.SetTip(handle, "クリックで選択 / Deleteで削除 / ドラッグで移動");
                handle.GotFocus += (_, _) => Select(id);
                handle.PointerPressed += (_, e) => BeginDrag(id, row, e);
                row.Children.Add(handle);
                Grid.SetColumn(input, 1);
                row.Children.Add(input);
                _rows.Add(id, row);
                if (part.Placement is { } placement)
                {
                    row.Width = placement.Width * DipPerPoint + 26;
                    Canvas.SetLeft(row, placement.X * DipPerPoint - 26);
                    Canvas.SetTop(row, FreePlacement.SurfaceY(PaperSize.A4, placement) * DipPerPoint);
                    _fixed.Children.Add(row);
                }
            }
            ShowFlow(_session.Snapshot.Parts.Where(p => p.Placement is null)
                .Select(p => p.Id).ToImmutableArray());
            var target = focus.HasValue && _rows.ContainsKey(focus.Value)
                ? focus.Value : _session.Snapshot.Parts[0].Id;
            Select(target);
            if (restoreFocus)
            {
                var targetInput = _inputs.GetValueOrDefault(target);
                var part = _session.Snapshot.Parts.First(p => p.Id == target);
                if (part.Template is { } reference &&
                    _session.Snapshot.GetTemplate(reference).DefaultInput() is { } defaultField)
                    targetInput ??= _fieldInputs.GetValueOrDefault((target, defaultField.Id));
                targetInput ??= _fieldInputs.FirstOrDefault(p => p.Key.PartId == target).Value;
                if (targetInput is not null)
                {
                    targetInput.Focus();
                    targetInput.CaretIndex = targetInput.Text?.Length ?? 0;
                }
            }
        }
        finally { _rendering = false; }
        RefreshPageGuides();
        UpdateState();
        ApplyPageLabels();
    }

    private void ShowFlow(ImmutableArray<Guid> order)
    {
        _gapInputs.Clear();
        _parts.Children.Clear();
        _parts.Children.Add(CreateGap(null));
        foreach (var id in order)
        {
            _parts.Children.Add(_rows[id]);
            _parts.Children.Add(CreateGap(id));
        }
    }

    private Control CreateGap(Guid? after)
    {
        var menu = new MenuFlyout();
        foreach (var kind in Enum.GetValues<PartKind>())
        {
            var item = new MenuItem { Header = kind == PartKind.Body ? "本文" : "見出し" };
            item.Click += (_, _) => RunCommand(() => RenderParts(_session.InsertAfter(after, kind)));
            menu.Items.Add(item);
        }
        foreach (var definition in _session.Snapshot.Definitions.GroupBy(t => t.Id)
                     .Select(g => g.MaxBy(t => t.Version)!))
        {
            var item = new MenuItem { Header = definition.Name };
            item.Click += (_, _) => RunCommand(() => RenderParts(_session.InsertTemplate(after, definition.Reference)));
            menu.Items.Add(item);
        }
        var button = new Button
        {
            Content = "＋", Height = GapHeight, Padding = new Thickness(12, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Foreground = Brushes.SteelBlue,
            BorderThickness = new Thickness(0), Flyout = menu
        };
        ToolTip.SetTip(button, "ここにパーツを挿入（Ctrl+Enterで本文を追加）");
        button.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            {
                RunCommand(() => RenderParts(_session.InsertAfter(after, PartKind.Body)));
                e.Handled = true;
            }
        };
        var input = new TextBox
        {
            Watermark = "ここに入力…", Height = GapHeight, MinHeight = 0,
            FontSize = 12, Padding = new Thickness(3, 0), BorderThickness = new Thickness(0),
            Foreground = Brushes.Black, Background = Brushes.Transparent, AcceptsReturn = false,
            IsUndoEnabled = false
        };
        var key = after ?? Guid.Empty;
        _gapInputs.Add(key, input);
        input.TextChanged += (_, _) =>
        {
            if (_rendering || _dragPointer is not null ||
                !_gapInputs.TryGetValue(key, out var current) || current != input ||
                string.IsNullOrEmpty(input.Text)) return;
            try
            {
                FlushNativeInputs();
                var inserted = _session.InsertGapText(after, input.Text);
                if (inserted is Guid id)
                {
                    RenderParts(id);
                    _discardButton.IsVisible = false;
                    _status.Text = "本文を挿入しました。";
                }
            }
            catch (Exception ex) { _status.Text = "挿入できません（入力欄に保持）: " + ex.Message; }
        };
        var gap = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*"), Height = GapHeight };
        button.Width = 26; button.Padding = new Thickness(0);
        gap.Children.Add(button);
        Grid.SetColumn(input, 1); gap.Children.Add(input);
        return gap;
    }

    private void BeginDrag(Guid id, Grid row, PointerPressedEventArgs e)
    {
        if (_dragPointer is not null || !e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        try
        {
            FlushInputs();
            Select(id);
            var part = _session.Snapshot.Parts.First(p => p.Id == id);
            var point = e.GetPosition(_surface);
            if (part.HasLinkedRegions && _ilToggle.IsChecked != true)
            {
                _status.Text = "連結本文を自由配置へ変更するには領域を解除してください。";
                return;
            }
            if (_ilToggle.IsChecked == true && part.Placement is not null)
            {
                _status.Text = "自由配置パーツをILで動かすには、流し込みへ戻してください。";
                return;
            }

            _dragId = id;
            _dragRevision = _session.Snapshot.Revision;
            _grabOffset = e.GetPosition(row);
            _dragStart = point;
            _dragMoved = false;
            if (_ilToggle.IsChecked == true)
            {
                _flowDrag = new FlowDrag(_dragRevision, _session.Snapshot.Parts
                    .Where(p => p.Placement is null).Select(p => p.Id).ToImmutableArray(), id, point.Y);
            }
            else
            {
                var width = part.Placement?.Width ?? (part.Template is { } reference ? _session.Snapshot.GetInstanceTemplate(part).Width : part.Size?.Width ?? 180);
                _freeCandidate = FreePlacement.FromSurface(PaperSize.A4,
                    (point.X - _grabOffset.X + 26) / DipPerPoint,
                    (point.Y - _grabOffset.Y) / DipPerPoint, width) with { Assisted = part.Placement?.Assisted == true };
                _ghost = new Border
                {
                    Width = _freeCandidate.Width * DipPerPoint, Height = Math.Max(36, row.Bounds.Height),
                    BorderThickness = new Thickness(2), BorderBrush = Brushes.SteelBlue,
                    Background = new SolidColorBrush(Color.FromArgb(40, 70, 130, 180)),
                    IsHitTestVisible = false
                };
                _fixed.Children.Add(_ghost);
                PositionGhost();
            }
            _dragPointer = e.Pointer;
            e.Pointer.Capture(_surface);
            e.Handled = true;
            _status.Text = "ドラッグ中 — Escでキャンセル";
        }
        catch (Exception ex)
        {
            CancelDrag();
            _status.Text = "移動を開始できません: " + ex.Message;
        }
    }

    private void PositionGhost()
    {
        if (_ghost is null || _freeCandidate is null) return;
        Canvas.SetLeft(_ghost, _freeCandidate.X * DipPerPoint);
        Canvas.SetTop(_ghost, FreePlacement.SurfaceY(PaperSize.A4, _freeCandidate) * DipPerPoint);
        _status.Text = $"自由配置先: {_freeCandidate.PageIndex + 1} ページ — Escでキャンセル";
    }

    private void UpdateDrag(Point point)
    {
        if (Math.Abs(point.X - _dragStart.X) > 3 || Math.Abs(point.Y - _dragStart.Y) > 3)
            _dragMoved = true;
        if (!_dragMoved) return;
        if (_flowDrag is { } drag)
        {
            // Use the current permutation and row heights, not stale child offsets
            // during the layout pass immediately following a move.
            var y = GapHeight;
            var centers = new List<FlowCenter>();
            foreach (var id in drag.Order)
            {
                var height = Math.Max(_rows[id].MinHeight, _rows[id].Bounds.Height);
                centers.Add(new FlowCenter(id, y + height / 2));
                y += height + GapHeight;
            }
            if (drag.Move(point.Y, centers))
                ShowFlow(drag.Order);
        }
        else if (_freeCandidate is { } candidate)
        {
            _freeCandidate = FreePlacement.FromSurface(PaperSize.A4,
                (point.X - _grabOffset.X + 26) / DipPerPoint,
                (point.Y - _grabOffset.Y) / DipPerPoint, candidate.Width) with { Assisted = candidate.Assisted };
            PositionGhost();
        }
    }

    private void OnDragMove(object? sender, PointerEventArgs e)
    {
        if (_dragPointer != e.Pointer) return;
        try { UpdateDrag(e.GetPosition(_surface)); }
        catch (Exception ex)
        {
            CancelDrag();
            _status.Text = "ILの移動を中止しました: " + ex.Message;
        }
        e.Handled = true;
    }

    private void OnDragRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragPointer != e.Pointer) return;
        try
        {
            UpdateDrag(e.GetPosition(_surface));
            var id = _dragId;
            var order = _flowDrag?.Order;
            var placement = _freeCandidate;
            var moved = _dragMoved;
            var revision = _dragRevision;
            ClearDrag();
            FlushInputs();
            if (moved && order.HasValue) _session.ReorderFlow(revision, order.Value);
            else if (moved && placement is not null) _session.SetPlacement(revision, id, placement);
            if (moved) RenderParts(id, false);
            if (_rows.TryGetValue(id, out var selectedRow) && selectedRow.Children[0] is Border selectedHandle)
                selectedHandle.Focus();
            _discardButton.IsVisible = false;
            UpdateState();
            _status.Text = moved ? "配置を確定しました。" : "パーツを選択しました。";
        }
        catch (Exception ex)
        {
            CancelDrag();
            RenderParts(_selected, false);
            _status.Text = "配置を変更できません: " + ex.Message;
        }
        e.Handled = true;
    }

    private void ClearDrag()
    {
        var pointer = _dragPointer;
        _dragPointer = null;
        _flowDrag = null;
        _freeCandidate = null;
        if (_ghost is not null) _fixed.Children.Remove(_ghost);
        _ghost = null;
        if (pointer?.Captured == _surface) pointer.Capture(null);
    }

    private void CancelDrag()
    {
        if (_dragPointer is null && _flowDrag is null && _ghost is null) return;
        ClearDrag();
        ShowFlow(_session.Snapshot.Parts.Where(p => p.Placement is null)
            .Select(p => p.Id).ToImmutableArray());
        _status.Text = "移動をキャンセルしました。";
    }

    private void RefreshPageGuides()
    {
        var paper = PaperSize.A4;
        var stride = FreePlacement.PageHeight(paper) * DipPerPoint;
        var fixedCount = _session.Snapshot.Parts.Select(p => (p.Placement?.PageIndex ?? 0) + 1).DefaultIfEmpty(1).Max();
        var flowCount = (int)Math.Clamp(Math.Ceiling(_parts.Bounds.Height / stride), 1, FixedPlacement.MaxPageCount);
        var count = Math.Max(fixedCount, flowCount);
        // The flow panel retains its natural height. Fixed anchors can extend
        // the scroll surface even when no flow text reaches that page.
        var minimum = count * stride;
        if (Math.Abs(_surface.MinHeight - minimum) > 0.1) _surface.MinHeight = minimum;
        _pageGuides.IsVisible = _guideVisible || _ilToggle.IsChecked != true;
        if (!_pageGuides.IsVisible || _guideCount == count) return;
        _guideCount = count;
        _pageGuides.Children.Clear();
        var width = (paper.Width - 2 * paper.Margin) * DipPerPoint;
        for (var page = 0; page < count; page++)
        {
            var marker = new Border { Width = width, Height = 1, Background = Brushes.SteelBlue, Opacity = 0.65 };
            Canvas.SetTop(marker, page * stride);
            _pageGuides.Children.Add(marker);
            var label = new TextBlock { Text = $"p.{page + 1}", FontSize = 11, Foreground = Brushes.SteelBlue };
            Canvas.SetLeft(label, -55);
            Canvas.SetTop(label, page * stride + 2);
            _pageGuides.Children.Add(label);
        }
    }

    private void PlaceOnPage() => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        if (!int.TryParse(_placementPage.Text, out var page) || page < 1 || page > FixedPlacement.MaxPageCount)
            throw new ArgumentException("配置先ページは1〜2000で指定してください。");
        var part = _session.Snapshot.Parts.First(p => p.Id == id);
        var width = part.Placement?.Width ?? (part.Template is { } reference ? _session.Snapshot.GetInstanceTemplate(part).Width : part.Size?.Width ?? 180);
        var placement = FreePlacement.Clamp(PaperSize.A4, part.Placement?.X ?? 0, part.Placement?.Y ?? 0, width, page - 1);
        _session.SetPlacement(_session.Snapshot.Revision, id, placement);
        RenderParts(id, false);
        JumpToPart(id);
        _status.Text = $"{page} ページへ自由配置しました。固定座標として保存します。";
    });

    private void ToggleAssistedPlacement() => RunCommand(() =>
    {
        if (_selected is Guid id) ChangeAssistedPlacement(_session.Snapshot, id);
    });

    private void TogglePaperAssisted(ProjectSnapshot expected, Guid id) => RunCommand(() =>
    {
        if (!ReferenceEquals(expected, _session.Snapshot))
            throw new InvalidOperationException("紙面が変更されました。");
        ChangeAssistedPlacement(expected, id);
    });

    private void ChangeAssistedPlacement(ProjectSnapshot snapshot, Guid id)
    {
        var part = snapshot.Parts.Single(p => p.Id == id);
        if (part.Placement?.Assisted == true)
        {
            _session.SetAssistedPlacement(snapshot, id, false);
            RenderParts(id, false);
            _status.Text = "補助配置 OFF：自由配置へ戻しました。";
            return;
        }
        using var publication = PreparedPublication.Create(snapshot, _lease);
        var plan = publication.ArrangeAssistedConversion(id);
        if (!plan.IsSuccess) throw new InvalidOperationException(plan.Diagnostic);
        _session.CommitAssistedPlacement(snapshot, id, plan.Placement!, plan.Moves);
        RenderParts(id, false);
        _status.Text = "補助配置 ON：紙面の位置を維持し、本文の回り込みと吸着を有効にしました。";
    }

    private void ReturnToFlow() => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        _session.SetPlacement(_session.Snapshot.Revision, id, null);
        RenderParts(id);
    });

    private static void StylePart(TextBox input, PartKind kind)
    {
        input.FontSize = kind == PartKind.Heading ? 28 : 16;
        input.FontWeight = kind == PartKind.Heading ? FontWeight.Bold : FontWeight.Normal;
        input.Watermark = kind == PartKind.Heading ? "見出しを入力" : "本文を入力";
    }

    private void Select(Guid id)
    {
        if (!_rows.ContainsKey(id)) return;
        _selected = id;
        var selectedPart = _session.Snapshot.Parts.First(p => p.Id == id);
        if (selectedPart.Placement is { } fixedPlacement) _placementPage.Text = (fixedPlacement.PageIndex + 1).ToString();
        if (!_rendering)
        {
            RefreshInputSuggestions();
            _pageInspector.Observe(_session.Snapshot, _selected);
        }
        foreach (var row in _rows)
            if (row.Value.Children[0] is Border handle)
                handle.Background = row.Key == id ? Brushes.LightSteelBlue : Brushes.Gainsboro;
        foreach (var pair in _inputs)
            pair.Value.BorderBrush = pair.Key == id ? Brushes.SteelBlue : Brushes.Transparent;
    }

    private void UpdatePageLabels(ProjectSnapshot? snapshot, PagePartIndex? index)
    {
        _pageLabelSnapshot = snapshot; _pageLabels = index;
        ApplyPageLabels();
    }

    private void ApplyPageLabels()
    {
        foreach (var pair in _rows)
        {
            if (pair.Value.Children[0] is not Border handle || handle.Child is not TextBlock label) continue;
            var pages = ReferenceEquals(_pageLabelSnapshot, _session.Snapshot) && _pageLabels is not null
                ? _pageLabels.PagesForPart(pair.Key) : [];
            // Keep the fixed-width handle and native editor geometry unchanged.
            label.Text = "⋮⋮";
            ToolTip.SetTip(handle, pages.IsEmpty ? "クリックで選択 / Deleteで削除 / ドラッグで移動" :
                $"出版ページ: {string.Join(", ", pages.Take(8).Select(p => p + 1))}{(pages.Length > 8 ? "…" : "")} / クリックで選択 / Deleteで削除");
        }
    }

    private void CommitPaperAssisted(PageAssistedDrag drag, PageAssistedPlan preview)
    {
        FlushInputs();
        if (_ilToggle.IsChecked != true || !drag.LastAttemptValid ||
            !ReferenceEquals(drag.Snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書またはIL設定が変更されました。");
        using var publication = PreparedPublication.Create(drag.Snapshot, _lease);
        var plan = publication.ArrangeAssistedMove(drag, drag.Requested);
        if (!plan.IsSuccess || !preview.IsSuccess || plan.Placement != preview.Placement ||
            !plan.Moves.SequenceEqual(preview.Moves) ||
            !plan.Page!.Roots.SequenceEqual(preview.Page!.Roots) ||
            !plan.Page.Commands.SequenceEqual(preview.Page.Commands))
            throw new InvalidOperationException(plan.Diagnostic ?? "補助配置候補が変化しました。");
        _session.CommitAssistedPlacement(drag.Snapshot, drag.PartId, plan.Placement!, plan.Moves);
        try
        {
            RenderParts(drag.PartId, false);
            _discardButton.IsVisible = false;
            _status.Text = $"補助配置を確定しました。近傍移動 {plan.Moves.Length} 個";
        }
        catch (Exception ex)
        {
            _status.Text = "配置は確定済みですが表示更新に失敗しました: " + ex.Message;
            UpdateState();
        }
    }

    private void CommitPaperResize(PageResizeDrag drag, PageResizePlan preview)
    {
        FlushInputs();
        if (!ReferenceEquals(drag.Snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。最新の紙面からやり直してください。");
        // Rebuild the plan using a fresh complete publication and reject
        // a changed measurement or changed neighbor set before any commit.
        using var publication = PreparedPublication.Create(drag.Snapshot, _lease);
        var plan = publication.ArrangeAssistedResize(drag, drag.Candidate, _ilToggle.IsChecked == true);
        if (!plan.IsSuccess || !preview.IsSuccess || !plan.Moves.SequenceEqual(preview.Moves) ||
            (!plan.Page!.Roots.SequenceEqual(preview.Page!.Roots) ||
             !plan.Page.Commands.SequenceEqual(preview.Page.Commands)))
            throw new InvalidOperationException(plan.Diagnostic ?? "リサイズ候補が変化しました。やり直してください。");
        _session.SetAssistedResize(drag.Snapshot, drag.PartId, drag.SizeFor(drag.Candidate),
            drag.PlacementFor(drag.Candidate), plan.Moves);
        try
        {
            RenderParts(drag.PartId, false);
            _discardButton.IsVisible = false;
            _status.Text = plan.Moves.IsEmpty ? "寸法を確定しました。" :
                $"寸法と近傍パーツ {plan.Moves.Length} 個の位置を確定しました。";
        }
        catch (Exception ex)
        {
            _status.Text = "寸法と配置は確定済みですが表示更新に失敗しました: " + ex.Message;
            UpdateState();
        }
    }

    private PaperGapDraft BeginPaperGap(ProjectSnapshot snapshot, Guid? after)
    {
        CancelDrag(); FlushInputs();
        if (!ReferenceEquals(snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。再組版してください。");
        return new PaperGapDraft(snapshot, after);
    }

    private void ApplyPaperGap(PaperGapDraft draft, string text)
    {
        draft.Apply(_session, text);
        if (draft.PartId is Guid id) _selected = id;
        _discardButton.IsVisible = false;
        UpdateState();
    }

    private void ApplyPaperGapField(PaperGapDraft draft, Guid field, string text)
    {
        draft.ApplyField(_session, field, text);
        _discardButton.IsVisible = false;
        UpdateState();
    }

    private void ConvertPaperGap(PaperGapDraft draft)
    {
        draft.ConvertNamed(_session);
        _discardButton.IsVisible = false;
        UpdateState();
    }

    private void CompletePaperGap(PaperGapDraft draft, InputCandidate candidate, string nativeText,
        int caret, int selectionStart, int selectionEnd)
    {
        draft.ApplyCandidate(_session, candidate, nativeText, caret, selectionStart, selectionEnd);
        _discardButton.IsVisible = false;
        UpdateState();
    }

    private void ToggleSpatialFlow() => RunCommand(() =>
    {
        var enabled = !_session.Snapshot.SpatialFlow;
        var proposed = _session.Snapshot with { SpatialFlow = enabled };
        using (var validation = PreparedPublication.Create(proposed, _lease)) { }
        _session.SetSpatialFlow(enabled);
        RenderParts(_selected, false);
        _status.Text = enabled ? "横並び組版 ON：自作パーツは寸法を維持して行内に配置します。" : "横並び組版 OFF：従来の縦方向組版です。";
    });

    private void CommitPaperFlow(ProjectSnapshot snapshot, Guid id, ImmutableArray<Guid> order)
    {
        FlushInputs();
        if (_ilToggle.IsChecked != true || !ReferenceEquals(snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書またはIL設定が変更されました。");
        _session.ReorderFlow(snapshot.Revision, order);
        try { RenderParts(id, false); _discardButton.IsVisible = false; }
        catch (Exception ex)
        {
            _status.Text = "配置は確定済みですが表示更新に失敗しました: " + ex.Message;
            UpdateState();
        }
    }

    private void CommitPaperFree(ProjectSnapshot snapshot, Guid id, FixedPlacement placement)
    {
        FlushInputs();
        if (_ilToggle.IsChecked == true || !ReferenceEquals(snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書またはIL設定が変更されました。");
        var index = snapshot.Parts.IndexOf(snapshot.Parts.First(p => p.Id == id));
        var proposed = snapshot with { Parts = snapshot.Parts.SetItem(index, snapshot.Parts[index] with { Placement = placement }) };
        // Verify the full layout before writing the model. Failed measurements
        // or missing assets must not create an unpublishable placement.
        using (var validation = PreparedPublication.Create(proposed, _lease)) { }
        _session.SetPlacement(snapshot.Revision, id, placement);
        try { RenderParts(id, false); _discardButton.IsVisible = false; }
        catch (Exception ex)
        {
            _status.Text = "配置は確定済みですが表示更新に失敗しました: " + ex.Message;
            UpdateState();
        }
    }

    private void FinishPaperGap(PaperGapDraft draft)
    {
        RenderParts(draft.PartId ?? _selected, false);
        _discardButton.IsVisible = false;
    }

    private async Task InsertFromPaperAsync(ProjectSnapshot snapshot, PageInsertionTarget gap)
    {
        CancelDrag(); FlushInputs();
        if (!ReferenceEquals(snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。再組版して挿入位置を選び直してください。");
        var dialog = new PageInsertWindow(snapshot, gap.Label, (kind, text, template, fields) =>
        {
            var id = _session.InsertPaperPart(snapshot, gap.After, kind, text, template, fields);
            // Insertion is already committed. Do not invite a duplicate retry
            // if rebuilding the continuous controls fails.
            try { RenderParts(id, false); _discardButton.IsVisible = false; }
            catch (Exception ex)
            {
                _status.Text = "挿入済みですが表示更新に失敗しました: " + ex.Message;
                UpdateState();
            }
        });
        await dialog.ShowDialog(this);
    }

    private PageEditDraft BeginPageEdit(ProjectSnapshot snapshot, PageTextTarget target, PageInputRegion? region)
    {
        CancelDrag(); FlushInputs();
        if (!ReferenceEquals(snapshot, _session.Snapshot))
            throw new InvalidOperationException("文書が変更されています。再組版してください。");
        var draft = new PageEditDraft(snapshot, target, region);
        Select(target.PartId);
        return draft;
    }

    private void ApplyPageEdit(PageEditDraft draft, string text)
    {
        draft.Apply(_session, text);
        // Hidden continuous controls are intentionally left alone until finish.
        // FlushInputs rejects every competing command while an overlay exists.
        _discardButton.IsVisible = false;
        UpdateState();
    }

    private void FinishPageEdit(PageEditDraft draft)
    {
        // If rebuilding fails, keep the overlay and command lock active.
        RenderParts(draft.Target.PartId, false);
        _discardButton.IsVisible = false;
    }

    private void JumpToText(ProjectSnapshot snapshot, PageTextTarget target)
    {
        if (!ReferenceEquals(snapshot, _session.Snapshot)) return;
        var part = snapshot.Parts.FirstOrDefault(p => p.Id == target.PartId);
        if (part is null) return;
        var input = target.FieldId is Guid field
            ? _fieldInputs.GetValueOrDefault((part.Id, field)) : _inputs.GetValueOrDefault(part.Id);
        var text = target.FieldId is Guid fieldId
            ? part.FieldValues?.FirstOrDefault(f => f.ElementId == fieldId)?.Text : part.Text;
        if (input is null || text is null || input.Text != text || target.Start < 0 || target.Start > text.Length)
        {
            _status.Text = "入力状態が変更されています。再組版してから移動してください。";
            return;
        }
        ReturnToNativeForInput();
        Select(part.Id);
        if (!input.Focus()) return;
        input.SelectionStart = target.Start;
        input.SelectionEnd = target.Start;
        input.CaretIndex = target.Start;
        input.BringIntoView();
        _status.Text = "選択した出版ページの入力位置へ移動しました。";
    }

    private void JumpToPart(Guid id)
    {
        if (!_rows.TryGetValue(id, out var row)) return;
        ReturnToNativeForInput();
        Select(id);
        var input = _inputs.GetValueOrDefault(id) ?? _fieldInputs.FirstOrDefault(p => p.Key.PartId == id).Value;
        if (input is not null) input.Focus();
        row.BringIntoView();
    }

    private TextBox CreateFieldInput(DocumentPart part, TemplateDefinition definition, TemplateElement element)
    {
        var key = (part.Id, element.Id);
        var box = new TextBox
        {
            Text = definition.ResolveText(element, part), Watermark = element.Placeholder ?? "文字を入力",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = element.FontSize * DipPerPoint,
            Foreground = TemplateCanvas.Brush(element.Color), Background = Brushes.Transparent,
            FontWeight = element.Bold ? FontWeight.Bold : FontWeight.Normal,
            Padding = new Thickness(0), BorderThickness = new Thickness(1), IsUndoEnabled = false
        };
        box.GotFocus += (_, _) => Select(part.Id);
        box.TextChanged += (_, _) =>
        {
            if (_rendering || !_fieldInputs.TryGetValue(key, out var current) || current != box) return;
            try
            {
                _session.ReplaceFieldText(part.Id, element.Id, box.Text ?? "");
                RefreshTemplateSizing(part.Id);
                _discardButton.IsVisible = false; UpdateState();
            }
            catch (Exception ex) { _status.Text = "入力欄を編集できません: " + ex.Message; }
        };
        _fieldInputs.Add(key, box);
        return box;
    }

    private void RefreshTemplateSizing(Guid id)
    {
        if (!_templateCanvases.TryGetValue(id, out var canvas)) return;
        var part = _session.Snapshot.Parts.First(p => p.Id == id);
        var definition = _session.Snapshot.GetInstanceTemplate(part);
        var paper = PaperSize.A4;
        var width = part.Placement?.Width ?? paper.Width - 2 * paper.Margin;
        var height = paper.Height - 2 * paper.Margin - (part.Placement?.Y ?? 0);
        if (part.Placement is null && definition.Elements.Any(e => e.Sizing is TextSizing.WrapGrow or TextSizing.FreeWidth))
            height *= PaginatedLayout.DefaultPageLimit;
        var diagnostic = TemplateCanvas.ApplySizing(canvas, definition, e => definition.ResolveText(e, part), part.Size is null ? width : Math.Min(width, definition.Width), height);
        if (diagnostic is null)
        {
            var hadError = _sizingDiagnostics.Remove(id);
            ToolTip.SetTip(canvas, definition.Name);
            if (hadError) _status.Text = "パーツの自動調整を更新しました。";
        }
        else
        {
            _sizingDiagnostics[id] = diagnostic;
            ToolTip.SetTip(canvas, diagnostic);
            _status.Text = $"自動調整を保留しました（入力内容は保持）: {diagnostic}";
        }
    }

    private bool _rulesOpen;
    private async Task EditInputRulesAsync()
    {
        if (_rulesOpen) return;
        _rulesOpen = true;
        try
        {
            CancelDrag(); FlushInputs();
            var revision = _session.Snapshot.Revision;
            var result = await new InputRulesWindow(_session.Snapshot)
                .ShowDialog<ImmutableArray<InputRule>?>(this);
            if (result is { } overrides)
            {
                if (_session.Snapshot.Revision != revision)
                    throw new InvalidOperationException("文書が変更されました。入力規則を開き直してください。");
                _session.ReplaceInputRules(overrides);
                _status.Text = "入力規則を適用しました。既存パーツは変更されません。";
            }
        }
        catch (Exception ex) { _status.Text = "入力規則を更新できません: " + ex.Message; }
        finally { _rulesOpen = false; UpdateState(); }
    }

    private async Task ManageTemplateVersionsAsync()
    {
        if (_designOpen) return;
        _designOpen = true;
        try
        {
            CancelDrag(); FlushInputs();
            var revision = _session.Snapshot.Revision;
            var selected = _selected;
            var request = await new TemplateVersionsWindow(_session.Snapshot, selected)
                .ShowDialog<VersionRequest?>(this);
            if (request is null) return;
            if (_session.Snapshot.Revision != revision)
                throw new InvalidOperationException("文書が変更されました。版管理を開き直してください。");
            if (request.Action == VersionAction.Edit)
            {
                var latest = TemplateVersions.Latest(_session.Snapshot, request.TemplateId);
                var result = await new PartEditorWindow(latest, _lease.ReadImage).ShowDialog<PartEditorResult?>(this);
                if (result is null) return;
                if (_session.Snapshot.Revision != revision)
                    throw new InvalidOperationException("文書が変更されました。新版登録をやり直してください。");
                var probe = new DocumentSession(_session.Snapshot);
                probe.RegisterTemplateVersion(result.Definition);
                foreach (var pair in result.Images)
                    if (_lease.StoreImage(pair.Value) != pair.Key)
                        throw new InvalidDataException("画像素材の識別子が一致しません。");
                _session.RegisterTemplateVersion(result.Definition);
                _status.Text = $"v{result.Definition.Version} を登録しました。既存パーツは旧版のままです。";
            }
            else
            {
                if (request.Action == VersionAction.ApplySelected && selected is null)
                    throw new InvalidOperationException("反映対象が選択されていません。");
                _session.ApplyLatestTemplate(request.TemplateId,
                    request.Action == VersionAction.ApplySelected ? selected : null);
                RenderParts(selected, false);
                _status.Text = "最新版を反映しました。元に戻すことができます。";
            }
            _discardButton.IsVisible = false;
        }
        catch (Exception ex) { _status.Text = "パーツ版管理: " + ex.Message; }
        finally { _designOpen = false; UpdateState(); }
    }

    private bool _designOpen;
    private async Task DesignPartAsync()
    {
        if (_designOpen) return;
        _designOpen = true;
        try
        {
            CancelDrag(); FlushInputs();
            var result = await new PartEditorWindow().ShowDialog<PartEditorResult?>(this);
            if (result is not null)
            {
                var definition = result.Definition;
                // Validate the entire proposed document before creating immutable assets.
                var probe = new DocumentSession(_session.Snapshot);
                probe.RegisterTemplate(definition);
                foreach (var pair in result.Images)
                    if (_lease.StoreImage(pair.Value) != pair.Key)
                        throw new InvalidDataException("画像素材の識別子が一致しません。");
                _session.RegisterTemplate(definition);
                RenderParts(_selected, false);
                _status.Text = $"パーツ {definition.Name} を登録しました。＋メニューまたは @パーツ名 で挿入できます。";
            }
        }
        catch (Exception ex) { _status.Text = "パーツを登録できません: " + ex.Message; }
        finally { _designOpen = false; UpdateState(); }
    }

    private void OnTextChanged(Guid id, TextBox input)
    {
        // Ignore events queued by controls that have already been replaced.
        if (_rendering || !_inputs.TryGetValue(id, out var current) || current != input) return;
        try
        {
            var text = input.Text ?? "";
            var result = _session.ReplacePartText(id, text, interpretTrigger: true);
            if (result.Template is not null)
            {
                RenderParts(id);
                _status.Text = "パーツを展開しました。";
                _discardButton.IsVisible = false;
                UpdateState();
                return;
            }
            if (result.Text != text)
            {
                input.Text = result.Text;
                input.CaretIndex = result.Text.Length;
            }
            StylePart(input, result.Kind);
            _discardButton.IsVisible = false;
            UpdateState();
        }
        catch (Exception ex)
        {
            _status.Text = "編集できません: " + ex.Message;
        }
    }

    // Flush pending TextChanged events before commands, without interpreting pasted prefixes.
    private void FlushNativeInputs()
    {
        foreach (var pair in _inputs)
            _session.ReplacePartText(pair.Key, pair.Value.Text ?? "");
        foreach (var pair in _fieldInputs)
            _session.ReplaceFieldText(pair.Key.PartId, pair.Key.FieldId, pair.Value.Text ?? "");
    }

    private void FlushInputs()
    {
        if (_pageInspector.IsEditing) throw new InvalidOperationException("紙面編集を終了するか、開始時の内容に戻してください。");
        FlushNativeInputs();
        // TextChanged can be deferred by the framework. Do not lose text if a
        // command/save/close arrives before the first gap event is delivered.
        Guid? inserted = null;
        foreach (var pair in _gapInputs.ToArray())
        {
            if (string.IsNullOrEmpty(pair.Value.Text)) continue;
            var id = _session.InsertGapText(pair.Key == Guid.Empty ? null : pair.Key, pair.Value.Text);
            if (id is not null)
            {
                inserted = id;
                pair.Value.Text = "";
            }
        }
        if (inserted is Guid target) RenderParts(target, false);
    }

    private void ConvertNamedInput() => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        _session.ConvertNamedInput(id);
        RenderParts(id);
        _status.Text = "名前付きパーツを展開しました。";
    });

    private void Insert(PartKind kind) => RunCommand(() =>
        RenderParts(_session.InsertAfter(_selected, kind)));

    private void ChangeKind(PartKind kind) => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        _session.ChangeKind(id, kind);
        RenderParts(id);
    });

    private void SplitSelectedBody()
    {
        if (_centralPage)
        {
            _status.Text = "本文の分割は連続編集画面で行ってください。";
            return;
        }
        if (_selected is not Guid id || !_inputs.TryGetValue(id, out var input))
        {
            _status.Text = "分割する本文を選択してください。";
            return;
        }
        var offset = input.SelectionStart;
        RunCommand(() =>
        {
            var suffix = _session.SplitBody(_session.Snapshot, id, offset);
            RenderParts(suffix);
            _status.Text = "本文を分割しました。前後のブロックは独立して編集・リサイズできます。";
        });
    }

    private void Delete() => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        _session.Delete(id);
        RenderParts(null);
        _status.Text = "パーツを削除しました。元に戻すことができます。";
    });

    private void History(bool redo) => RunCommand(() =>
    {
        if (redo ? _session.Redo() : _session.Undo()) RenderParts(_selected);
    });

    private void RunCommand(Action command)
    {
        try { CancelDrag(); FlushInputs(); command(); _discardButton.IsVisible = false; UpdateState(); }
        catch (Exception ex) { _status.Text = "操作できません: " + ex.Message; }
    }

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (_pageInspector.IsDragging)
        {
            if (e.Key == Key.Escape) { _pageInspector.CancelPaperDrag(); e.Handled = true; }
            return;
        }
        if (_pageInspector.IsEditing) return; // native overlay editing and IME own keys
        if (_dragPointer is not null)
        {
            if (e.Key == Key.Escape) { CancelDrag(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            MoveWritingFocus(e.KeyModifiers == KeyModifiers.Shift))
        {
            e.Handled = true; return;
        }
        // Delete only removes an instance when its dedicated selection handle
        // owns keyboard focus. TextBox Delete remains native in every field.
        if (_selected is Guid selected && _rows.TryGetValue(selected, out var row))
        {
            var handleFocused = row.Children[0] is Border handle && handle.IsFocused;
            var inputFocused = (_inputs.TryGetValue(selected, out var input) && input.IsFocused) ||
                _fieldInputs.Any(p => p.Key.PartId == selected && p.Value.IsFocused);
            if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None && handleFocused)
            {
                Delete(); e.Handled = true; return;
            }
            if (e.Key == Key.Enter && (handleFocused || inputFocused) &&
                (e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)))
            {
                RunCommand(() => RenderParts(e.KeyModifiers.HasFlag(KeyModifiers.Shift)
                    ? _session.InsertBefore(selected, PartKind.Body)
                    : _session.InsertAfter(selected, PartKind.Body)));
                e.Handled = true; return;
            }
        }
        // Only explicit modified shortcuts are intercepted. Ordinary arrows,
        // Enter, Tab and IME navigation remain native text input.
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt) &&
            e.Key is Key.Up or Key.Down or Key.Enter)
        {
            e.Handled = HandleCompletionKey(e.Key);
            return;
        }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (e.Key == Key.S) Save();
        else if (e.Key == Key.Z) History(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key == Key.Y) History(true);
        else return;
        e.Handled = true;
    }

    private bool MoveWritingFocus(bool reverse)
    {
        WritingTarget? current = null;
        foreach (var pair in _gapInputs)
            if (pair.Value.IsFocused && string.IsNullOrEmpty(pair.Value.Text))
                current = new(pair.Key == Guid.Empty ? null : pair.Key, IsGap: true);
        foreach (var pair in _inputs)
            if (pair.Value.IsFocused && pair.Value.Text == _session.Snapshot.Parts.First(p => p.Id == pair.Key).Text)
                current = new(pair.Key);
        foreach (var pair in _fieldInputs)
            if (pair.Value.IsFocused)
                current = new(pair.Key.PartId, pair.Key.FieldId);
        if (current is not { } from || WritingNavigation.Adjacent(_session.Snapshot, from, reverse) is not { } next)
            return false;
        TextBox? target = next.IsGap ? _gapInputs.GetValueOrDefault(next.PartId ?? Guid.Empty) :
            next.PartId is Guid id ? next.FieldId is Guid field ? _fieldInputs.GetValueOrDefault((id, field)) :
                _inputs.GetValueOrDefault(id) : null;
        if (target is null || !target.Focus()) return false;
        target.BringIntoView();
        return true;
    }

    private bool HandleCompletionKey(Key key)
    {
        if (_selected is not Guid id || !_inputs.TryGetValue(id, out var input) || !input.IsFocused ||
            _session.Snapshot.Parts.FirstOrDefault(p => p.Id == id) is not { } part ||
            input.Text != part.Text) return false;
        var candidates = InputCompletion.SuggestAtCaret(part, _session.Snapshot, input.CaretIndex,
            input.SelectionStart, input.SelectionEnd);
        if (candidates.IsEmpty) return false;
        if (_completionPart != id || !_completionCandidates.SequenceEqual(candidates))
        {
            _completionPart = id; _completionCandidates = candidates; _completionIndex = 0;
        }
        if (key == Key.Enter) ApplyCompletion(id, candidates[_completionIndex]);
        else
        {
            _completionIndex = (_completionIndex + (key == Key.Down ? 1 : -1) + candidates.Length) % candidates.Length;
            RefreshInputSuggestions();
        }
        return true;
    }

    private void ApplyCompletion(Guid id, InputCandidate candidate) => RunCommand(() =>
    {
        if (_selected != id) throw new InvalidOperationException("選択中のパーツが変わりました。");
        _session.ApplyInputCandidate(id, candidate);
        RenderParts(id);
    });

    private void RefreshInputSuggestions()
    {
        _suggestions.Children.Clear();
        _suggestions.IsVisible = false;
        if (_selected is not Guid id ||
            _session.Snapshot.Parts.FirstOrDefault(p => p.Id == id) is not { } part)
        {
            _completionPart = null; _completionCandidates = []; _completionIndex = 0;
            return;
        }
        var candidates = InputCompletion.Suggest(part, _session.Snapshot);
        if (_completionPart != id || !_completionCandidates.SequenceEqual(candidates))
        {
            _completionPart = id; _completionCandidates = candidates; _completionIndex = 0;
        }
        if (candidates.IsEmpty) return;
        _suggestions.Children.Add(new TextBlock { Text = "入力候補 (Ctrl+Alt+↑↓ / Enter):", VerticalAlignment = VerticalAlignment.Center });
        for (var i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            var button = new Button
            {
                Content = (i == _completionIndex ? "● " : "") + candidate.Label,
                Margin = new Thickness(0, 0, 4, 4)
            };
            button.Click += (_, _) => ApplyCompletion(id, candidate);
            _suggestions.Children.Add(button);
        }
        _suggestions.IsVisible = true;
    }

    private void UpdateState()
    {
        Title = _session.Snapshot.Name + (_session.IsDirty ? " *" : "") + " — Writure";
        _undo.IsEnabled = _session.CanUndo;
        _redo.IsEnabled = _session.CanRedo;
        RefreshInputSuggestions();
        _pageInspector.Observe(_session.Snapshot, _selected);
    }

    private bool _previewOpen;

    private async Task PreviewAsync()
    {
        if (_previewOpen) return;
        CancelDrag();
        _previewOpen = true;
        try
        {
            FlushInputs();
            UpdateState();
            using var publication = PreparedPublication.Create(_session.Snapshot, _lease);
            var preview = new PublicationWindow(publication, _session.IsDirty);
            await preview.ShowDialog(this);
        }
        catch (Exception ex)
        {
            _status.Text = "出版できません。執筆内容は保持されています: " + ex.Message;
        }
        finally { _previewOpen = false; }
    }

    private bool _assetsOpen;
    private async Task ManageAssetsAsync()
    {
        if (_assetsOpen || _lease is not IImageAssetRepair repair) return;
        _assetsOpen = true;
        try
        {
            CancelDrag(); FlushInputs();
            var window = new ImageAssetsWindow(repair, _session.Snapshot);
            await window.ShowDialog<bool>(this);
            if (window.Changed)
            {
                // Refresh even if the document revision itself did not change.
                _imageCache.Dispose();
                RenderParts(_selected, false);
                _pageInspector.InvalidateAssets(_session.Snapshot, _selected);
                _status.Text = "画像素材を再読み込みしました。";
            }
        }
        catch (Exception ex) { _status.Text = "画像素材を管理できません: " + ex.Message; }
        finally { _assetsOpen = false; UpdateState(); }
    }

    private bool _recoveryOpen;
    private async Task RecoverAsync()
    {
        if (_recoveryOpen || _recovery.Store is not { } store) return;
        _recoveryOpen = true;
        _recovery.Pause();
        try
        {
            CancelDrag(); FlushInputs();
            var revision = _session.Snapshot.Revision;
            var choice = await new RecoveryWindow(store).ShowDialog<RecoveryChoice?>(this);
            if (choice is null) return;
            if (_session.Snapshot.Revision != revision)
                throw new InvalidOperationException("文書が変更されました。復旧を開き直してください。");
            if (choice.DiscardDraft) _recovery.Discard();
            else if (choice.Snapshot is { } snapshot)
            {
                _session.RestoreContent(snapshot);
                if (choice.IsDraft) _recovery.AcceptDraft();
                RenderParts(_selected, false);
                _status.Text = "復元しました。保存するまで元の保存世代は変更されません。";
            }
            _recoveryStatus.Text = _recovery.Unresolved ? "回復データの確認待ちです。" : "";
            UpdateState();
        }
        catch (Exception ex) { _recoveryStatus.Text = "復旧できません: " + ex.Message; }
        finally { _recoveryOpen = false; _recovery.Resume(); }
    }

    private void Save()
    {
        try
        {
            CancelDrag();
            FlushInputs();
            var snapshot = _session.Snapshot;
            _lease.Save(snapshot);
            _session.MarkSaved(snapshot.Revision);
            _recovery.OnSavedOrDiscarded();
            _status.Text = "保存しました。";
            _discardButton.IsVisible = false;
            UpdateState();
        }
        catch (Exception ex)
        {
            _status.Text = "保存できません。編集中の内容は保持されています: " + ex.Message;
            UpdateState();
        }
    }
}
