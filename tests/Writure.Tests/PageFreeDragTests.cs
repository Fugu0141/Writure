using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PageFreeDragTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void FixedOnlyPageUsesMeasuredBoundsAndKeepsPageWidthAndGrabOffset()
    {
        var part = DocumentPart.Create(text: "AB") with { Placement = new(10, 20, 30, 2) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(100, 100, 5);
        var result = new PaginatedLayout(new Measurer()).Arrange(snapshot, paper);
        Assert.True(result.IsSuccess);
        var root = Assert.Single(result.Pages[2].Roots);
        Assert.Equal(new PaperRect(15, 25, 30, 10), root.Bounds);
        var d = new PageFreeDrag(snapshot, paper, 2, root, new(95, 30));
        Assert.False(d.Move(new(97, 31)));
        Assert.False(d.Changed);
        Assert.True(d.Move(new(100, 40)));
        Assert.Equal(new FixedPlacement(15, 30, 30, 2), d.Candidate);
        Assert.True(d.Move(new(300, 300)));
        Assert.Equal(new FixedPlacement(60, 80, 30, 2), d.Candidate);
        var s = new DocumentSession(snapshot);
        s.SetPlacement(snapshot.Revision, part.Id, d.Candidate);
        Assert.True(s.Undo());
        Assert.Equal(part.Placement, s.Snapshot.Parts[0].Placement);
    }

    [Fact]
    public void FlowRootPreservesWidthAndDoesNotConvertOnReturnOrClick()
    {
        var p = DocumentPart.Create(text: "AB\nCD");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        var paper = new PaperSize(100, 100, 5);
        var result = new PaginatedLayout(new Measurer()).Arrange(snapshot, paper);
        var root = Assert.Single(result.Pages[0].Roots);
        Assert.Equal(new PaperRect(5, 5, 90, 22), root.Bounds);
        var d = new PageFreeDrag(snapshot, paper, 0, root, new(95, 12));
        Assert.False(d.Changed);
        Assert.True(d.Move(new(150, 200)));
        Assert.Equal(new FixedPlacement(0, 68, 90), d.Candidate);
        Assert.True(d.Changed);
        d.Move(new(95, 12));
        Assert.False(d.Changed);
        var split = new PaginatedLayout(new Measurer()).Arrange(snapshot, new(100, 22, 5));
        Assert.True(split.IsSuccess);
        Assert.All(split.Pages, page => Assert.Empty(page.Roots));
    }
}
