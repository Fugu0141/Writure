using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PageFlowDragTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void PhysicalDragUsesVariableHeightsAndCommitsOnlyOnRelease()
    {
        var a = DocumentPart.Create(text: "A");
        var b = DocumentPart.Create(text: "B\nB");
        var c = DocumentPart.Create(text: "C");
        var fixedPart = DocumentPart.Create(text: "F") with { Placement = new(0, 100, 30) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, fixedPart, b, c] };
        var s = new DocumentSession(snapshot);
        var layout = new PaginatedLayout(new Measurer()).Arrange(snapshot, new(150, 200, 5));
        Assert.True(layout.IsSuccess);
        var blocks = PageFlowDrag.Blocks(snapshot, layout.Pages[0], new(layout.Pages), 0);
        Assert.Equal(new[] { a.Id, b.Id, c.Id }, blocks.Select(x => x.Id));
        var d = new PageFlowDrag(snapshot, blocks, a.Id, blocks[0].Top + 3);
        Assert.True(d.Move(blocks[^1].Bottom + 10));
        Assert.Equal(new[] { b.Id, c.Id, a.Id }, d.Order);
        Assert.Same(snapshot, s.Snapshot);
        Assert.True(d.Move(blocks[0].Top - 10));
        Assert.False(d.Changed);
        Assert.True(d.Move(blocks[^1].Bottom + 10));
        s.ReorderFlow(snapshot.Revision, d.Order);
        Assert.Equal(new[] { b.Id, fixedPart.Id, c.Id, a.Id }, s.Snapshot.Parts.Select(x => x.Id));
        Assert.True(s.Undo());
        Assert.True(snapshot.DocumentEquals(s.Snapshot));
    }

    [Fact]
    public void NonprintingAndSplitPartsAreBarriers()
    {
        var a = DocumentPart.Create(text: "A");
        var blank = DocumentPart.Create();
        var b = DocumentPart.Create(text: "B");
        var c = DocumentPart.Create(text: "C");
        var longPart = DocumentPart.Create(text: string.Join("\n", Enumerable.Repeat("D", 20)));
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, blank, b, c, longPart] };
        var layout = new PaginatedLayout(new Measurer()).Arrange(snapshot, new(100, 100, 5));
        Assert.True(layout.IsSuccess);
        var blocks = PageFlowDrag.Blocks(snapshot, layout.Pages[0], new(layout.Pages), 0);
        Assert.Equal(new[] { a.Id, c.Id }, blocks.Select(x => x.Id));
        Assert.All(Enumerable.Range(0, blocks.Length), i => Assert.False(PageFlowDrag.CanMove(blocks, i)));
        Assert.Throws<ArgumentException>(() => new PageFlowDrag(snapshot, blocks, a.Id, 10));
    }
}
