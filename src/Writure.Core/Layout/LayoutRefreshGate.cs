namespace Writure.Core.Layout;

// Called by the UI thread only. A running calculation may finish, but only
// the latest request can publish. Multiple requests coalesce into one rerun.
public sealed class LayoutRefreshGate
{
    private long _version;
    private bool _queued;
    public bool IsRunning { get; private set; }

    public void Invalidate()
    {
        _version++;
        _queued = false; // wait for the new request's debounce
    }

    public long? Request()
    {
        if (IsRunning) { _queued = true; return null; }
        IsRunning = true;
        _queued = false;
        return _version;
    }

    public bool IsLatest(long version) => version == _version;

    public bool Finish()
    {
        IsRunning = false;
        var rerun = _queued;
        _queued = false;
        return rerun;
    }
}
