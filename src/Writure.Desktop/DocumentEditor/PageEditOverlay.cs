using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Desktop.DocumentEditor;

// Native input stays mounted while the physical page beneath it is refreshed.
internal sealed class PageEditOverlay : Border
{
    private readonly TextBox _input;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    private readonly Button _discardPending;
    private readonly TextBlock _heading;
    private string? _fontFamily;
    private double _fontSize;
    private TextStyle? _style;
    public PageEditDraft Draft { get; }
    public string Text => _input.Text ?? "";
    public int SourceCaret => checked(Draft.RangeStart + Math.Clamp(_input.CaretIndex, 0, Text.Length));
    public double AnchorY { get; }
    public PageEditOverlay(PageEditDraft draft, double anchorY, Action<PageEditOverlay> changed, Action<PageEditOverlay> finish, Action<PageEditOverlay> restore, Action<PageEditOverlay> discardPending,
        Action<PageEditOverlay, int> navigate, Action<PageEditOverlay, int> navigateField)
    {
        Draft = draft; AnchorY = anchorY;
        Background = Brushes.White; BorderBrush = Brushes.SteelBlue;
        BorderThickness = new Thickness(2); CornerRadius = new CornerRadius(4);
        Padding = new Thickness(6);
        var stack = new StackPanel { Spacing = 4 };
        _heading = new TextBlock
        {
            Text = "紙面編集（論理入力欄全体）", FontWeight = FontWeight.Bold,
            Foreground = Brushes.Black, TextWrapping = TextWrapping.Wrap, FontSize = 12
        };
        stack.Children.Add(_heading);
        _input = new TextBox
        {
            Text = draft.OriginalEditableText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = 88, MinHeight = 0, Foreground = Brushes.Black, Background = Brushes.White,
            IsUndoEnabled = true
        };
        stack.Children.Add(_input);
        var actions = new WrapPanel();
        var ok = new Button { Content = "編集終了" };
        var discard = new Button { Content = "この編集の開始時に戻す" };
        var drop = new Button { Content = "未反映入力を破棄して終了", IsVisible = false };
        _input.TextChanged += (_, _) => changed(this);
        ok.Click += (_, _) => finish(this);
        discard.Click += (_, _) => restore(this);
        drop.Click += (_, _) => discardPending(this);
        actions.Children.Add(ok); actions.Children.Add(discard); actions.Children.Add(drop);
        var previous = new Button { Content = "前の断片" };
        var next = new Button { Content = "次の断片" };
        var caret = new Button { Content = "カーソルのページ" };
        previous.Click += (_, _) => navigate(this, -1);
        next.Click += (_, _) => navigate(this, 1);
        caret.Click += (_, _) => navigate(this, 0);
        actions.Children.Add(previous); actions.Children.Add(next); actions.Children.Add(caret);
        if (draft.Target.FieldId is not null)
        {
            var previousField = new Button { Content = "前の入力欄" };
            var nextField = new Button { Content = "次の入力欄" };
            previousField.Click += (_, _) => navigateField(this, -1);
            nextField.Click += (_, _) => navigateField(this, 1);
            actions.Children.Add(previousField); actions.Children.Add(nextField);
        }
        ToolTip.SetTip(_input, "Ctrl+Alt+↑↓: 前後の断片 / Ctrl+Alt+←→: 前後の入力欄");
        _input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!_input.IsFocused || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt)) return;
            if (e.Key is Key.Up or Key.Down)
            {
                e.Handled = true;
                navigate(this, e.Key == Key.Up ? -1 : 1);
            }
            else if (draft.Target.FieldId is not null && e.Key is (Key.Left or Key.Right))
            {
                e.Handled = true;
                navigateField(this, e.Key == Key.Left ? -1 : 1);
            }
        }, RoutingStrategies.Tunnel);
        stack.Children.Add(actions);
        _discardPending = drop;
        _status.Foreground = Brushes.DarkRed;
        stack.Children.Add(_status);
        Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    public void SetRegion(PageInputRegion? region, string? family, double scale, double inputHeight, bool fallback)
    {
        var scope = Draft.IsPageRange
            ? $"開始ページの範囲: {Draft.RangeStart}〜{Draft.CurrentEnd}"
            : "論理入力欄全体";
        var shifted = Draft.IsPageRange && (region is null ||
            region.SourceStart != Draft.RangeStart || region.SourceEnd != Draft.CurrentEnd);
        _heading.Text = "紙面編集（" + scope +
            (shifted ? " / 再組版で境界が変化・範囲維持" : "") +
            (fallback ? " / 補助表示" : "") + "）";
        _input.Height = inputHeight;
        if (region is null || string.IsNullOrWhiteSpace(family)) return;
        // Do not recreate the TextBox or reassign Text, selection or caret.
        // Avoid unnecessary font changes on every reflow.
        var size = Math.Clamp(region.Style.Size * scale, 9, 96);
        if (_fontFamily != family) { _input.FontFamily = new FontFamily(family); _fontFamily = family; }
        if (_fontSize != size) { _input.FontSize = size; _fontSize = size; }
        if (_style != region.Style)
        {
            _input.FontWeight = region.Style.Kind == PartKind.Heading ? FontWeight.Bold : FontWeight.Normal;
            _input.Foreground = new SolidColorBrush(Color.FromUInt32(region.Style.Color));
            _style = region.Style;
        }
    }

    public void FocusAtSource()
    {
        _input.Focus();
        _input.SelectionStart = Draft.InitialCaret;
        _input.SelectionEnd = Draft.InitialCaret;
        _input.CaretIndex = Draft.InitialCaret;
    }

    public void Notice(string message) => _status.Text = message;
    public void Report(string error) { _status.Text = error; _discardPending.IsVisible = true; }
    public void Accepted() { _status.Text = "文書に反映済み（保存は別途必要）"; _discardPending.IsVisible = false; }
}
