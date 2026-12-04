using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Desktop.DocumentEditor;

// Native input stays mounted during ordinary typing and reflow. Only an
// explicit semantic conversion can replace the standard input with fields.
internal sealed class PaperGapOverlay : Border
{
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 88,
        Watermark = "ここに本文を入力…", Foreground = Brushes.Black, Background = Brushes.White
    };
    private readonly TextBlock _heading = new() { Text = "本文を直接挿入", Foreground = Brushes.Black, FontWeight = FontWeight.Bold };
    private readonly StackPanel _fields = new() { Spacing = 4 };
    private readonly Dictionary<Guid, TextBox> _fieldInputs = new();
    private readonly TextBlock _status = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DarkRed };
    private readonly Button _drop = new() { Content = "未反映入力を破棄して終了", IsVisible = false };
    private readonly WrapPanel _candidates = new();
    private readonly Button _suggest = new() { Content = "入力候補" };
    private readonly Button _convert = new() { Content = "名前付き入力を変換" };
    private readonly Action<PaperGapOverlay, Guid, string> _fieldChanged;
    private readonly Action<PaperGapOverlay, InputCandidate> _complete;
    private ImmutableArray<InputCandidate> _shownCandidates = [];
    private int _candidateIndex;
    private TemplateReference? _shownTemplate;
    private PartKind _shownKind = PartKind.Body;
    private bool _syncing;
    public PaperGapDraft Draft { get; }
    public double PaperY { get; }
    public string Text => _input.Text ?? "";
    public int Caret => _input.CaretIndex;
    public int SelectionStart => _input.SelectionStart;
    public int SelectionEnd => _input.SelectionEnd;
    public bool ShowsTemplate => _shownTemplate is not null;
    public IEnumerable<(Guid Id, string Text)> FieldTexts =>
        _fieldInputs.Select(p => (p.Key, p.Value.Text ?? "")).ToArray();

    public PaperGapOverlay(PaperGapDraft draft, double paperY, Action<PaperGapOverlay> changed,
        Action<PaperGapOverlay, Guid, string> fieldChanged, Action<PaperGapOverlay> convert,
        Action<PaperGapOverlay, InputCandidate> complete,
        Action<PaperGapOverlay> finish, Action<PaperGapOverlay> discard)
    {
        Draft = draft; PaperY = paperY; _fieldChanged = fieldChanged; _complete = complete;
        Background = Brushes.White; BorderBrush = Brushes.SteelBlue;
        BorderThickness = new Thickness(2); Padding = new Thickness(6);
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(_heading);
        _fields.Children.Add(_input);
        stack.Children.Add(_fields);
        var actions = new WrapPanel();
        var end = new Button { Content = "編集終了" };
        end.Click += (_, _) => finish(this);
        _drop.Click += (_, _) => discard(this);
        _convert.Click += (_, _) => convert(this);
        _suggest.Click += (_, _) =>
        {
            var candidates = Draft.Suggest(Text, Caret, SelectionStart, SelectionEnd);
            ShowCandidates(candidates, 0);
            if (candidates.IsEmpty)
                _status.Text = "入力末尾にカーソルを置いてください。該当する候補がない場合もあります。";
        };
        ToolTip.SetTip(_suggest, "Ctrl+Alt+↑↓ で候補選択、Ctrl+Alt+Enter で適用");
        _input.AddHandler(KeyDownEvent, OnCompletionKey, RoutingStrategies.Tunnel);
        actions.Children.Add(end); actions.Children.Add(_convert); actions.Children.Add(_suggest); actions.Children.Add(_drop);
        stack.Children.Add(_candidates);
        stack.Children.Add(actions); stack.Children.Add(_status);
        Child = new ScrollViewer { Content = stack };
        _input.TextChanged += (_, _) => { if (!_syncing && !ShowsTemplate) changed(this); };
    }

    private void ShowCandidates(ImmutableArray<InputCandidate> candidates, int index)
    {
        _shownCandidates = candidates; _candidateIndex = index;
        _candidates.Children.Clear();
        for (var i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            var button = new Button { Content = (i == index ? "● " : "") + candidate.Label };
            button.Click += (_, _) => _complete(this, candidate);
            _candidates.Children.Add(button);
        }
    }

    private void OnCompletionKey(object? sender, KeyEventArgs e)
    {
        if (ShowsTemplate || !_input.IsFocused ||
            e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) ||
            e.Key is not (Key.Up or Key.Down or Key.Enter)) return;
        var candidates = Draft.Suggest(Text, Caret, SelectionStart, SelectionEnd);
        if (candidates.IsEmpty) { ShowCandidates([], 0); return; }
        var same = _shownCandidates.SequenceEqual(candidates);
        var index = same ? _candidateIndex : 0;
        if (e.Key == Key.Enter)
        {
            _complete(this, candidates[index]);
        }
        else
        {
            if (same) index = (index + (e.Key == Key.Down ? 1 : -1) + candidates.Length) % candidates.Length;
            ShowCandidates(candidates, index);
        }
        e.Handled = true;
    }

    private void OnFieldKey(Guid fieldId, TextBox input, KeyEventArgs e)
    {
        if (!input.IsFocused || e.KeyModifiers != (KeyModifiers.Control | KeyModifiers.Alt) ||
            e.Key is not (Key.Left or Key.Right) || Draft.PartId is not Guid id ||
            !_fieldInputs.TryGetValue(fieldId, out var current) || current != input) return;
        e.Handled = true;
        if (WritingNavigation.AdjacentField(Draft.CurrentSnapshot, new(id, fieldId), e.Key == Key.Left)
                is not { FieldId: Guid nextId } || !_fieldInputs.TryGetValue(nextId, out var next))
        {
            _status.Text = "同じパーツに移動先の入力欄がありません。";
            return;
        }
        // The native source control stays mounted; never discard pending text.
        next.Focus();
    }

    public void SyncFromDraft()
    {
        var part = Draft.CurrentPart;
        if (part is null) return;
        _syncing = true;
        try
        {
            if (part.Template is { } reference)
            {
                if (_shownTemplate == reference) return;
                var definition = Draft.CurrentSnapshot.GetTemplate(reference);
                var fields = definition.Elements.Where(e => e.IsField).ToArray();
                var controls = new Dictionary<Guid, TextBox>();
                foreach (var field in fields)
                {
                    var id = field.Id;
                    var input = new TextBox
                    {
                        Text = definition.ResolveText(field, part), Watermark = field.Placeholder,
                        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52,
                        Foreground = Brushes.Black, Background = Brushes.White,
                        FontSize = Math.Clamp(field.FontSize * 96 / 72, 9, 96),
                        FontWeight = field.Bold ? FontWeight.Bold : FontWeight.Normal
                    };
                    input.TextChanged += (_, _) =>
                    {
                        if (!_syncing && _fieldInputs.TryGetValue(id, out var current) && current == input)
                            _fieldChanged(this, id, input.Text ?? "");
                    };
                    input.AddHandler(KeyDownEvent, (_, e) => OnFieldKey(id, input, e), RoutingStrategies.Tunnel);
                    ToolTip.SetTip(input, "Ctrl+Alt+←→ で同じパーツの前後の入力欄へ移動");
                    controls.Add(id, input);
                }
                _fieldInputs.Clear(); _fields.Children.Clear();
                foreach (var field in fields)
                {
                    var input = controls[field.Id];
                    _fieldInputs.Add(field.Id, input);
                    _fields.Children.Add(new TextBlock { Text = field.FieldName, Foreground = Brushes.Black });
                    _fields.Children.Add(input);
                }
                _shownTemplate = reference;
                _heading.Text = definition.Name;
                _convert.IsVisible = false;
                _suggest.IsVisible = false;
                if (fields.Length == 0)
                    _fields.Children.Add(new TextBlock { Text = "固定要素のみのパーツです。", Foreground = Brushes.Black });
                else
                {
                    var focus = controls[(definition.DefaultInput() ?? fields[0]).Id];
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_shownTemplate == reference && focus.IsAttachedToVisualTree())
                        {
                            focus.Focus(); focus.CaretIndex = focus.Text?.Length ?? 0;
                        }
                    });
                }
                return;
            }
            if (part.Kind != _shownKind)
            {
                _shownKind = part.Kind;
                _heading.Text = part.Kind == PartKind.Heading ? "見出しを入力" : "本文を直接挿入";
                _input.Watermark = part.Kind == PartKind.Heading ? "ここに見出しを入力…" : "ここに本文を入力…";
                _input.FontSize = part.Kind == PartKind.Heading ? 26 : 16;
                _input.FontWeight = part.Kind == PartKind.Heading ? FontWeight.Bold : FontWeight.Normal;
                _convert.IsVisible = part.Kind == PartKind.Body;
                _suggest.IsVisible = part.Kind == PartKind.Body;
                _input.Text = part.Text;
                _input.CaretIndex = part.Text.Length;
            }
        }
        finally { _syncing = false; }
    }

    // A non-expanding field-name completion changes text without changing kind.
    // Do not reset native text/caret during normal reflow or ordinary typing.
    public void SyncAfterCompletion()
    {
        SyncFromDraft();
        if (ShowsTemplate || Draft.CurrentPart is not { } part) return;
        _syncing = true;
        try
        {
            _input.Text = part.Text;
            _input.Focus();
            _input.CaretIndex = part.Text.Length;
            _input.SelectionStart = part.Text.Length;
            _input.SelectionEnd = part.Text.Length;
        }
        finally { _syncing = false; }
    }

    public void FocusInput() => _input.Focus();
    public void Accepted()
    {
        ShowCandidates([], 0);
        _status.Text = Draft.PartId is null ? "まだパーツはありません。" : "文書に反映済み（保存は別途必要）";
        _drop.IsVisible = false;
    }
    public void Report(string message) { ShowCandidates([], 0); _status.Text = message; _drop.IsVisible = true; }
}
