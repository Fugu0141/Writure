using System.Globalization;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.Editing;

// A transient editor for either a whole logical input or a frozen source range.
// Prefix and suffix are retained verbatim; page boundaries are never stored.
// Each accepted native input event advances the expected immutable snapshot.
// An outside edit never gets silently overwritten.
public sealed class PageEditDraft
{
    public ProjectSnapshot BaseSnapshot { get; }
    public ProjectSnapshot CurrentSnapshot { get; private set; }
    public PageTextTarget Target { get; }
    public string OriginalText { get; }
    public string OriginalEditableText { get; }
    public string CurrentEditableText { get; private set; }
    public int RangeStart { get; }
    public int CurrentEnd => checked(RangeStart + CurrentEditableText.Length);
    public int InitialCaret => Target.Start - RangeStart;
    public bool IsPageRange { get; }
    private readonly string _prefix;
    private readonly string _suffix;

    public PageEditDraft(ProjectSnapshot snapshot, PageTextTarget target, PageInputRegion? region = null)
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
        // A tab may be expanded across two physical pages. In that case a
        // page boundary cannot represent an independent source substring.
        // The whole-input fallback also protects grapheme and CRLF boundaries.
        IsPageRange = region is not null && IsSafeRange(OriginalText, target.Start, region.SourceStart, region.SourceEnd);
        RangeStart = IsPageRange ? region!.SourceStart : 0;
        var end = IsPageRange ? region!.SourceEnd : OriginalText.Length;
        _prefix = OriginalText[..RangeStart];
        _suffix = OriginalText[end..];
        OriginalEditableText = OriginalText[RangeStart..end];
        CurrentEditableText = OriginalEditableText;
    }

    private static bool IsSafeRange(string text, int caret, int start, int end)
    {
        if (start < 0 || end > text.Length || start >= end || caret < start || caret > end)
            return false;
        if ((start > 0 && start < text.Length && text[start] == '\t') ||
            (end > 0 && end < text.Length && text[end] == '\t')) return false;
        var boundaries = StringInfo.ParseCombiningCharacters(text);
        bool Boundary(int i) => i == text.Length || Array.BinarySearch(boundaries, i) >= 0;
        return Boundary(start) && Boundary(end) && Boundary(caret);
    }

    public void Apply(DocumentSession session, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!ReferenceEquals(CurrentSnapshot, session.Snapshot))
            throw new InvalidOperationException("文書が変更されました。下書きをコピーするか、取り消して開き直してください。");
        // Explicit editing of existing content never reinterprets input triggers.
        var complete = string.Concat(_prefix, text, _suffix);
        if (Target.FieldId is Guid field) session.ReplaceFieldText(Target.PartId, field, complete);
        else session.ReplacePartText(Target.PartId, complete);
        CurrentSnapshot = session.Snapshot;
        CurrentEditableText = text;
    }

    // Restoration is itself an undoable edit, not a rewind of global history.
    public void RestoreOriginal(DocumentSession session) => Apply(session, OriginalEditableText);
}
