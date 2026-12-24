using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PagePlacementTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void SurfaceCoordinatesRoundTripAcrossPages()
    {
        var paper = PaperSize.A4;
        var height = FreePlacement.PageHeight(paper);
        var p = FreePlacement.FromSurface(paper, 10, height * 2 + 25, 180);
        Assert.Equal(2, p.PageIndex);
        Assert.Equal(25, p.Y, 8);
        Assert.Equal(height * 2 + 25, FreePlacement.SurfaceY(paper, p), 8);
        Assert.Equal(0, FreePlacement.FromSurface(paper, 0, -20, 180).PageIndex);
        Assert.Equal(1, FreePlacement.FromSurface(paper, 0, height, 180).PageIndex);
    }

    [Fact]
    public void AbsolutePageOverlayDoesNotConsumeFlowAndSurvivesReflow()
    {
        var flow = DocumentPart.Create(text: "ABCDEF");
        var overlay = DocumentPart.Create(text: "F") with { Placement = new(10, 2, 10, 2) };
        var s = new DocumentSession(ProjectSnapshot.Create("Book") with { Parts = [flow, overlay] });
        var layout = new PaginatedLayout(new Measurer());
        var paper = new PaperSize(40, 30, 5);
        var before = layout.Arrange(s.Snapshot, paper);
        Assert.True(before.IsSuccess, before.Diagnostic);
        Assert.Equal(3, before.Pages.Length);
        Assert.Equal("F", Assert.Single(before.Pages[2].Lines).Text);
        Assert.Equal(15, before.Pages[2].Lines[0].Baseline);
        s.ReplacePartText(flow.Id, "A");
        var after = layout.Arrange(s.Snapshot, paper);
        Assert.True(after.IsSuccess, after.Diagnostic);
        Assert.Empty(after.Pages[1].Lines);
        Assert.Equal(overlay.Id, Assert.Single(after.Pages[2].Lines).PartId);
        s.SetPlacement(s.Snapshot.Revision, overlay.Id, overlay.Placement! with { PageIndex = 0 });
        Assert.Single(layout.Arrange(s.Snapshot, paper).Pages);
        Assert.True(s.Undo());
        Assert.Equal(2, s.Snapshot.Parts[1].Placement!.PageIndex);
    }

    [Fact]
    public void PageLimitAndInvalidPageNeverProducePartialLayout()
    {
        var p = DocumentPart.Create(text: "F") with { Placement = new(0, 0, 10, 2) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        Assert.Empty(new PaginatedLayout(new Measurer()).Arrange(snapshot, PaperSize.A4, 2).Pages);
        var s = new DocumentSession(snapshot);
        Assert.Throws<InvalidDataException>(() => s.SetPlacement(0, p.Id, new(0, 0, 10, -1)));
        Assert.Same(snapshot, s.Snapshot);
    }
}
