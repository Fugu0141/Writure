using System.Collections.Immutable;
using Writure.Core.Input;
using Writure.Core.Model;

namespace Writure.Core.Editing;

// Empty editor is transient. The first accepted text creates one logical
// body; later changes edit exactly that ID against the accepted snapshot.
public sealed class PaperGapDraft
{
    public ProjectSnapshot CurrentSnapshot { get; private set; }
    public Guid? After { get; }
    public Guid? PartId { get; private set; }
    public DocumentPart? CurrentPart => PartId is Guid id ? CurrentSnapshot.Parts.First(p => p.Id == id) : null;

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
        CheckCurrent(session);
        if (PartId is Guid id)
            session.ReplacePartText(id, text, interpretTrigger: true);
        else if (text.Length != 0)
            PartId = session.InsertPaperPart(CurrentSnapshot, After, PartKind.Body, text);
        CurrentSnapshot = session.Snapshot;
    }

    public void ApplyField(DocumentSession session, Guid fieldId, string text)
    {
        CheckCurrent(session);
        if (CurrentPart is not { Template: not null } part)
            throw new InvalidOperationException("自作パーツの入力欄がありません。");
        session.ReplaceFieldText(part.Id, fieldId, text);
        CurrentSnapshot = session.Snapshot;
    }

    public void ConvertNamed(DocumentSession session)
    {
        CheckCurrent(session);
        if (PartId is not Guid id) throw new InvalidOperationException("名前付き入力を入力してください。");
        session.ConvertNamedInput(id);
        CurrentSnapshot = session.Snapshot;
    }

    public ImmutableArray<InputCandidate> Suggest(string nativeText, int caret, int selectionStart, int selectionEnd) =>
        CurrentPart is { } part && part.Text == nativeText
            ? InputCompletion.SuggestAtCaret(part, CurrentSnapshot, caret, selectionStart, selectionEnd)
            : [];

    public void ApplyCandidate(DocumentSession session, InputCandidate candidate, string nativeText,
        int caret, int selectionStart, int selectionEnd)
    {
        CheckCurrent(session);
        if (PartId is not Guid id || !Suggest(nativeText, caret, selectionStart, selectionEnd).Contains(candidate))
            throw new InvalidOperationException("入力候補またはカーソル位置が変わりました。");
        session.ApplyInputCandidate(id, candidate);
        CurrentSnapshot = session.Snapshot;
    }

    private void CheckCurrent(DocumentSession session)
    {
        if (!ReferenceEquals(CurrentSnapshot, session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。入力をコピーして開き直してください。");
    }
}
