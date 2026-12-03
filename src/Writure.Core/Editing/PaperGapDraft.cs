using Writure.Core.Model;

namespace Writure.Core.Editing;

// Empty editor is transient. The first accepted text creates one logical
// body; later changes edit exactly that ID against the accepted snapshot.
public sealed class PaperGapDraft
{
    public ProjectSnapshot CurrentSnapshot { get; private set; }
    public Guid? After { get; }
    public Guid? PartId { get; private set; }

    public PaperGapDraft(ProjectSnapshot snapshot, Guid? after)
    {
        if (after is Guid id && !snapshot.Parts.Any(p => p.Id == id && p.Placement is null))
            throw new InvalidOperationException("流し込みの挿入位置ではありません。");
        CurrentSnapshot = snapshot;
        After = after;
    }

    public void Apply(DocumentSession session, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ReferenceEquals(CurrentSnapshot, session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。入力をコピーして開き直してください。");
        if (PartId is Guid id)
            session.ReplacePartText(id, text);
        else if (text.Length != 0)
            PartId = session.InsertPaperPart(CurrentSnapshot, After, PartKind.Body, text);
        CurrentSnapshot = session.Snapshot;
    }
}
