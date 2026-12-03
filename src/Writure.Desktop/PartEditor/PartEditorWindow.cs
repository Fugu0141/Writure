using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Templates;

namespace Writure.Desktop.PartEditor;

// A draft is local to this window. No project mutation occurs until validation and confirmation.
internal sealed class PartEditorWindow : Window
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly List<TemplateElement> _elements = [];
    private readonly TextBox _name = new() { Text = "Note" };
    private readonly TextBox _width = new() { Text = "240" };
    private readonly TextBox _height = new() { Text = "100" };
    private readonly ListBox _list = new() { Height = 120 };
    private readonly ComboBox _kind = new() { ItemsSource = new[] { "文字", "矩形" }, SelectedIndex = 0 };
    private readonly TextBox _x = new() { Text = "8" };
    private readonly TextBox _y = new() { Text = "8" };
    private readonly TextBox _w = new() { Text = "224" };
    private readonly TextBox _h = new() { Text = "32" };
    private readonly TextBox _color = new() { Text = "#222222" };
    private readonly TextBox _text = new() { Text = "", AcceptsReturn = true, Height = 64 };
    private readonly TextBox _field = new() { Watermark = "空欄なら固定文字" };
    private readonly TextBox _size = new() { Text = "12" };
    private readonly CheckBox _bold = new() { Content = "太字" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _preview = new() { Background = Brushes.White, BorderBrush = Brushes.Gray,
        BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(2) };

    public PartEditorWindow()
    {
        Title = "パーツ制作 — Writure"; Width = 1000; Height = 760; MinWidth = 650;
        var form = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        AddField(form, "パーツ名（空白なし）", _name);
        AddField(form, "ルート幅 (pt)", _width);
        AddField(form, "ルート高さ (pt)", _height);
        form.Children.Add(new TextBlock { Text = "要素（上から描画順）" });
        form.Children.Add(_list);
        _list.SelectionChanged += (_, _) => LoadSelected();
        var add = new WrapPanel();
        Button(add, "文字を追加", () => AddElement(ElementKind.Text));
        Button(add, "矩形を追加", () => AddElement(ElementKind.Rectangle));
        Button(add, "削除", Delete);
        Button(add, "前へ", () => Move(-1));
        Button(add, "後へ", () => Move(1));
        form.Children.Add(add);
        AddField(form, "種類", _kind);
        AddField(form, "X (pt)", _x); AddField(form, "Y (pt)", _y);
        AddField(form, "幅 (pt)", _w); AddField(form, "高さ (pt)", _h);
        AddField(form, "色 (#RRGGBB)", _color);
        AddField(form, "固定文字 / 入力欄の初期値", _text);
        AddField(form, "入力欄名", _field);
        AddField(form, "文字サイズ (pt)", _size);
        form.Children.Add(_bold);
        Button(form, "要素の変更を適用", () => Try(() => { ApplyElement(); Refresh(); }));
        Button(form, "ルート設定・プレビュー更新", () => Try(Refresh));
        var right = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        right.Children.Add(new TextBlock { Text = "プレビュー（1 pt = 1.333 DIP）", FontWeight = FontWeight.Bold });
        right.Children.Add(_preview);
        right.Children.Add(_status);
        var buttons = new WrapPanel();
        Button(buttons, "登録", () => Try(() => { ApplyElement(); var result = Build(); result.Validate(); Close(result); }));
        Button(buttons, "キャンセル", () => Close(null));
        right.Children.Add(buttons);
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("360,*") };
        root.Children.Add(new ScrollViewer { Content = form });
        var previewScroll = new ScrollViewer { Content = right,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        Grid.SetColumn(previewScroll, 1); root.Children.Add(previewScroll);
        Content = root;
        AddElement(ElementKind.Text);
    }

    private static void AddField(Panel panel, string title, Control input)
    {
        panel.Children.Add(new TextBlock { Text = title }); panel.Children.Add(input);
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

    private TemplateDefinition Build() => new(_id, 1, _name.Text ?? "", Number(_width), Number(_height), _elements.ToImmutableArray());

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
        var kind = _kind.SelectedIndex == 1 ? ElementKind.Rectangle : ElementKind.Text;
        var field = string.IsNullOrEmpty(_field.Text) ? null : _field.Text;
        var candidate = new TemplateElement(_elements[index].Id, kind, Number(_x), Number(_y),
            Number(_w), Number(_h), ParseColor(_color.Text ?? ""), kind == ElementKind.Text ? _text.Text ?? "" : "",
            kind == ElementKind.Text ? field : null, kind == ElementKind.Text ? Number(_size) : 12,
            kind == ElementKind.Text && _bold.IsChecked == true);
        candidate.Validate(Number(_width), Number(_height));
        _elements[index] = candidate;
    }

    private void RefreshList(int selection)
    {
        _list.ItemsSource = _elements.Select((e, i) =>
            $"{i + 1}. {(e.Kind == ElementKind.Rectangle ? "矩形" : e.FieldName ?? "固定文字")}").ToArray();
        _list.SelectedIndex = selection;
        LoadSelected();
    }

    private void LoadSelected()
    {
        var i = _list.SelectedIndex;
        if (i < 0 || i >= _elements.Count) return;
        var e = _elements[i]; _kind.SelectedIndex = e.Kind == ElementKind.Rectangle ? 1 : 0;
        _x.Text = N(e.X); _y.Text = N(e.Y); _w.Text = N(e.Width); _h.Text = N(e.Height);
        _color.Text = $"#{e.Color & 0xffffff:X6}"; _text.Text = e.Text; _field.Text = e.FieldName ?? "";
        _size.Text = N(e.FontSize); _bold.IsChecked = e.Bold;
    }

    private void Refresh()
    {
        var definition = Build(); definition.Validate();
        _preview.Child = TemplateCanvas.Create(definition, e => e.Text);
        RefreshList(_list.SelectedIndex);
    }

    private void Delete() => Try(() =>
    {
        var i = _list.SelectedIndex;
        if (i < 0) return;
        _elements.RemoveAt(i); RefreshList(Math.Min(i, _elements.Count - 1));
        if (_elements.Count == 0) _preview.Child = null; else Refresh();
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
