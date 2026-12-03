using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Publishing;

namespace Writure.Desktop.DocumentEditor;

public sealed class EditorWindow : Window
{
    private readonly IProjectLease _lease;
    private readonly DocumentSession _session;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _parts = new() { Spacing = 10 };
    private readonly Dictionary<Guid, TextBox> _inputs = new();
    private readonly Button _undo = new() { Content = "元に戻す" };
    private readonly Button _redo = new() { Content = "やり直す" };
    private readonly Button _discardButton = new() { Content = "破棄して閉じる", IsVisible = false };
    private Guid? _selected;
    private bool _discard;
    private bool _rendering;

    public EditorWindow(IProjectLease lease, string? warning)
    {
        _lease = lease;
        _session = new DocumentSession(lease.Snapshot);
        Width = 1080; Height = 800; MinWidth = 540; MinHeight = 400;
        var toolbar = new WrapPanel();
        AddButton(toolbar, "保存 (Ctrl+S)", Save);
        var publish = new Button { Content = "出版プレビュー / PDF", Margin = new Thickness(0, 0, 4, 4) };
        publish.Click += async (_, _) => await PreviewAsync();
        toolbar.Children.Add(publish);
        AddButton(toolbar, "＋本文", () => Insert(PartKind.Body));
        AddButton(toolbar, "＋見出し", () => Insert(PartKind.Heading));
        AddButton(toolbar, "本文に変更", () => ChangeKind(PartKind.Body));
        AddButton(toolbar, "見出しに変更", () => ChangeKind(PartKind.Heading));
        AddButton(toolbar, "選択パーツを削除", Delete);
        _undo.Click += (_, _) => History(false);
        _redo.Click += (_, _) => History(true);
        toolbar.Children.Add(_undo);
        toolbar.Children.Add(_redo);
        AddButton(toolbar, "閉じる", Close);
        _discardButton.Click += (_, _) => { _discard = true; Close(); };
        toolbar.Children.Add(_discardButton);

        // 210 x 297 mm at 96 DIP/inch. Long documents extend this working surface;
        // physical pagination and a shared rendering model are still pending.
        var paper = new Border
        {
            Width = 210 * 96 / 25.4, MinHeight = 297 * 96 / 25.4,
            Padding = new Thickness(64), Margin = new Thickness(24),
            Background = Brushes.White, BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = _parts
        };
        var scroll = new ScrollViewer
        {
            Content = paper,
            Background = new SolidColorBrush(Color.Parse("#E4E7EB")),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(toolbar);
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        Content = root;

        AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);
        Closing += (_, e) =>
        {
            if (!_discard && _session.IsDirty)
            {
                e.Cancel = true;
                _discardButton.IsVisible = true;
                _status.Text = "未保存の変更があります。保存するか、変更を破棄して閉じてください。";
            }
        };
        Closed += (_, _) => _lease.Dispose();
        _status.Text = warning ?? "紙面を直接編集できます。空の本文に # と半角スペースで見出しに変換。";
        RenderParts(null, false);
    }

    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, Margin = new Thickness(0, 0, 4, 4) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }

    private void RenderParts(Guid? focus, bool restoreFocus = true)
    {
        _rendering = true;
        try
        {
            _inputs.Clear();
            _parts.Children.Clear();
            foreach (var part in _session.Snapshot.Parts)
            {
                var id = part.Id;
                var input = new TextBox
                {
                    Text = part.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.Black, Background = Brushes.Transparent,
                    BorderThickness = new Thickness(1), Padding = new Thickness(4),
                    IsUndoEnabled = false
                };
                StylePart(input, part.Kind);
                input.GotFocus += (_, _) => Select(id);
                input.TextChanged += (_, _) => OnTextChanged(id, input);
                _inputs.Add(id, input);
                _parts.Children.Add(input);
            }
            var target = focus.HasValue && _inputs.ContainsKey(focus.Value)
                ? focus.Value : _session.Snapshot.Parts[0].Id;
            Select(target);
            if (restoreFocus)
            {
                var input = _inputs[target];
                input.Focus();
                input.CaretIndex = input.Text?.Length ?? 0;
            }
        }
        finally { _rendering = false; }
        UpdateState();
    }

    private static void StylePart(TextBox input, PartKind kind)
    {
        input.FontSize = kind == PartKind.Heading ? 28 : 16;
        input.FontWeight = kind == PartKind.Heading ? FontWeight.Bold : FontWeight.Normal;
        input.Watermark = kind == PartKind.Heading ? "見出しを入力" : "本文を入力";
    }

    private void Select(Guid id)
    {
        if (!_inputs.ContainsKey(id)) return;
        _selected = id;
        foreach (var pair in _inputs)
            pair.Value.BorderBrush = pair.Key == id ? Brushes.SteelBlue : Brushes.Transparent;
    }

    private void OnTextChanged(Guid id, TextBox input)
    {
        // Ignore events queued by controls that have already been replaced.
        if (_rendering || !_inputs.TryGetValue(id, out var current) || current != input) return;
        try
        {
            var text = input.Text ?? "";
            var result = _session.ReplacePartText(id, text, interpretTrigger: true);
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
    private void FlushInputs()
    {
        foreach (var pair in _inputs)
            _session.ReplacePartText(pair.Key, pair.Value.Text ?? "");
    }

    private void Insert(PartKind kind) => RunCommand(() =>
        RenderParts(_session.InsertAfter(_selected, kind)));

    private void ChangeKind(PartKind kind) => RunCommand(() =>
    {
        if (_selected is not Guid id) return;
        _session.ChangeKind(id, kind);
        RenderParts(id);
    });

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
        try { FlushInputs(); command(); _discardButton.IsVisible = false; UpdateState(); }
        catch (Exception ex) { _status.Text = "操作できません: " + ex.Message; }
    }

    private void OnShortcut(object? sender, KeyEventArgs e)
    {
        // Ordinary Enter/Delete/Tab and IME navigation remain native text input.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (e.Key == Key.S) Save();
        else if (e.Key == Key.Z) History(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key == Key.Y) History(true);
        else return;
        e.Handled = true;
    }

    private void UpdateState()
    {
        Title = _session.Snapshot.Name + (_session.IsDirty ? " *" : "") + " — Writure";
        _undo.IsEnabled = _session.CanUndo;
        _redo.IsEnabled = _session.CanRedo;
    }

    private bool _previewOpen;

    private async Task PreviewAsync()
    {
        if (_previewOpen) return;
        _previewOpen = true;
        try
        {
            FlushInputs();
            UpdateState();
            using var publication = PreparedPublication.Create(_session.Snapshot);
            var preview = new PublicationWindow(publication, _session.IsDirty);
            await preview.ShowDialog(this);
        }
        catch (Exception ex)
        {
            _status.Text = "出版できません。執筆内容は保持されています: " + ex.Message;
        }
        finally { _previewOpen = false; }
    }

    private void Save()
    {
        try
        {
            FlushInputs();
            var snapshot = _session.Snapshot;
            _lease.Save(snapshot);
            _session.MarkSaved(snapshot.Revision);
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
