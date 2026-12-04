using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PaperGapTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void LayoutRecordsOnlyFlowBoundariesAndNotIntermediateFragments()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(a, "ABCDEFGHIJ");
        var b = s.InsertAfter(a, PartKind.Body);
        s.ReplacePartText(b, "K");
        var fixedId = s.InsertAfter(a, PartKind.Body);
        s.ReplacePartText(fixedId, "X");
        s.SetPlacement(s.Snapshot.Revision, fixedId, new(0, 0, 20, 1));
        var result = new PaginatedLayout(new Measurer()).Arrange(s.Snapshot, new(30, 34, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(new FlowGap(null, 5), Assert.Single(result.Pages[0].FlowGaps));
        Assert.Empty(result.Pages[1].FlowGaps);
        Assert.Equal(new FlowGap(a, 20), Assert.Single(result.Pages[2].FlowGaps));
        Assert.Equal(b, Assert.Single(result.Pages[3].FlowGaps).After);
        Assert.DoesNotContain(result.Pages.SelectMany(p => p.FlowGaps), g => g.After == fixedId);
    }

    [Fact]
    public void EmptyGapIsTransientAndSequentialInputKeepsOnePart()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        var before = s.Snapshot;
        var draft = new PaperGapDraft(before, a);
        draft.Apply(s, "");
        Assert.Same(before, s.Snapshot);
        Assert.Null(draft.PartId);
        draft.Apply(s, "日");
        var id = draft.PartId!.Value;
        draft.Apply(s, "日本");
        Assert.Equal(new[] { a, id }, s.Snapshot.Parts.Select(p => p.Id));
        Assert.Equal("日本", s.Snapshot.Parts[1].Text);
        Assert.Same(s.Snapshot, draft.CurrentSnapshot);
        Assert.True(s.Undo());
        Assert.Equal("日", s.Snapshot.Parts[1].Text);
        Assert.Throws<InvalidOperationException>(() => draft.Apply(s, "stale"));
        Assert.True(s.Undo());
        Assert.True(before.DocumentEquals(s.Snapshot));
    }

    [Fact]
    public void InsertedPartMayBeClearedWithoutCreatingAnotherId()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var draft = new PaperGapDraft(s.Snapshot, null);
        draft.Apply(s, "# literal");
        var id = draft.PartId;
        draft.Apply(s, "");
        draft.Apply(s, "text");
        Assert.Equal(id, s.Snapshot.Parts[0].Id);
        Assert.Equal(2, s.Snapshot.Parts.Length);
        Assert.Equal("text", s.Snapshot.Parts[0].Text);
        Assert.Equal(PartKind.Body, s.Snapshot.Parts[0].Kind);
    }
}
