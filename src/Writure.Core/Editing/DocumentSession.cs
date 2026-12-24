using System.Collections.Immutable;
using Writure.Core.Input;
using Writure.Core.IL;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Core.Editing;

public sealed class DocumentSession
{
    private readonly Stack<ProjectSnapshot> _undo = new();
    private readonly Stack<ProjectSnapshot> _redo = new();
    private ProjectSnapshot _saved;
    public ProjectSnapshot Snapshot { get; private set; }
    public long SavedRevision { get; private set; }
    public bool IsDirty => !_saved.DocumentEquals(Snapshot);
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;

    public DocumentSession(ProjectSnapshot snapshot)
    {
        snapshot.Validate();
        Snapshot = snapshot;
        SavedRevision = snapshot.Revision;
        _saved = snapshot;
    }

    private int IndexOf(Guid id)
    {
        for (int i = 0; i < Snapshot.Parts.Length; i++)
            if (Snapshot.Parts[i].Id == id) return i;
        throw new ArgumentException("Unknown document part.", nameof(id));
    }

    public DocumentPart ReplacePartText(Guid id, string text, bool interpretTrigger = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        var index = IndexOf(id);
        var previous = Snapshot.Parts[index];
        if (previous.Template is not null) throw new InvalidOperationException("自作パーツは入力欄を編集してください。");
        var next = interpretTrigger && NamedInput.IsLivePrefix(previous, text, Snapshot)
            ? NamedInput.Convert(previous, text, Snapshot)
            : interpretTrigger ? StandardInput.Apply(previous, text, Snapshot) : previous with { Text = text };
        if (next != previous) Apply(Snapshot.Parts.SetItem(index, next));
        return next;
    }

    // Explicit conversion of a completed or pasted invocation, in one undo entry.
    public DocumentPart ConvertNamedInput(Guid id)
    {
        var index = IndexOf(id);
        var source = Snapshot.Parts[index];
        var next = NamedInput.Convert(source, source.Text, Snapshot);
        Apply(Snapshot.Parts.SetItem(index, next));
        return next;
    }

    public void ApplyInputCandidate(Guid id, InputCandidate candidate)
    {
        var index = IndexOf(id);
        var next = InputCompletion.Apply(Snapshot.Parts[index], candidate, Snapshot);
        Apply(Snapshot.Parts.SetItem(index, next));
    }

    public void SetInputRule(InputRule rule, bool replaceExisting = false) =>
        ReplaceInputRules(InputRules.Set(Snapshot, rule, replaceExisting));

    public void RemoveInputRule(string token) =>
        ReplaceInputRules(InputRules.Remove(Snapshot, token));

    public void ReplaceInputRules(ImmutableArray<InputRule> overrides) =>
        ApplySnapshot(Snapshot with { InputRuleOverrides = overrides });

