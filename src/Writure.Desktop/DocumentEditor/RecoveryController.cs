using Avalonia.Threading;
using Writure.Core.Editing;
using Writure.Core.Ports;

namespace Writure.Desktop.DocumentEditor;

internal sealed class RecoveryController : IDisposable
{
    private readonly IProjectRecovery? _store;
    private readonly DocumentSession _session;
    private readonly Action<string> _report;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _unresolved;
    private bool _ownsDraft;
    private long? _writtenRevision;
    public IProjectRecovery? Store => _store;
    public bool Unresolved => _unresolved;

    public RecoveryController(IProjectLease lease, DocumentSession session, Action<string> report)
    {
        _store = lease as IProjectRecovery;
        _session = session; _report = report;
        if (_store is null) return;
        try
        {
            _unresolved = _store.HasDraft;
            if (_unresolved) _report("回復データがあります。「復旧」から確認してください。確認まで自動バックアップを停止します。");
        }
        catch (Exception ex) { _unresolved = true; _report("回復データを確認できません: " + ex.Message); }
        _timer.Tick += (_, _) => Checkpoint();
        _timer.Start();
    }

    public void Checkpoint()
    {
        if (_store is null || _unresolved || !_session.IsDirty ||
            _writtenRevision == _session.Snapshot.Revision) return;
        try
        {
            _store.WriteDraft(_session.Snapshot);
            _ownsDraft = true; _writtenRevision = _session.Snapshot.Revision;
        }
        catch (Exception ex) { _report("自動バックアップに失敗しました。手動保存は可能です: " + ex.Message); }
    }

    public void Pause() => _timer.Stop();
    public void Resume() { if (_store is not null) _timer.Start(); }

    public void AcceptDraft()
    {
        // The existing file remains recoverable until a later save/checkpoint.
        _unresolved = false; _ownsDraft = true; _writtenRevision = null;
    }

    public void Discard()
    {
        if (_store is null) return;
        _store.DiscardDraft();
        _unresolved = false; _ownsDraft = false; _writtenRevision = null;
    }

    public void OnSavedOrDiscarded()
    {
        if (_unresolved || !_ownsDraft) return;
        try { Discard(); }
        catch (Exception ex) { _report("保存済みですが回復データを削除できません: " + ex.Message); }
    }

    public void Dispose() => _timer.Stop();
}
