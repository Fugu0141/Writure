using Writure.Core.Model;

namespace Writure.Core.Editing;

// The editor only changes this logical state. Storage is a separate port.
public sealed class DocumentSession
{
    public ProjectSnapshot Snapshot { get; private set; }
    public long SavedRevision { get; private set; }
    public bool IsDirty => Snapshot.Revision != SavedRevision;

    public DocumentSession(ProjectSnapshot snapshot)
    {
        snapshot.Validate();
        Snapshot = snapshot;
        SavedRevision = snapshot.Revision;
    }

    public void ReplaceText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text == Snapshot.Text) return;
        Snapshot = Snapshot with { Text = text, Revision = checked(Snapshot.Revision + 1) };
    }

    public void MarkSaved(long revision)
    {
        if (revision < SavedRevision || revision > Snapshot.Revision)
            throw new ArgumentOutOfRangeException(nameof(revision));
        SavedRevision = revision;
    }
}
