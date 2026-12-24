using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Writure.Infrastructure.Publishing;
using Xunit;

namespace Writure.Tests;

public sealed class PageInputRegionTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void FlowRegionUsesAvailableWidthAndPageLocalSourceRange()
    {
        var part = DocumentPart.Create(text: "ABCDEFGHIJ");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(snapshot, new(30, 34, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(3, result.Pages.Length);
        var first = PageInputRegion.Find(result.Pages[0], m, part.Id, null)!;
        Assert.Equal(new PaperRect(5, 5, 20, 22), first.Bounds);
        Assert.Equal(0, first.SourceStart);
        Assert.Equal(4, first.SourceEnd);
        var last = PageInputRegion.Find(result.Pages[2], m, part.Id, null)!;
        Assert.Equal(new PaperRect(5, 5, 20, 10), last.Bounds);
        Assert.Equal(8, last.SourceStart);
        Assert.Equal(10, last.SourceEnd);
        Assert.Null(PageInputRegion.Find(result.Pages[0], m, Guid.NewGuid(), null));
    }

    [Fact]
    public void FixedTemplateFieldKeepsItsOwnWidthAndPosition()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 80, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 10, 4, 40, 12, 0xff000000, "", "title"),
             new(Guid.NewGuid(), ElementKind.Text, 10, 20, 60, 12, 0xff000000, "", "body")]);
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[0].Id, "AB");
        s.ReplaceFieldText(id, t.Elements[1].Id, "CD");
        s.SetPlacement(s.Snapshot.Revision, id, new(10, 20, 80, 1));
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(s.Snapshot, new(120, 100, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Null(PageInputRegion.Find(result.Pages[0], m, id, t.Elements[0].Id));
        Assert.Equal(new PaperRect(25, 29, 40, 10),
            PageInputRegion.Find(result.Pages[1], m, id, t.Elements[0].Id)!.Bounds);
        Assert.Equal(new PaperRect(25, 45, 60, 10),
            PageInputRegion.Find(result.Pages[1], m, id, t.Elements[1].Id)!.Bounds);
        Assert.Null(PageInputRegion.Find(result.Pages[1], m, id, null));
    }

    [Fact]
    public void ImageTransformRoundTripsWithLetterboxing()
    {
        var transform = PageImageTransform.Create(400, 200, 100, 100, 2)!.Value;
        var rect = transform.ToView(new(5, 10, 20, 10));
        Assert.Equal(new PaperRect(120, 40, 80, 40), rect);
        Assert.Equal(new PaperPoint(5, 10), transform.ToPaper(rect.X, rect.Y));
        Assert.Null(PageImageTransform.Create(0, 200, 100, 100, 2));
    }

    [Fact]
    public void PreparedPublicationProvidesRealRegionAndFont()
    {
        var p = DocumentPart.Create(text: "Writure");
        using var publication = PreparedPublication.Create(ProjectSnapshot.Create("Book") with { Parts = [p] });
        var region = publication.InputRegion(0, p.Id, null);
        Assert.NotNull(region);
        Assert.Equal(PaperSize.A4.Width - 2 * PaperSize.A4.Margin, region.Bounds.Width, 5);
        Assert.Equal(0, region.SourceStart);
        Assert.Equal(7, region.SourceEnd);
        Assert.False(string.IsNullOrWhiteSpace(publication.InputFontFamily(region.Style)));
    }
}
