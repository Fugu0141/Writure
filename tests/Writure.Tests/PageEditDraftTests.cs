using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageEditDraftTests
{
    [Fact]
    public void SourceEqualityUsesOffsetsByValue()
    {
        var a = new TextSource(null, 1, [1, 2, 3]);
        var b = new TextSource(null, 1, [1, 2, 3]);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new TextSource(null, 1, [1, 2, 4]));
    }

    [Fact]
    public void DraftIsTransientUntilApplyAndOneUndoRestoresWholeInput()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "first\nsecond\nthird");
        var before = session.Snapshot;
        var draft = new PageEditDraft(before, new(id, null, 6, "second"));
        Assert.Equal("first\nsecond\nthird", draft.OriginalText);
        Assert.Same(before, session.Snapshot);
        draft.Apply(session, "first\nchanged\nthird");
        Assert.Equal(id, session.Snapshot.Parts[0].Id);
        Assert.Equal(before.Revision + 1, session.Snapshot.Revision);
        Assert.True(session.Undo());
        Assert.True(before.DocumentEquals(session.Snapshot));
        Assert.Throws<InvalidOperationException>(() => draft.Apply(session, "stale"));
    }

    [Fact]
    public void SequentialNativeChangesAreRecoverableAndRestoreIsAnUndoableEdit()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        var draft = new PageEditDraft(session.Snapshot, new(id, null, 0, ""));
        draft.Apply(session, "日");
        var first = session.Snapshot;
        draft.Apply(session, "日本");
        Assert.Same(session.Snapshot, draft.CurrentSnapshot);
        Assert.True(session.IsDirty);
        Assert.Equal(first.Revision + 1, session.Snapshot.Revision);
        draft.Apply(session, "日本");
        Assert.Equal(first.Revision + 1, session.Snapshot.Revision);
        draft.RestoreOriginal(session);
        Assert.False(session.IsDirty);
        Assert.True(session.Undo());
        Assert.Equal("日本", session.Snapshot.Parts[0].Text);
        Assert.Throws<InvalidOperationException>(() => draft.Apply(session, "stale"));
    }

    [Fact]
    public void OutsideEditRejectsBothLiveApplyAndRestore()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        var draft = new PageEditDraft(session.Snapshot, new(id, null, 0, ""));
        draft.Apply(session, "a");
        session.InsertAfter(id, PartKind.Body);
        var changed = session.Snapshot;
        Assert.Throws<InvalidOperationException>(() => draft.Apply(session, "b"));
        Assert.Throws<InvalidOperationException>(() => draft.RestoreOriginal(session));
        Assert.Same(changed, session.Snapshot);
    }

    [Fact]
    public void UnchangedDraftDoesNotAddHistoryAndInvalidOffsetIsRejected()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        var initial = session.Snapshot;
        var draft = new PageEditDraft(initial, new(id, null, 0, ""));
        draft.Apply(session, "");
        Assert.Same(initial, session.Snapshot);
        Assert.False(session.CanUndo);
        Assert.False(session.IsDirty);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PageEditDraft(initial, new(id, null, 1, "")));
        Assert.Throws<InvalidOperationException>(() => new PageEditDraft(initial, new(Guid.NewGuid(), null, 0, "")));
    }

    [Fact]
    public void TemplateDraftEditsOnlyChosenFieldAndRejectsNonField()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20, 0xff000000, "", "title"),
             new(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 20, 0xff000000, "", "body")]);
        session.RegisterTemplate(t);
        var id = session.InsertTemplate(null, t.Reference);
        session.ReplaceFieldText(id, t.Elements[0].Id, "Title");
        session.ReplaceFieldText(id, t.Elements[1].Id, "Body");
        Assert.Throws<InvalidOperationException>(() => new PageEditDraft(session.Snapshot, new(id, null, 0, "")));
        var draft = new PageEditDraft(session.Snapshot, new(id, t.Elements[1].Id, 2, "Body"));
        draft.Apply(session, "New body");
        var part = session.Snapshot.Parts[0];
        Assert.Equal(t.Reference, part.Template);
        Assert.Equal("Title", part.FieldValues!.Value[0].Text);
        Assert.Equal("New body", part.FieldValues!.Value[1].Text);
    }
}
