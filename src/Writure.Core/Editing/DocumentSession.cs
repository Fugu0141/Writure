using System.Collections.Immutable;
using Writure.Core.Input;
using Writure.Core.Model;

namespace Writure.Core.Editing;

public sealed class DocumentSession
{
    private readonly Stack<ImmutableArray<DocumentPart>> _undo = new();
    private readonly Stack<ImmutableArray<DocumentPart>> _redo = new();
    private ImmutableArray<DocumentPart> _savedParts;
    public ProjectSnapshot Snapshot { get; private set; }
    public long SavedRevision { get; private set; }
    public bool IsDirty => !_savedParts.SequenceEqual(Snapshot.Parts);
    public bool CanUndo => _undo.Count != 0;
    public bool CanRedo => _redo.Count != 0;

    public DocumentSession(ProjectSnapshot snapshot)
    {
        snapshot.Validate();
        Snapshot = snapshot;
        SavedRevision = snapshot.Revision;
        _savedParts = snapshot.Parts;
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
        var next = interpretTrigger ? StandardInput.Apply(previous, text) : previous with { Text = text };
        if (next != previous) Apply(Snapshot.Parts.SetItem(index, next));
        return next;
    }

    public Guid InsertAfter(Guid? after, PartKind kind)
    {
        var index = after.HasValue ? IndexOf(after.Value) + 1 : 0;
        var part = DocumentPart.Create(kind);
        Apply(Snapshot.Parts.Insert(index, part));
        return part.Id;
    }

    public void ChangeKind(Guid id, PartKind kind)
    {
        var index = IndexOf(id);
        var part = Snapshot.Parts[index];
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
        var flow = Snapshot.Parts.Where(p => p.Placement is null).ToDictionary(p => p.Id);
        if (order.IsDefault || order.Length != flow.Count ||
            order.Distinct().Count() != order.Length || order.Any(id => !flow.ContainsKey(id)))
            throw new ArgumentException("Invalid flow permutation.", nameof(order));
        var next = 0;
        Apply(Snapshot.Parts.Select(p => p.Placement is null ? flow[order[next++]] : p).ToImmutableArray());
    }

    public void SetPlacement(long expectedRevision, Guid id, FixedPlacement? placement)
    {
        if (expectedRevision != Snapshot.Revision)
            throw new InvalidOperationException("Document changed during drag.");
        var index = IndexOf(id);
        placement?.Validate();
        Apply(Snapshot.Parts.SetItem(index, Snapshot.Parts[index] with { Placement = placement }));
    }

    private ProjectSnapshot Candidate(ImmutableArray<DocumentPart> parts)
    {
        var next = Snapshot with { Parts = parts, Revision = checked(Snapshot.Revision + 1) };
        next.Validate();
        return next;
    }

    private void Apply(ImmutableArray<DocumentPart> parts)
    {
        if (Snapshot.Parts.SequenceEqual(parts)) return;
        var next = Candidate(parts);
        _undo.Push(Snapshot.Parts);
        _redo.Clear();
        Snapshot = next;
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var next = Candidate(_undo.Peek());
        _redo.Push(Snapshot.Parts);
        _undo.Pop();
        Snapshot = next;
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var next = Candidate(_redo.Peek());
        _undo.Push(Snapshot.Parts);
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
        _savedParts = Snapshot.Parts;
    }
}
