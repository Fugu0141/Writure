using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Editing;
using Writure.Core.Ports;

namespace Writure.Desktop.DocumentEditor;

// Native text input is the initial IME/undo probe, not the final layout engine.
public sealed class EditorWindow : Window
{
    private readonly IProjectLease _lease;
    private readonly DocumentSession _session;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _text;
    private bool _discard;

    public EditorWindow(IProjectLease lease, string? warning)
    {
        _lease = lease;
        _session = new DocumentSession(lease.Snapshot);
        Width = 1000; Height = 740; MinWidth = 520; MinHeight = 400;
        _text = new TextBox
        {
            Text = _session.Snapshot.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontSize = 17, Padding = new Thickness(26), MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var save = new Button { Content = "保存 (Ctrl+S)" };
        save.Click += (_, _) => Save();
        var close = new Button { Content = "閉じる" };
        close.Click += (_, _) => Close();
        var discard = new Button { Content = "未保存の変更を破棄して閉じる", IsVisible = false };
        discard.Click += (_, _) => { _discard = true; Close(); };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.Add(save); toolbar.Children.Add(close); toolbar.Children.Add(discard);
        var root = new Grid { Margin = new Thickness(20), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        root.Children.Add(toolbar);
        var paper = new Border { Padding = new Thickness(0, 16), Child = _text };
        Grid.SetRow(paper, 1); root.Children.Add(paper);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        Content = root;

        _text.TextChanged += (_, _) =>
        {
            _session.ReplaceText(_text.Text ?? "");
            discard.IsVisible = false;
            UpdateTitle();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                Save();
                e.Handled = true;
            }
        };
        Closing += (_, e) =>
        {
            if (!_discard && _session.IsDirty)
            {
                e.Cancel = true;
                discard.IsVisible = true;
                _status.Text = "未保存の変更があります。保存するか、変更を破棄して閉じてください。";
            }
        };
        Closed += (_, _) => _lease.Dispose();
        _status.Text = warning ?? "編集できます。";
        UpdateTitle();
    }

    private void UpdateTitle() =>
        Title = _session.Snapshot.Name + (_session.IsDirty ? " *" : "") + " — Writure";

    private void Save()
    {
        try
        {
            // Read the control once more in case an input event is still queued.
            _session.ReplaceText(_text.Text ?? "");
            var snapshot = _session.Snapshot;
            _lease.Save(snapshot);
            _session.MarkSaved(snapshot.Revision);
            _status.Text = "保存しました。";
            UpdateTitle();
        }
        catch (Exception ex)
        {
            _status.Text = "保存できません。編集中の内容は保持されています: " + ex.Message;
        }
    }
}
