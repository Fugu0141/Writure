using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.Editing;

// A transient edit of the complete logical input, not a copy of a page fragment.
// Each accepted native input event advances the expected immutable snapshot.
// An outside edit never gets silently overwritten.
public sealed class PageEditDraft
{
    public ProjectSnapshot BaseSnapshot { get; }
    public ProjectSnapshot CurrentSnapshot { get; private set; }
    public PageTextTarget Target { get; }
    public string OriginalText { get; }

    public PageEditDraft(ProjectSnapshot snapshot, PageTextTarget target)
    {
        BaseSnapshot = snapshot; CurrentSnapshot = snapshot; Target = target;
        var part = snapshot.Parts.FirstOrDefault(p => p.Id == target.PartId)
            ?? throw new InvalidOperationException("編集対象のパーツがありません。");
        OriginalText = target.FieldId is Guid field
            ? part.FieldValues?.FirstOrDefault(f => f.ElementId == field)?.Text
                ?? throw new InvalidOperationException("編集対象の入力欄がありません。")
            : part.Template is null ? part.Text
                : throw new InvalidOperationException("自作パーツの入力欄を指定してください。");
        if (target.Start < 0 || target.Start > OriginalText.Length)
            throw new ArgumentOutOfRangeException(nameof(target));
    }

    public void Apply(DocumentSession session, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ReferenceEquals(CurrentSnapshot, session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。下書きをコピーするか、取り消して開き直してください。");
        // Explicit editing of existing content never reinterprets input triggers.
        if (Target.FieldId is Guid field) session.ReplaceFieldText(Target.PartId, field, text);
        else session.ReplacePartText(Target.PartId, text);
        CurrentSnapshot = session.Snapshot;
    }

    // Restoration is itself an undoable edit, not a rewind of global history.
    public void RestoreOriginal(DocumentSession session) => Apply(session, OriginalText);
}
