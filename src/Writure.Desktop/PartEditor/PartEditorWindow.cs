using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Writure.Core.Ports;
using Writure.Infrastructure.Graphics;
using Avalonia.Media;
using Writure.Core.Templates;
using Writure.Core.Layout;

namespace Writure.Desktop.PartEditor;

internal sealed record PartEditorResult(TemplateDefinition Definition, IReadOnlyDictionary<string, byte[]> Images);

// A draft is local to this window. No project mutation occurs until validation and confirmation.
internal sealed class PartEditorWindow : Window
{
    private readonly Guid _id;
    private readonly int _version;
    private readonly List<TemplateElement> _elements = [];
    private readonly Dictionary<string, byte[]> _images = new();
    private readonly TemplateImageCache _imageCache;
    private bool _loading;
    private bool _picking;
    private Canvas? _canvas;
    private IPointer? _dragPointer;
    private TemplateElement? _dragStartElement;
    private TemplateElement? _dragCandidate;
    private Point _dragStartPoint;
    private bool _resizing;
    private Border? _outline;
    private Border? _resizeHandle;
    private readonly Slider _fontSlider = new() { Minimum = 6, Maximum = 72, Value = 12, TickFrequency = 1, IsSnapToTickEnabled = true };
    private readonly Dictionary<TextBox, Slider> _dimensionSliders = new();
    private readonly TextBox _name = new() { Text = "Note" };
    private readonly TextBox _width = new() { Text = "240" };
    private readonly TextBox _height = new() { Text = "100" };
    private readonly ListBox _list = new() { Height = 120 };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { "文字", "矩形", "画像（追加ボタン専用）" }, SelectedIndex = 0 };
    private readonly TextBox _x = new() { Text = "8" };
    private readonly TextBox _y = new() { Text = "8" };
    private readonly TextBox _w = new() { Text = "224" };
    private readonly TextBox _h = new() { Text = "32" };
    private readonly TextBox _color = new() { Text = "#222222" };
    private readonly TextBox _text = new() { Text = "", AcceptsReturn = true, Height = 64 };
    private readonly TextBox _field = new() { Watermark = "空欄なら固定文字" };
    private readonly TextBox _placeholder = new() { Watermark = "文字を入力（未指定時）" };
    private readonly CheckBox _defaultInput = new() { Content = "既定入力欄（短縮入力・初期フォーカス）" };
    private readonly TextBox _size = new() { Text = "12" };
    private readonly CheckBox _bold = new() { Content = "太字" };
    private readonly ComboBox _sizing = new()
    {
        ItemsSource = new[] { "手動固定", "文字サイズを自動縮小", "固定幅・高さを自動拡張", "自由幅・上限後に折り返し" },
        SelectedIndex = 0
    };
    private readonly TextBox _minimumFont = new() { Text = "6" };
    private readonly TextBox _maximumWidth = new() { Text = "240" };
    private readonly TextBlock _sizingStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _preview = new() { Background = Brushes.White, BorderBrush = Brushes.Gray,
        BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(2) };

    public PartEditorWindow(TemplateDefinition? previous = null, Func<string, byte[]>? readExisting = null)
    {
        _id = previous?.Id ?? Guid.NewGuid();
        _version = previous is null ? 1 : checked(previous.Version + 1);
        _imageCache = new TemplateImageCache(id => _images.TryGetValue(id, out var bytes)
            ? bytes : readExisting?.Invoke(id) ?? throw new FileNotFoundException("画像素材がありません。"));
        Closed += (_, _) => _imageCache.Dispose();
        Title = previous is null ? "パーツ制作 — Writure" : $"パーツ編集（v{previous.Version} → v{_version}） — Writure"; Width = 1000; Height = 760; MinWidth = 650;
        var form = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        AddField(form, "パーツ名（空白なし）", _name);
        AddSliderField(form, "ルート幅 (pt)", _width);
        AddSliderField(form, "ルート高さ (pt)", _height);
        form.Children.Add(new TextBlock { Text = "要素（上から描画順）" });
        form.Children.Add(_list);
        _list.SelectionChanged += (_, _) => LoadSelected();
        var add = new WrapPanel();
        Button(add, "文字を追加", () => AddElement(ElementKind.Text));
        Button(add, "矩形を追加", () => AddElement(ElementKind.Rectangle));
        var addImage = new Button { Content = "画像を追加" };
        addImage.Click += async (_, _) => await AddImageAsync();
        add.Children.Add(addImage);
        Button(add, "削除", Delete);
        Button(add, "前へ", () => Move(-1));
        Button(add, "後へ", () => Move(1));
        form.Children.Add(add);
        AddField(form, "種類", _kind);
        AddField(form, "X (pt)", _x); AddField(form, "Y (pt)", _y);
        AddSliderField(form, "幅 (pt)", _w); AddSliderField(form, "高さ (pt)", _h);
        AddField(form, "色 (#RRGGBB)", _color);
        AddField(form, "固定文字 / 入力欄の初期値", _text);
        AddField(form, "入力欄名", _field);
        AddField(form, "プレースホルダー（編集専用）", _placeholder);
        form.Children.Add(_defaultInput);
        _defaultInput.Click += (_, _) => LiveUpdate();
        AddField(form, "文字サイズ (pt)", _size);
        form.Children.Add(_fontSlider);
        form.Children.Add(_bold);
        AddField(form, "文字のサイズ調整方式", _sizing);
        AddSliderField(form, "最小文字サイズ (pt・自動縮小時)", _minimumFont);
        AddSliderField(form, "最大幅 (pt・自由幅時)", _maximumWidth);
        _sizing.SelectionChanged += (_, _) => LiveUpdate();
        foreach (var box in new[] { _name, _width, _height, _x, _y, _w, _h, _color, _text, _field, _placeholder, _size, _minimumFont, _maximumWidth })
            box.TextChanged += (_, _) => LiveUpdate();
        _bold.Click += (_, _) => LiveUpdate();
        _kind.SelectionChanged += (_, _) => LiveUpdate();
        _fontSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property != Slider.ValueProperty || _loading) return;
            _size.Text = N(_fontSlider.Value);
        };
        Button(form, "要素の変更を適用", () => Try(() => { ApplyElement(); Refresh(); }));
        Button(form, "ルート設定・プレビュー更新", () => Try(() => { ApplyElement(); Refresh(); }));
        var right = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        right.Children.Add(new TextBlock { Text = "プレビュー（青枠をドラッグして移動、右下でリサイズ）", FontWeight = FontWeight.Bold });
        right.Children.Add(_preview);
        right.Children.Add(_sizingStatus);
        right.Children.Add(_status);
        var buttons = new WrapPanel();
        Button(buttons, previous is null ? "登録" : "新版として登録", () => Try(() =>
        {
            if (_picking || _dragPointer is not null) return;
            ApplyElement(); var result = Build(); result.Validate();
            var used = result.Elements.Select(e => e.ImageId).OfType<string>().Distinct().Where(_images.ContainsKey)
                .ToDictionary(id => id, id => _images[id]);
            Close(new PartEditorResult(result, used));
        }));
        Button(buttons, "キャンセル", () => Close(null));
        right.Children.Add(buttons);
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("360,*") };
        root.Children.Add(new ScrollViewer { Content = form });
        var previewScroll = new ScrollViewer { Content = right,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Grid.SetColumn(previewScroll, 1); root.Children.Add(previewScroll);
        Content = root;
        Closing += (_, e) => { if (_picking) e.Cancel = true; };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _dragPointer is not null)
            { CancelGeometryDrag(); e.Handled = true; }
        };
        if (previous is null) AddElement(ElementKind.Text);
        else
        {
            _loading = true;
            try
            {
                _name.Text = previous.Name;
                _width.Text = N(previous.Width); _height.Text = N(previous.Height);
                _elements.AddRange(previous.Elements);
            }
            finally { _loading = false; }
            RefreshList(0); Refresh();
        }
    }

    private static void AddField(Panel panel, string title, Control input)
    {
        panel.Children.Add(new TextBlock { Text = title }); panel.Children.Add(input);
    }

    private void AddSliderField(Panel panel, string title, TextBox input)
    {
        AddField(panel, title, input);
        var slider = new Slider { Minimum = 0, Maximum = 720, IsEnabled = false,
            TickFrequency = 1, IsSnapToTickEnabled = false };
        _dimensionSliders.Add(input, slider);
        panel.Children.Add(slider);
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty && !_loading && slider.IsEnabled &&
                _dragPointer is null && double.IsFinite(slider.Value))
                input.Text = N(slider.Value);
        };
    }

    // Only validated design geometry supplies bounds. Never clamp a typed value
    // silently or move another child to make a root resize fit.
    private void SyncDimensionSliders(TemplateDefinition definition)
    {
        var wasLoading = _loading;
        _loading = true;
        try
        {
            SetSlider(_width, definition.Elements.Max(e => e.X + e.Width), 480, definition.Width);
            SetSlider(_height, definition.Elements.Max(e => e.Y + e.Height), 720, definition.Height);
            var index = _list.SelectedIndex;
            if (index < 0 || index >= definition.Elements.Length)
            {
                foreach (var box in new[] { _w, _h, _minimumFont, _maximumWidth })
                    _dimensionSliders[box].IsEnabled = false;
                return;
            }
            var element = definition.Elements[index];
            SetSlider(_w, Math.Min(1, element.Width),
                Math.Max(element.Width, Math.Min(definition.Width - element.X,
                    element.MaximumWidth ?? double.MaxValue)), element.Width);
            SetSlider(_h, Math.Min(1, element.Height),
                Math.Max(element.Height, definition.Height - element.Y), element.Height);
            SetSlider(_minimumFont, 6, element.FontSize, element.MinimumFontSize,
                element.Sizing == TextSizing.ShrinkToFit);
            SetSlider(_maximumWidth, element.Width, 480,
                element.MaximumWidth ?? Math.Max(element.Width, 240),
                element.Sizing == TextSizing.FreeWidth);
        }
        finally { _loading = wasLoading; }
    }

    private void SetSlider(TextBox input, double minimum, double maximum, double value, bool enabled = true)
    {
        var slider = _dimensionSliders[input];
        slider.Minimum = 0;
        slider.Maximum = maximum;
        slider.Minimum = minimum;
        slider.Value = value;
        slider.IsEnabled = enabled && maximum > minimum;
    }

    private static void Button(Panel panel, string title, Action action)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 0, 4, 4) };
        button.Click += (_, _) => action(); panel.Children.Add(button);
    }

    private static double Number(TextBox box) => double.Parse(box.Text ?? "", CultureInfo.InvariantCulture);
    private static string N(double number) => number.ToString(CultureInfo.InvariantCulture);
    private static uint ParseColor(string text)
    {
        if (text.Length != 7 || text[0] != '#' ||
            !uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            throw new FormatException("色は #RRGGBB で入力してください。");
        return 0xff000000 | rgb;
    }

    private TemplateDefinition Build() => new(_id, _version, _name.Text ?? "", Number(_width), Number(_height), _elements.ToImmutableArray());

    private void Try(Action action)
    {
        try { action(); _status.Text = ""; }
        catch (Exception ex) { _status.Text = "設定を確認してください: " + ex.Message; }
    }

    private void AddElement(ElementKind kind) => Try(() =>
    {
        ApplyElement();
        var w = Number(_width); var h = Number(_height);
        var item = new TemplateElement(Guid.NewGuid(), kind, 0, 0, Math.Min(w, 160), Math.Min(h, 30),
            kind == ElementKind.Rectangle ? 0xffe5e7eb : 0xff222222,
            kind == ElementKind.Text ? "Text" : "", null);
        item.Validate(w, h);
        _elements.Add(item); RefreshList(_elements.Count - 1); Refresh();
    });

    private void ApplyElement()
    {
        var index = _list.SelectedIndex;
        if (index < 0 || index >= _elements.Count) return;
        var previous = _elements[index];
        if (previous.Kind != ElementKind.Image && _kind.SelectedIndex == 2)
            throw new InvalidOperationException("画像は「画像を追加」から選択してください。");
        var kind = previous.Kind == ElementKind.Image ? ElementKind.Image :
            _kind.SelectedIndex == 1 ? ElementKind.Rectangle : ElementKind.Text;
        var field = string.IsNullOrEmpty(_field.Text) ? null : _field.Text;
        var sizing = kind == ElementKind.Text && _sizing.SelectedIndex >= 0
            ? (TextSizing)_sizing.SelectedIndex : TextSizing.Manual;
        var candidate = new TemplateElement(_elements[index].Id, kind, Number(_x), Number(_y),
            Number(_w), Number(_h), ParseColor(_color.Text ?? ""), kind == ElementKind.Text ? _text.Text ?? "" : "",
            kind == ElementKind.Text ? field : null, kind == ElementKind.Text ? Number(_size) : 12,
            kind == ElementKind.Text && _bold.IsChecked == true, previous.ImageId,
            sizing, sizing == TextSizing.ShrinkToFit ? Number(_minimumFont) : 6,
            sizing == TextSizing.FreeWidth ? Number(_maximumWidth) : null,
            kind == ElementKind.Text && field is not null && !string.IsNullOrEmpty(_placeholder.Text)
                ? _placeholder.Text : null,
            kind == ElementKind.Text && field is not null && _defaultInput.IsChecked == true);
        // Validate the whole candidate before mutating the draft, including duplicate field names.
        var elements = _elements.ToImmutableArray().SetItem(index, candidate);
        // Selecting a default explicitly replaces the old default, without touching values.
        if (candidate.IsDefaultInput)
            elements = elements.Select(e => e.Id == candidate.Id ? e : e with { IsDefaultInput = false }).ToImmutableArray();
        (Build() with { Elements = elements }).Validate();
        _elements.Clear();
        _elements.AddRange(elements);
    }

    private void RefreshList(int selection)
    {
        _list.ItemsSource = _elements.Select((e, i) =>
            $"{i + 1}. {(e.Kind == ElementKind.Rectangle ? "矩形" : e.Kind == ElementKind.Image ? "画像" : e.FieldName ?? "固定文字")}").ToArray();
        _list.SelectedIndex = selection;
        LoadSelected();
    }

    private void LoadSelected()
    {
        var i = _list.SelectedIndex;
        if (i < 0 || i >= _elements.Count) return;
        var e = _elements[i];
        _loading = true;
        try
        {
            _kind.SelectedIndex = (int)e.Kind;
            _kind.IsEnabled = e.Kind != ElementKind.Image;
            _x.Text = N(e.X); _y.Text = N(e.Y); _w.Text = N(e.Width); _h.Text = N(e.Height);
            _color.Text = $"#{e.Color & 0xffffff:X6}"; _text.Text = e.Text; _field.Text = e.FieldName ?? "";
            _placeholder.Text = e.Placeholder ?? ""; _defaultInput.IsChecked = e.IsDefaultInput;
            _placeholder.IsEnabled = e.IsField; _defaultInput.IsEnabled = e.IsField;
            _size.Text = N(e.FontSize); _fontSlider.Value = e.FontSize; _bold.IsChecked = e.Bold;
            _sizing.SelectedIndex = (int)e.Sizing;
            _sizing.IsEnabled = e.Kind == ElementKind.Text;
            _minimumFont.Text = N(e.MinimumFontSize);
            _maximumWidth.Text = N(e.MaximumWidth ?? Math.Max(e.Width, 240));
        }
        finally { _loading = false; }
        DrawPreview();
    }

    private void Refresh()
    {
        var definition = Build(); definition.Validate();
        RefreshList(_list.SelectedIndex);
        DrawPreview();
    }

    private async Task AddImageAsync()
    {
        if (_picking) return;
        _picking = true;
        try
        {
            ApplyElement();
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "画像を選択", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PNG / JPEG") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }]
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath() ?? throw new IOException("ローカル画像を選択してください。");
            var png = ImageCodec.ReadSource(path);
            var id = ImageAssetId.FromBytes(png);
            if (!_images.ContainsKey(id) && (_images.Count >= 32 ||
                _images.Values.Sum(b => (long)b.Length) + png.Length > 64 * 1024 * 1024))
                throw new InvalidOperationException("下書きの画像素材の上限を超えています。");
            using var bitmap = ImageCodec.DecodePng(png);
            var w = Number(_width); var h = Number(_height);
            var scale = Math.Min(Math.Min(w, 180) / bitmap.Width, Math.Min(h, 120) / bitmap.Height);
            var element = new TemplateElement(Guid.NewGuid(), ElementKind.Image, 0, 0,
                bitmap.Width * scale, bitmap.Height * scale, 0xff000000, "", null, ImageId: id);
            element.Validate(w, h);
            _images.TryAdd(id, png);
            _elements.Add(element); RefreshList(_elements.Count - 1); Refresh();
            _status.Text = "画像を追加しました。パーツ登録時にプロジェクトへ取り込みます。";
        }
        catch (Exception ex) { _status.Text = "画像を追加できません: " + ex.Message; }
        finally { _picking = false; }
    }

    private void LiveUpdate()
    {
        if (_loading || _dragPointer is not null || _elements.Count == 0) return;
        try
        {
            ApplyElement();
            var definition = Build();
            definition.Validate();
            _loading = true;
            try { if (double.TryParse(_size.Text, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value) && value >= 6 && value <= 72) _fontSlider.Value = value; }
            finally { _loading = false; }
            var selected = _list.SelectedIndex;
            var isField = selected >= 0 && selected < _elements.Count && _elements[selected].IsField;
            _placeholder.IsEnabled = isField; _defaultInput.IsEnabled = isField;
            if (!isField)
            {
                _loading = true;
                try { _placeholder.Text = ""; _defaultInput.IsChecked = false; }
                finally { _loading = false; }
            }
            DrawPreview();
            _status.Text = "";
        }
        catch (Exception ex) { _status.Text = "設定を確認してください: " + ex.Message; }
    }

    private void DrawPreview()
    {
        if (_dragPointer is not null || _elements.Count == 0) return;
        TemplateDefinition definition;
        try { definition = Build(); definition.Validate(); }
        catch (Exception ex) { _status.Text = "設定を確認してください: " + ex.Message; return; }
        SyncDimensionSliders(definition);
        var canvas = TemplateCanvas.Create(definition, e => e.Text, image: _imageCache.Get);
        var paper = PaperSize.A4;
        var diagnostic = TemplateCanvas.ApplySizing(canvas, definition, e => e.Text,
            paper.Width - 2 * paper.Margin, paper.Height - 2 * paper.Margin);
        _sizingStatus.Text = diagnostic is null
            ? $"プレビュー領域: {canvas.Width / TemplateCanvas.Scale:0.##} × {canvas.Height / TemplateCanvas.Scale:0.##} pt（青枠は定義上の基準サイズ）"
            : "自動調整プレビュー: " + diagnostic;
        _canvas = canvas;
        _preview.Child = canvas;
        var index = _list.SelectedIndex;
        if (index < 0 || index >= _elements.Count) return;
        _outline = new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = Brushes.SteelBlue,
            Background = new SolidColorBrush(Color.FromArgb(20, 70, 130, 180))
        };
        _resizeHandle = new Border { Width = 12, Height = 12, Background = Brushes.SteelBlue };
        canvas.Children.Add(_outline);
        canvas.Children.Add(_resizeHandle);
        _outline.PointerPressed += (_, e) => StartGeometryDrag(e, false);
        _resizeHandle.PointerPressed += (_, e) => StartGeometryDrag(e, true);
        canvas.PointerMoved += MoveGeometryDrag;
        canvas.PointerReleased += EndGeometryDrag;
        canvas.PointerCaptureLost += (_, _) =>
        {
            if (_dragPointer is not null) CancelGeometryDrag();
        };
        PositionOutline(_elements[index]);
    }

    private void PositionOutline(TemplateElement element)
    {
        if (_outline is null || _resizeHandle is null) return;
        var s = TemplateCanvas.Scale;
        _outline.Width = element.Width * s; _outline.Height = element.Height * s;
        Canvas.SetLeft(_outline, element.X * s); Canvas.SetTop(_outline, element.Y * s);
        Canvas.SetLeft(_resizeHandle, Math.Max(0, (element.X + element.Width) * s - 12));
        Canvas.SetTop(_resizeHandle, Math.Max(0, (element.Y + element.Height) * s - 12));
    }

    private void StartGeometryDrag(PointerPressedEventArgs e, bool resize)
    {
        if (_dragPointer is not null || _canvas is null || _list.SelectedIndex < 0 ||
            !e.GetCurrentPoint(_canvas).Properties.IsLeftButtonPressed) return;
        try
        {
            ApplyElement();
            var definition = Build(); definition.Validate();
            _dragStartElement = _elements[_list.SelectedIndex];
            _dragCandidate = _dragStartElement;
            _dragStartPoint = e.GetPosition(_canvas); _resizing = resize;
            _dragPointer = e.Pointer; e.Pointer.Capture(_canvas); e.Handled = true;
        }
        catch (Exception ex) { _status.Text = "移動を開始できません: " + ex.Message; }
    }

    private void MoveGeometryDrag(object? sender, PointerEventArgs e)
    {
        if (_dragPointer != e.Pointer || _canvas is null || _dragStartElement is null) return;
        try
        {
            var point = e.GetPosition(_canvas);
            _dragCandidate = TemplateGeometry.Adjust(_dragStartElement, Number(_width), Number(_height),
                (point.X - _dragStartPoint.X) / TemplateCanvas.Scale,
                (point.Y - _dragStartPoint.Y) / TemplateCanvas.Scale, _resizing);
            PositionOutline(_dragCandidate);
        }
        catch (Exception ex) { CancelGeometryDrag(); _status.Text = ex.Message; }
        e.Handled = true;
    }

    private void EndGeometryDrag(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragPointer != e.Pointer) return;
        MoveGeometryDrag(sender, e);
        if (_dragPointer is null) return;
        var candidate = _dragCandidate;
        var index = _list.SelectedIndex;
        ReleaseGeometryDrag();
        if (candidate is not null && index >= 0 && index < _elements.Count &&
            _elements[index].Id == candidate.Id)
        {
            _elements[index] = candidate;
            LoadSelected();
        }
        e.Handled = true;
    }

    private void ReleaseGeometryDrag()
    {
        var pointer = _dragPointer;
        _dragPointer = null; _dragStartElement = null; _dragCandidate = null;
        if (pointer?.Captured == _canvas) pointer.Capture(null);
    }

    private void CancelGeometryDrag()
    {
        ReleaseGeometryDrag();
        DrawPreview();
    }

    private void Delete() => Try(() =>
    {
        var i = _list.SelectedIndex;
        if (i < 0) return;
        _elements.RemoveAt(i); RefreshList(Math.Min(i, _elements.Count - 1));
        if (_elements.Count == 0)
        {
            _preview.Child = null; _canvas = null; _sizingStatus.Text = "";
            foreach (var slider in _dimensionSliders.Values) slider.IsEnabled = false;
        }
        else Refresh();
    });

    private void Move(int delta) => Try(() =>
    {
        ApplyElement();
        var i = _list.SelectedIndex; var j = i + delta;
        if (i < 0 || j < 0 || j >= _elements.Count) return;
        (_elements[i], _elements[j]) = (_elements[j], _elements[i]);
        RefreshList(j); Refresh();
    });
}