    public Guid InsertAfter(Guid? after, PartKind kind)
    {
        var index = after.HasValue ? IndexOf(after.Value) + 1 : 0;
        var part = DocumentPart.Create(kind);
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    // The empty insertion cursor is UI only. The first committed text creates
    // a single logical body and one undo entry; longer pastes remain literal.
    public Guid? InsertGapText(Guid? after, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return null;
        var index = after.HasValue ? IndexOf(after.Value) + 1 : 0;
        if (after.HasValue && Snapshot.Parts[index - 1].Placement is not null)
            throw new InvalidOperationException("流し込みの挿入位置ではありません。");
        var part = DocumentPart.Create(text: text);
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    // One insertion transaction, including all initial field values. Never
    // split a logical part or use a fixed overlay as a flowing gap anchor.
    public Guid InsertPaperPart(ProjectSnapshot expected, Guid? after, PartKind kind,
        string text, TemplateReference? reference = null, ImmutableArray<FieldValue>? fields = null)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("文書が変更されました。最新の紙面で挿入位置を選び直してください。");
        ArgumentNullException.ThrowIfNull(text);
        var index = after.HasValue ? IndexOf(after.Value) + 1 : 0;
        if (after.HasValue && Snapshot.Parts[index - 1].Placement is not null)
            throw new InvalidOperationException("流し込みの挿入位置ではありません。");
        DocumentPart part;
        if (reference is { } t)
        {
            var definition = Snapshot.GetTemplate(t);
            if (kind != PartKind.Body || text.Length != 0)
                throw new ArgumentException("自作パーツは入力欄を指定してください。");
            part = new(Guid.NewGuid(), kind, "", null, t, fields ?? definition.DefaultFields());
        }
        else
        {
            if (fields is not null || text.Length == 0)
                throw new ArgumentException("本文または見出しを入力してください。");
            part = DocumentPart.Create(kind, text);
        }
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    public Guid InsertBefore(Guid before, PartKind kind)
    {
        var index = IndexOf(before);
        var part = DocumentPart.Create(kind);
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    public void ChangeKind(Guid id, PartKind kind)
    {
        var index = IndexOf(id);
        var part = Snapshot.Parts[index];
        if (part.Template is not null) throw new InvalidOperationException("自作パーツの種類は変更できません。");
        if (part.Kind != kind) Apply(Snapshot.Parts.SetItem(index, part with { Kind = kind }));
    }

    public void Delete(Guid id)
    {
        var index = IndexOf(id);
        var parts = Snapshot.Parts.RemoveAt(index);
        // A document always retains a writable body, even after deleting its last part.
        if (parts.IsEmpty) parts = [DocumentPart.Create()];
        Apply(parts);
    }

    // Commit exactly one drag transaction against its original revision. Only
    // flowing parts may be reordered; fixed parts keep their positions and z-order.
    public void ReorderFlow(long expectedRevision, ImmutableArray<Guid> order)
    {
        if (expectedRevision != Snapshot.Revision)
            throw new InvalidOperationException("Document changed during drag.");
        Apply(FlowPermutation.Apply(Snapshot, order).Parts);
    }

    public static ProjectSnapshot ProposeInstanceSize(ProjectSnapshot snapshot, Guid id, InstanceSize? size)
    {
        var part = snapshot.Parts.FirstOrDefault(p => p.Id == id) ?? throw new ArgumentException("Unknown document part.");
        size?.Validate();
        var width = part.Template is { } template
            ? InstanceGeometry.Resolve(snapshot.GetTemplate(template), size).Width
            : size?.Width ?? part.Placement?.Width;
        var placement = part.Placement is { } p && width is double w ? p with { Width = w } : part.Placement;
        var proposed = snapshot with { Parts = snapshot.Parts.SetItem(snapshot.Parts.IndexOf(part), part with { Size = size, Placement = placement }) };
        proposed.Validate();
        return proposed;
    }

    public void SetInstanceSize(ProjectSnapshot expected, Guid id, InstanceSize? size)
    {
        if (!ReferenceEquals(expected, Snapshot)) throw new InvalidOperationException("Document changed during resize.");
        ApplySnapshot(ProposeInstanceSize(Snapshot, id, size));
    }

    public static ProjectSnapshot ProposeInstanceGeometry(ProjectSnapshot snapshot, Guid id,
        InstanceSize size, FixedPlacement? placement)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        size.Validate();
        var part = snapshot.Parts.FirstOrDefault(p => p.Id == id)
            ?? throw new ArgumentException("Unknown document part.", nameof(id));
        if ((part.Placement is null) != (placement is null) ||
            part.Placement?.Assisted != placement?.Assisted)
            throw new InvalidOperationException("リサイズ中に配置状態を変更することはできません。");
        placement?.Validate();
        var proposed = snapshot with
        {
            Parts = snapshot.Parts.SetItem(snapshot.Parts.IndexOf(part),
                part with { Size = size, Placement = placement })
        };
        proposed.Validate();
        return proposed;
    }

    public void SetInstanceGeometry(ProjectSnapshot expected, Guid id,
        InstanceSize size, FixedPlacement? placement)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("Document changed during resize.");
        ApplySnapshot(ProposeInstanceGeometry(Snapshot, id, size, placement));
    }

    // Resize and opt-in neighbor relocation share one validated snapshot and history entry.
    public static ProjectSnapshot ProposeAssistedResize(ProjectSnapshot snapshot, Guid id,
        InstanceSize size, FixedPlacement? placement, ImmutableArray<AssistedMove> moves)
    {
        if (moves.IsDefault || moves.Length > 4 || moves.Select(m => m.Id).Distinct().Count() != moves.Length)
            throw new ArgumentException("補助移動の候補が不正です。");
        var original = snapshot.Parts.Single(p => p.Id == id).Placement;
        if (original?.Assisted != placement?.Assisted || original?.PageIndex != placement?.PageIndex)
            throw new InvalidOperationException("リサイズ中に配置方式またはページを変更できません。");
        var proposed = ProposeInstanceGeometry(snapshot, id, size, placement);
        if (moves.Length > 0 && original is null)
            throw new InvalidOperationException("固定座標のリサイズのみ近傍移動を利用できます。");
        foreach (var move in moves)
        {
            var part = snapshot.Parts.SingleOrDefault(p => p.Id == move.Id);
            if (move.Id == id || part is null || part.Placement is not { Assisted: true } neighbor ||
                neighbor.PageIndex != original?.PageIndex)
                throw new InvalidOperationException("明示的に補助配置にした同一ページのパーツだけ移動できます。");
            var next = neighbor with { X = move.X, Y = move.Y };
            next.Validate();
            proposed = proposed with
            {
                Parts = proposed.Parts.SetItem(snapshot.Parts.IndexOf(part), part with { Placement = next })
            };
        }
        proposed.Validate();
        return proposed;
    }

    public void SetAssistedResize(ProjectSnapshot expected, Guid id, InstanceSize size,
        FixedPlacement? placement, ImmutableArray<AssistedMove> moves)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("Document changed during resize.");
        ApplySnapshot(ProposeAssistedResize(Snapshot, id, size, placement, moves));
    }

