using Writure.Core.Editing;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class EditingTests
{
    [Fact]
    public void TriggerConvertsOnlyExactPrefixAndUndoRestoresLiteral()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "#", true);
        session.ReplacePartText(id, "# ", true);
        Assert.Equal(new DocumentPart(id, PartKind.Heading, ""), session.Snapshot.Parts[0]);
        Assert.True(session.Undo());
        Assert.Equal(new DocumentPart(id, PartKind.Body, "#"), session.Snapshot.Parts[0]);
        Assert.True(session.Redo());
        Assert.Equal(PartKind.Heading, session.Snapshot.Parts[0].Kind);
        session.ReplacePartText(id, "# ", true);
        Assert.Equal("# ", session.Snapshot.Parts[0].Text);
    }

    [Theory]
    [InlineData("# 日本語")]
    [InlineData("abc # ")]
    [InlineData("# ")]
    public void LongerOrSingleEventInputRemainsLiteral(string text)
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, text, true);
        Assert.Equal(new DocumentPart(id, PartKind.Body, text), session.Snapshot.Parts[0]);
    }

    [Fact]
    public void InsertDeleteUndoRedoAndSavedState()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        var second = session.InsertAfter(id, PartKind.Heading);
        session.ReplacePartText(second, "日本語");
        session.MarkSaved(session.Snapshot.Revision);
        session.Delete(second);
        Assert.True(session.IsDirty);
        Assert.True(session.Undo());
        Assert.False(session.IsDirty);
        Assert.Equal("日本語", session.Snapshot.Parts[1].Text);
        Assert.True(session.Redo());
        Assert.True(session.IsDirty);
        session.Delete(id);
        Assert.Single(session.Snapshot.Parts);
        Assert.NotEqual(id, session.Snapshot.Parts[0].Id);
        Assert.True(session.Undo());
        Assert.Equal(id, session.Snapshot.Parts[0].Id);
        session.ReplacePartText(id, "new");
        Assert.False(session.CanRedo);
    }

    [Fact]
    public void InsertBeforeAndAfterPreservesExistingIdsAndSupportsUndo()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var middle = session.Snapshot.Parts[0].Id;
        var first = session.InsertBefore(middle, PartKind.Body);
        var last = session.InsertAfter(middle, PartKind.Body);
        Assert.Equal(new[] { first, middle, last }, session.Snapshot.Parts.Select(p => p.Id));
        Assert.True(session.Undo());
        Assert.Equal(new[] { first, middle }, session.Snapshot.Parts.Select(p => p.Id));
        Assert.True(session.Undo());
        Assert.Equal(middle, Assert.Single(session.Snapshot.Parts).Id);
        Assert.True(session.Redo());
        Assert.Equal(first, session.Snapshot.Parts[0].Id);
        var before = session.Snapshot;
        Assert.Throws<ArgumentException>(() => session.InsertBefore(Guid.NewGuid(), PartKind.Body));
        Assert.Same(before, session.Snapshot);
    }

    [Fact]
    public void InvalidCommandDoesNotChangeStateOrHistory()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var original = session.Snapshot;
        Assert.Throws<InvalidDataException>(() => session.InsertAfter(null, (PartKind)99));
        Assert.Same(original, session.Snapshot);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void DuplicatePartIdentityIsRejected()
    {
        var snapshot = ProjectSnapshot.Create("Book");
        var invalid = snapshot with { Parts = [snapshot.Parts[0], snapshot.Parts[0]] };
        Assert.Throws<InvalidDataException>(invalid.Validate);
    }
}
