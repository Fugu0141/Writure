using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PagePartIndexTests
{
    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void SplitPartMapsToEveryPageAndReflowDoesNotChangeIdentity()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = s.Snapshot.Parts[0].Id;
        var empty = s.InsertAfter(id, PartKind.Body);
        s.ReplacePartText(id, "ABCDEFGHIJ");
        var layout = new PaginatedLayout(new FixedMeasurer());
        var paper = new PaperSize(20, 45, 5);
        var result = layout.Arrange(s.Snapshot, paper);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var index = new PagePartIndex(result.Pages);
        Assert.Equal(4, index.PageCount);
        Assert.Equal(new[] { 0, 1, 2, 3 }, index.PagesForPart(id));
        Assert.All(Enumerable.Range(0, index.PageCount), p => Assert.Equal(id, Assert.Single(index.PartsOnPage(p))));
        Assert.Empty(index.PagesForPart(empty));
        Assert.Equal(2, index.PageForSelection(id, 2));
        s.ReplacePartText(id, "A");
        var updated = new PagePartIndex(layout.Arrange(s.Snapshot, paper).Pages);
        Assert.Equal(0, updated.PageForSelection(id, 2));
        Assert.Equal(id, Assert.Single(updated.PartsOnPage(0)));
        Assert.True(s.Undo());
        Assert.Equal(4, new PagePartIndex(layout.Arrange(s.Snapshot, paper).Pages).PageCount);
    }

    [Fact]
    public void NonTextTemplateAndFixedOverlayAppearInIndex()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 20, 20,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 20, 20, 0xffeeeeee, "", null)]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        var fixedId = s.Snapshot.Parts[1].Id;
        s.ReplacePartText(fixedId, "F");
        s.SetPlacement(s.Snapshot.Revision, fixedId, new(0, 0, 10));
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(40, 50, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var index = new PagePartIndex(result.Pages);
        Assert.Equal(new[] { id, fixedId }, index.PartsOnPage(0));
        Assert.Equal(new[] { 0 }, index.PagesForPart(id));
    }
}
