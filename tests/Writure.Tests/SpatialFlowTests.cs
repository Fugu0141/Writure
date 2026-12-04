using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class SpatialFlowTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    private static TemplateDefinition Box(string name, double w, double h) =>
        new(Guid.NewGuid(), 1, name, w, h,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, w, h, 0xff123456, "", null)]);

    [Fact]
    public void MixedRootsPackAcrossAndDownWithoutResizing()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = Box("A", 40, 20); var b = Box("B", 30, 35); var c = Box("C", 45, 15);
        s.RegisterTemplate(a); s.RegisterTemplate(b); s.RegisterTemplate(c);
        var ai = s.InsertTemplate(null, a.Reference);
        var bi = s.InsertTemplate(ai, b.Reference);
        var ci = s.InsertTemplate(bi, c.Reference);
        s.ReplacePartText(s.Snapshot.Parts[^1].Id, "Text");
        var l = new PaginatedLayout(new Measurer());
        var paper = new PaperSize(110, 150, 5);
        var old = l.Arrange(s.Snapshot, paper);
        Assert.Equal(5, old.Pages[0].Roots[1].Bounds.X);
        s.SetSpatialFlow(true);
        var result = l.Arrange(s.Snapshot, paper);
        Assert.True(result.IsSuccess);
        var roots = result.Pages[0].Roots.ToDictionary(r => r.PartId, r => r.Bounds);
        Assert.Equal(new PaperRect(5, 5, 40, 20), roots[ai]);
        Assert.Equal(new PaperRect(51, 5, 30, 35), roots[bi]);
        Assert.Equal(new PaperRect(5, 46, 45, 15), roots[ci]);
        Assert.Equal(67, roots[s.Snapshot.Parts[^1].Id].Y);
        Assert.Equal(roots[bi].X, result.Pages[0].Commands.OfType<DrawRectangle>().ElementAt(1).X);
        Assert.True(s.Undo());
        Assert.False(s.Snapshot.SpatialFlow);
    }

    [Fact]
    public void RowsWrapToAnotherPageAndFixedOverlaysDoNotConsumeSpace()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = Box("A", 45, 30); s.RegisterTemplate(a);
        var ai = s.InsertTemplate(null, a.Reference);
        var bi = s.InsertTemplate(ai, a.Reference);
        var ci = s.InsertTemplate(bi, a.Reference);
        var fixedId = s.Snapshot.Parts[^1].Id;
        s.ReplacePartText(fixedId, "F"); s.SetPlacement(s.Snapshot.Revision, fixedId, new(0, 0, 20));
        s.SetSpatialFlow(true);
        var result = new PaginatedLayout(new Measurer()).Arrange(s.Snapshot, new(110, 50, 5));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Pages.Length);
        Assert.Equal(new PaperRect(56, 5, 45, 30), result.Pages[0].Roots.Single(r => r.PartId == bi).Bounds);
        Assert.Equal(new PaperRect(5, 5, 45, 30), result.Pages[1].Roots.Single(r => r.PartId == ci).Bounds);
        Assert.Contains(result.Pages[0].Roots, r => r.PartId == fixedId);
    }
}
