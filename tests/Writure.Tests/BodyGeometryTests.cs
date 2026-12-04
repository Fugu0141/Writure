using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class BodyGeometryTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void SplitBodyAndPlaceNarrowContinuationBesideFigure()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "ABCDEF" + "GHIJ");
        var original = s.Snapshot;
        var tail = s.SplitBody(original, id, 6, new(40, 20));
        Assert.Equal("ABCDEFGHIJ", string.Concat(s.Snapshot.Parts.Select(p => p.Text)));
        Assert.Equal(id, s.Snapshot.Parts[0].Id);
        var figure = new TemplateDefinition(Guid.NewGuid(), 1, "Figure", 40, 30,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 40, 30, 0xff123456, "", null)]);
        s.RegisterTemplate(figure);
        var fig = s.InsertTemplate(tail, figure.Reference);
        s.SetSpatialFlow(true);
        var p = new PaginatedLayout(new Measurer()).Arrange(s.Snapshot, new(100, 120, 5)).Pages[0];
        Assert.Equal(new PaperRect(5, 5, 90, 10), p.Roots.Single(r => r.PartId == id).Bounds);
        var a = p.Roots.Single(r => r.PartId == tail).Bounds;
        var b = p.Roots.Single(r => r.PartId == fig).Bounds;
        Assert.Equal(40, a.Width);
        Assert.Equal(a.Y, b.Y);
        Assert.Equal(51, b.X);
        Assert.Equal("GHIJ", p.Lines.Single(l => l.PartId == tail).Text);
    }

    [Fact]
    public void SplitInheritsWidthAndHeightUnlessExplicitlyOverridden()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "ABCDEFGHIJ");
        s.SetInstanceSize(s.Snapshot, id, new(75, 24));
        var original = s.Snapshot;

        var suffix = s.SplitBody(original, id, 5);

        Assert.Equal(new InstanceSize(75, 24), s.Snapshot.Parts.Single(p => p.Id == id).Size);
        Assert.Equal(new InstanceSize(75, 24), s.Snapshot.Parts.Single(p => p.Id == suffix).Size);
        Assert.Equal("ABCDEFGHIJ", string.Concat(s.Snapshot.Parts.Select(p => p.Text)));
        Assert.True(s.Undo());
        Assert.True(original.DocumentEquals(s.Snapshot));
    }

    [Fact]
    public void SplitRejectsInvalidBoundariesAndUndoRestoresExactly()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "A\r\nB😀C");
        var original = s.Snapshot;
        Assert.Throws<ArgumentException>(() => s.SplitBody(original, id, 2));
        Assert.Throws<ArgumentException>(() => s.SplitBody(original, id, 5));
        s.SplitBody(original, id, 3, new(35, 15));
        Assert.Equal(original.Parts[0].Text, string.Concat(s.Snapshot.Parts.Select(p => p.Text)));
        Assert.True(s.Undo());
        Assert.True(original.DocumentEquals(s.Snapshot));
        Assert.Throws<InvalidOperationException>(() => s.SplitBody(original, id, 3));
    }

    [Fact]
    public void NarrowBodyReflowsAndKeepsSourceAcrossPages()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "ABCDEFGHIJKL");
        s.SetInstanceSize(s.Snapshot, id, new(20, 10));
        s.SetSpatialFlow(true);
        var r = new PaginatedLayout(new Measurer()).Arrange(s.Snapshot, new(100, 40, 5));
        Assert.True(r.IsSuccess);
        Assert.True(r.Pages.Length > 1);
        var lines = r.Pages.SelectMany(p => p.Lines).ToArray();
        Assert.Equal("ABCDEFGHIJKL", string.Concat(lines.Select(l => l.Text)));
        Assert.All(lines, l => Assert.Equal(20, l.InputWidth));
        Assert.Equal(new[] { 0, 2, 4, 6, 8, 10 }, lines.Select(l => l.Source!.Start));
    }
}