    // Explicit conversion or same-page move, including only opted-in neighbors.
    public static ProjectSnapshot ProposeAssistedPlacement(ProjectSnapshot snapshot, Guid id,
        FixedPlacement placement, ImmutableArray<AssistedMove> moves)
    {
        if (!placement.Assisted || moves.IsDefault || moves.Length > 4 ||
            moves.Select(m => m.Id).Distinct().Count() != moves.Length)
            throw new ArgumentException("補助配置の候補が不正です。");
        var part = snapshot.Parts.Single(p => p.Id == id);
        if (part.Placement is { } old &&
            (old.PageIndex != placement.PageIndex || old.Width != placement.Width ||
             (!old.Assisted && (old.X != placement.X || old.Y != placement.Y))))
            throw new InvalidOperationException("配置切替や移動でページ・寸法を変更できません。");
        if (part.Placement?.Assisted != true && !moves.IsEmpty)
            throw new InvalidOperationException("配置切替では近傍を移動できません。");
        var parts = snapshot.Parts.SetItem(snapshot.Parts.IndexOf(part), part with { Placement = placement });
        foreach (var move in moves)
        {
            var neighbor = snapshot.Parts.SingleOrDefault(p => p.Id == move.Id);
            if (move.Id == id || neighbor?.Placement is not { Assisted: true } at ||
                at.PageIndex != placement.PageIndex)
                throw new InvalidOperationException("同一ページの補助配置だけ移動できます。");
            parts = parts.SetItem(snapshot.Parts.IndexOf(neighbor), neighbor with
                { Placement = at with { X = move.X, Y = move.Y } });
        }
        var proposed = snapshot with { Parts = parts };
        proposed.Validate();
        return proposed;
    }

