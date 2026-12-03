using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Writure.Core.Model;
using Writure.Core.Ports;

namespace Writure.Desktop.DocumentEditor;

internal sealed record RecoveryChoice(ProjectSnapshot? Snapshot, bool IsDraft, bool DiscardDraft = false);

internal sealed class RecoveryWindow : Window
{
    public RecoveryWindow(IProjectRecovery store)
    {
        Title = "復旧 — Writure"; Width = 640; Height = 480;
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(new TextBlock { Text = "復元は未保存の編集として適用します。元に戻すことができます。", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(status);
        void Add(string label, Action action)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception ex) { status.Text = ex.Message; }
            };
            panel.Children.Add(button);
        }
        try
        {
            if (store.ReadDraft() is { } draft)
            {
                var relation = draft.MatchesSavedGeneration ? "現在の保存世代" : "別の保存世代";
                panel.Children.Add(new TextBlock { Text = $"回復データ: {draft.WrittenAt.ToLocalTime():g} / revision {draft.Snapshot.Revision} / {relation}", TextWrapping = TextWrapping.Wrap });
                Add("回復データを復元", () => Close(new RecoveryChoice(draft.Snapshot, true)));
            }
            else panel.Children.Add(new TextBlock { Text = "回復データはありません。" });
        }
        catch (Exception ex) { status.Text = "回復データを読み込めません: " + ex.Message; }
        // Explicit deletion only; keep the file if the dialog is closed.
        Add("回復データを破棄（復元しない）", () => Close(new RecoveryChoice(null, false, true)));
        panel.Children.Add(new TextBlock { Text = "復元可能な保存候補（未確定世代を含む場合があります）", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.Bold });
        try
        {
            var generations = store.ListGenerations();
            if (generations.Count == 0) panel.Children.Add(new TextBlock { Text = "確認可能な過去の世代はありません。" });
            foreach (var generation in generations)
                Add($"revision {generation.Revision} / {generation.WrittenAt.ToLocalTime():g} を復元",
                    () => Close(new RecoveryChoice(store.ReadGeneration(generation.Id), false)));
        }
        catch (Exception ex) { status.Text = "世代を読み込めません: " + ex.Message; }
        Add("閉じる", () => Close(null));
        Content = new ScrollViewer { Content = panel };
    }
}
