using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageSpatialDragTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    private static (DocumentSession Session, Guid A, Guid B, Guid C) Create()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        TemplateDefinition Box(string name, double w, double h) =>
            new(Guid.NewGuid(), 1, name, w, h,
                [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, w, h, 0xff123456, "", null)]);
        var a = Box("A", 30, 20); var b = Box("B", 25, 35); var c = Box("C", 30, 15);
        s.RegisterTemplate(a); s.RegisterTemplate(b); s.RegisterTemplate(c);
        var ai = s.InsertTemplate(null, a.Reference); var bi = s.InsertTemplate(ai, b.Reference);
        var ci = s.InsertTemplate(bi, c.Reference); s.SetSpatialFlow(true);
        return (s, ai, bi, ci);
    }

    [Fact]
    public void HorizontalPathSwapsMixedSizesAndCommitsOneUndo()
    {
        var (s, a, b, c) = Create();
        var snapshot = s.Snapshot;
        var l = new PaginatedLayout(new Measurer());
        var paper = new PaperSize(120, 100, 5);
        var page = l.Arrange(snapshot, paper).Pages[0];
        var d = new PageSpatialDrag(snapshot, page, a, new(20, 10));
        Assert.True(d.Move(new(50, 10), order => l.Arrange(FlowPermutation.Apply(snapshot, order), paper).Pages[0]));
        Assert.Equal(b, d.Order[0]); Assert.Equal(a, d.Order[1]);
        Assert.Equal(30, d.Preview.Roots.Single(r => r.PartId == a).Bounds.Width);
        Assert.Equal(35, d.Preview.Roots.Single(r => r.PartId == b).Bounds.Height);
        Assert.Same(snapshot, s.Snapshot);
        s.ReorderFlow(snapshot.Revision, d.Order);
        Assert.True(s.Undo()); Assert.True(snapshot.DocumentEquals(s.Snapshot));
        Assert.True(s.Redo()); Assert.Equal(b, s.Snapshot.Parts[0].Id);
    }

    [Fact]
    public void CandidateFailureDoesNotChangeOrderAndEmptyPartIsABarrier()
    {
        var (s, a, b, c) = Create();
        var snapshot = s.Snapshot;
        var l = new PaginatedLayout(new Measurer());
        var paper = new PaperSize(120, 100, 5);
        var page = l.Arrange(snapshot, paper).Pages[0];
        var d = new PageSpatialDrag(snapshot, page, a, new(20, 10));
        Assert.False(d.Move(new(50, 10), _ => null));
        Assert.False(d.Changed);
        Assert.Same(page, d.Preview);
        var blank = snapshot.Parts[^1];
        var withBarrier = snapshot with { Parts = [snapshot.Parts[0], blank, snapshot.Parts[1], snapshot.Parts[2]] };
        var separated = l.Arrange(withBarrier, paper).Pages[0];
        Assert.Single(PageSpatialDrag.Group(withBarrier, separated, a));
        Assert.Throws<ArgumentException>(() => new PageSpatialDrag(withBarrier, separated, a, new(20, 10)));
    }
}
