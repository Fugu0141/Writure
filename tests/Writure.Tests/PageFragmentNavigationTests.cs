using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PageFragmentNavigationTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void AdjacentNavigationUsesLatestRangesAfterEditingAndPreservesIdentity()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "ABCDEFGHIJ");
        var m = new Measurer();
        var paper = new PaperSize(30, 34, 5);
        var layout = new PaginatedLayout(m);
        var original = layout.Arrange(session.Snapshot, paper);
        var region = PageInputRegion.Find(original.Pages[0], m, id, null)!;
        var draft = new PageEditDraft(session.Snapshot, new(id, null, 0, ""), region);
        draft.Apply(session, "123456");
        var updated = layout.Arrange(session.Snapshot, paper);
        Assert.True(updated.IsSuccess);
        var next = PageFragmentNavigation.Adjacent(updated.Pages, id, null, 0, false)!;
        Assert.Equal(1, next.PageIndex);
        Assert.Equal(4, next.Text.Start);
        var nextRegion = PageInputRegion.Find(updated.Pages[next.PageIndex], m, id, null)!;
        var nextDraft = new PageEditDraft(session.Snapshot, next.Text, nextRegion);
        Assert.Equal("56EF", nextDraft.OriginalEditableText);
        nextDraft.Apply(session, "X");
        Assert.Equal("1234XGHIJ", session.Snapshot.Parts[0].Text);
        Assert.Equal(id, Assert.Single(session.Snapshot.Parts).Id);
        Assert.True(session.Undo());
        Assert.Equal("123456EFGHIJ", session.Snapshot.Parts[0].Text);
        Assert.Throws<InvalidOperationException>(() => draft.Apply(session, "stale"));
    }

    [Fact]
    public void SharedWrapBoundaryPrefersCurrentPageAndNextPreviousUseEdges()
    {
        var p = DocumentPart.Create(text: "ABCDEFGHIJ");
        var result = new PaginatedLayout(new Measurer()).Arrange(ProjectSnapshot.Create("Book") with { Parts = [p] },
            new(30, 34, 5));
        Assert.True(result.IsSuccess);
        Assert.Equal(0, PageFragmentNavigation.AtCaret(result.Pages, p.Id, null, 4, 0)!.PageIndex);
        Assert.Equal(1, PageFragmentNavigation.AtCaret(result.Pages, p.Id, null, 4, 1)!.PageIndex);
        Assert.Equal(4, PageFragmentNavigation.Adjacent(result.Pages, p.Id, null, 1, true)!.Text.Start);
        Assert.Null(PageFragmentNavigation.Adjacent(result.Pages, p.Id, null, 2, false));
        Assert.Null(PageFragmentNavigation.AtCaret(result.Pages, p.Id, null, 11, 2));
    }

    [Fact]
    public void UndrawnNewlinePreservesCaretAndAllowsWholeInputFallback()
    {
        var p = DocumentPart.Create(text: "AB\r\nCD");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(snapshot, new(30, 22, 5));
        var destination = PageFragmentNavigation.AtCaret(result.Pages, p.Id, null, 3, 0)!;
        Assert.Equal(3, destination.Text.Start);
        var region = PageInputRegion.Find(result.Pages[destination.PageIndex], m, p.Id, null);
        Assert.False(new PageEditDraft(snapshot, destination.Text, region).IsPageRange);
    }

    [Fact]
    public void NavigationSkipsOtherFieldsAndBlankPages()
    {
        var id = Guid.NewGuid(); var field = Guid.NewGuid(); var other = Guid.NewGuid();
        var paper = new PaperSize(100, 100, 5);
        var style = TextStyle.For(PartKind.Body);
        var line = new DrawLine(id, "AB", style, 5, 13, new(field, 0, [0, 1, 2]), 20);
        var pages = System.Collections.Immutable.ImmutableArray.Create(
            new PageLayout(paper, [line]),
            new PageLayout(paper, []),
            new PageLayout(paper, [line with { Source = new(other, 0, [0, 1, 2]) }]),
            new PageLayout(paper, [line with { Source = new(field, 2, [2, 3, 4]) }]));
        Assert.Equal(3, PageFragmentNavigation.Adjacent(pages, id, field, 0, false)!.PageIndex);
        Assert.Equal(0, PageFragmentNavigation.Adjacent(pages, id, field, 3, true)!.PageIndex);
        Assert.Null(PageFragmentNavigation.Adjacent(pages, id, other, 2, false));
        Assert.Equal(0, PageFragmentNavigation.Endpoint(pages, id, field, false)!.PageIndex);
        var end = PageFragmentNavigation.Endpoint(pages, id, field, true)!;
        Assert.Equal(3, end.PageIndex);
        Assert.Equal(4, end.Text.Start);
        Assert.Equal(2, PageFragmentNavigation.Endpoint(pages, id, other, true)!.PageIndex);
        Assert.Null(PageFragmentNavigation.Endpoint(pages, id, Guid.NewGuid(), false));
    }
}
