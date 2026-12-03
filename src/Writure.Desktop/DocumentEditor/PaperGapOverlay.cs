using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;

namespace Writure.Desktop.DocumentEditor;

// A stable native input; typing does not replace it with a newly created
// part's control. The normal editor is rebuilt only when this editor ends.
internal sealed class PaperGapOverlay : Border
{
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 88,
        Watermark = "ここに本文を入力…", Foreground = Brushes.Black, Background = Brushes.White
    };
    private readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
    private readonly Button _drop = new() { Content = "未反映入力を破棄して終了", IsVisible = false };
    public PaperGapDraft Draft { get; }
    public double PaperY { get; }
    public string Text => _input.Text ?? "";

    public PaperGapOverlay(PaperGapDraft draft, double paperY, Action<PaperGapOverlay> changed,
        Action<PaperGapOverlay> finish, Action<PaperGapOverlay> discard)
    {
        Draft = draft; PaperY = paperY;
        Background = Brushes.White; BorderBrush = Brushes.SteelBlue;
        BorderThickness = new Thickness(2); Padding = new Thickness(6);
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock { Text = "本文を直接挿入", Foreground = Brushes.Black, FontWeight = FontWeight.Bold });
        stack.Children.Add(_input);
        var actions = new WrapPanel();
        var end = new Button { Content = "編集終了（空欄なら未作成）" };
        end.Click += (_, _) => finish(this);
        _drop.Click += (_, _) => discard(this);
        actions.Children.Add(end); actions.Children.Add(_drop);
        stack.Children.Add(actions); stack.Children.Add(_status);
        Child = new ScrollViewer { Content = stack };
        _input.TextChanged += (_, _) => changed(this);
    }

    public void FocusInput() => _input.Focus();
    public void Accepted()
    {
        _status.Text = Draft.PartId is null ? "まだパーツはありません。" : "文書に反映済み（保存は別途必要）";
        _drop.IsVisible = false;
    }
    public void Report(string message) { _status.Text = message; _drop.IsVisible = true; }
}