    public void CommitAssistedPlacement(ProjectSnapshot expected, Guid id,
        FixedPlacement placement, ImmutableArray<AssistedMove> moves)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("Document changed during placement.");
        ApplySnapshot(ProposeAssistedPlacement(Snapshot, id, placement, moves));
    }

    public void SetAssistedPlacement(ProjectSnapshot expected, Guid id, bool enabled)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("Document changed during placement.");
        var index = IndexOf(id);
        var part = Snapshot.Parts[index];
        var placement = part.Placement ?? throw new InvalidOperationException("先にパーツを自由配置してください。");
        Apply(Snapshot.Parts.SetItem(index, part with { Placement = placement with { Assisted = enabled } }));
    }

    // Explicit region creation/change/removal, never split or duplicate source.
    public static ProjectSnapshot ProposeLinkedRegions(ProjectSnapshot snapshot, Guid id,
        ImmutableArray<LinkedTextRegion>? regions)
    {
        var part = snapshot.Parts.Single(p => p.Id == id);
        if (part.Kind != PartKind.Body || part.Template is not null || part.Placement is not null || part.Size is not null)
            throw new InvalidOperationException("個別寸法・固定配置のない本文を選択してください。");
        var result = snapshot with { Parts = snapshot.Parts.SetItem(snapshot.Parts.IndexOf(part),
            part with { LinkedRegions = regions }) };
        result.Validate();
        return result;
    }

    public void SetLinkedRegions(ProjectSnapshot expected, Guid id, ImmutableArray<LinkedTextRegion>? regions)
    {
        if (!ReferenceEquals(expected, Snapshot))
            throw new InvalidOperationException("Document changed during region editing.");
        ApplySnapshot(ProposeLinkedRegions(Snapshot, id, regions));
    }

    // Explicit logical split, not a publication fragment. Preserve every UTF-16
    // character and the first ID; the new suffix has an independent size.
    public Guid SplitBody(ProjectSnapshot expected, Guid id, int offset, InstanceSize? secondSize = null)
    {
        if (!ReferenceEquals(expected, Snapshot)) throw new InvalidOperationException("Document changed during split.");
        var index = IndexOf(id);
        var part = Snapshot.Parts[index];
        if (part.Kind != PartKind.Body || part.Template is not null || part.Placement is not null || part.HasLinkedRegions ||
            offset <= 0 || offset >= part.Text.Length ||
            !System.Globalization.StringInfo.ParseCombiningCharacters(part.Text).Contains(offset) ||
            (part.Text[offset - 1] == '\r' && part.Text[offset] == '\n'))
            throw new ArgumentException("本文を有効な文字境界で分割してください。");
        secondSize?.Validate();
        var suffix = DocumentPart.Create(text: part.Text[offset..]) with { Size = secondSize ?? part.Size };
        Apply(Snapshot.Parts.SetItem(index, part with { Text = part.Text[..offset] }).Insert(index + 1, suffix));
        return suffix.Id;
    }

    public void SetSpatialFlow(bool enabled) => ApplySnapshot(Snapshot with { SpatialFlow = enabled });

    public void SetPlacement(long expectedRevision, Guid id, FixedPlacement? placement)
    {
        if (expectedRevision != Snapshot.Revision)
            throw new InvalidOperationException("Document changed during drag.");
        var index = IndexOf(id);
        placement?.Validate();
        Apply(Snapshot.Parts.SetItem(index, Snapshot.Parts[index] with { Placement = placement }));
    }

    public void RegisterTemplate(TemplateDefinition definition)
    {
        definition.Validate();
        if (definition.Version != 1 || Snapshot.Definitions.Any(t => t.Id == definition.Id ||
            string.Equals(t.Name, definition.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("同名または同じIDのパーツが既にあります。");
        ApplySnapshot(Snapshot with { TemplateDefinitions = Snapshot.Definitions.Add(definition) });
    }

    public void RegisterTemplateVersion(TemplateDefinition definition) =>
        ApplySnapshot(Snapshot with { TemplateDefinitions = TemplateVersions.Add(Snapshot, definition) });

    // Null partId explicitly requests all instances of this template in the project.
    public void ApplyLatestTemplate(Guid templateId, Guid? partId) =>
        Apply(TemplateVersions.ApplyLatest(Snapshot, templateId, partId));

    public Guid InsertTemplate(Guid? after, TemplateReference reference)
    {
        var definition = Snapshot.GetTemplate(reference);
        var part = new DocumentPart(Guid.NewGuid(), PartKind.Body, "", null, reference, definition.DefaultFields());
        var index = after.HasValue ? IndexOf(after.Value) + 1 : 0;
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    public void ReplaceFieldText(Guid partId, Guid elementId, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var index = IndexOf(partId);
        var part = Snapshot.Parts[index];
        if (part.FieldValues is not { } fields) throw new ArgumentException("Not a template instance.");
        var field = fields.FirstOrDefault(f => f.ElementId == elementId)
            ?? throw new ArgumentException("Unknown field.");
        if (field.Text == text) return;
        Apply(Snapshot.Parts.SetItem(index, part with
        { FieldValues = fields.SetItem(fields.IndexOf(field), field with { Text = text }) }));
    }

    public void RestoreContent(ProjectSnapshot source)
    {
        source.Validate();
        if (source.ProjectId != Snapshot.ProjectId || source.Name != Snapshot.Name)
            throw new InvalidDataException("別のプロジェクトの内容は復元できません。");
        // Restore as a new undoable edit, never move the revision backwards.
        ApplySnapshot(source);
    }

    private ProjectSnapshot Candidate(ProjectSnapshot content)
    {
        var next = content with { Revision = checked(Snapshot.Revision + 1) };
        next.Validate();
        return next;
    }

    private void Apply(ImmutableArray<DocumentPart> parts)
    {
        ApplySnapshot(Snapshot with { Parts = parts });
    }

    private void ApplySnapshot(ProjectSnapshot content)
    {
        if (Snapshot.DocumentEquals(content)) return;
        var next = Candidate(content);
        _undo.Push(Snapshot);
        _redo.Clear();
        Snapshot = next;
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var next = Candidate(_undo.Peek());
        _redo.Push(Snapshot);
        _undo.Pop();
        Snapshot = next;
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var next = Candidate(_redo.Peek());
        _undo.Push(Snapshot);
        _redo.Pop();
        Snapshot = next;
        return true;
    }

    public void MarkSaved(long revision)
    {
        // Save is synchronous at present; do not mark a different snapshot as saved.
        if (revision != Snapshot.Revision || revision < SavedRevision)
            throw new ArgumentOutOfRangeException(nameof(revision));
        SavedRevision = revision;
        _saved = Snapshot;
    }
}
