using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;

namespace Writure.Desktop.DocumentEditor;

// Editing-only layer over a frozen physical page. It owns a native TextBox,
// but not document state or the publication. Explicit apply/cancel is required.
internal sealed class PageEditOverlay : Border
{
    private readonly TextBox _input;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11 };
    public PageEditDraft Draft { get; }
    public string Text => _input.Text ?? "";
    public double AnchorY { get; }
    public PageEditOverlay(PageEditDraft draft, double anchorY, Action<PageEditOverlay> apply, Action cancel)
    {
        Draft = draft; AnchorY = anchorY;
        Background = Brushes.White; BorderBrush = Brushes.SteelBlue;
        BorderThickness = new Thickness(2); CornerRadius = new CornerRadius(4);
        Padding = new Thickness(6);
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock
        {
            Text = "紙面編集（論理入力欄全体）", FontWeight = FontWeight.Bold,
            Foreground = Brushes.Black, TextWrapping = TextWrapping.Wrap, FontSize = 12
        });
        _input = new TextBox
        {
            Text = draft.OriginalText, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            Height = 88, MinHeight = 0, Foreground = Brushes.Black, Background = Brushes.White,
            IsUndoEnabled = true
        };
        stack.Children.Add(_input);
        var actions = new WrapPanel();
        var ok = new Button { Content = "反映" };
        var discard = new Button { Content = "取り消す" };
        ok.Click += (_, _) => apply(this);
        discard.Click += (_, _) => cancel();
        actions.Children.Add(ok); actions.Children.Add(discard); stack.Children.Add(actions);
        _status.Foreground = Brushes.DarkRed;
        stack.Children.Add(_status);
        Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }

    public void FocusAtSource()
    {
        _input.Focus();
        _input.SelectionStart = Draft.Target.Start;
        _input.SelectionEnd = Draft.Target.Start;
        _input.CaretIndex = Draft.Target.Start;
    }

    public void Report(string error) => _status.Text = error;
}
