using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PaginationTests
{
    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void LongPartContinuesFromRemainingSpaceWithoutLoss()
    {
        var a = DocumentPart.Create(text: "AB");
        var b = DocumentPart.Create(text: "CDEFGHIJKL");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, b] };
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(snapshot, new(30, 45, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(3, result.Pages.Length);
        Assert.Equal(new[] { "AB", "CD" }, result.Pages[0].Lines.Select(l => l.Text));
        Assert.Equal(new[] { "EF", "GH", "IJ" }, result.Pages[1].Lines.Select(l => l.Text));
        Assert.Equal("KL", result.Pages[2].Lines.Single().Text);
        Assert.Equal(b.Text, string.Concat(result.Pages.SelectMany(p => p.Lines).Where(l => l.PartId == b.Id).Select(l => l.Text)));
        Assert.Equal(13, result.Pages[1].Lines[0].Baseline);
        Assert.Equal(2, snapshot.Parts.Length);
    }

    [Fact]
    public void IndivisibleTemplateMovesToNextPageAndFixedPartStaysOnFirst()
    {
        var definition = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 40, 30,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 40, 30, 0xffeeeeee, "", null)]);
        var a = DocumentPart.Create(text: "AB");
        var b = new DocumentPart(Guid.NewGuid(), PartKind.Body, "", null, definition.Reference, definition.DefaultFields());
        var fixedPart = DocumentPart.Create(text: "F") with { Placement = new(0, 0, 20) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a,b,fixedPart], TemplateDefinitions = [definition] };
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(snapshot, new(60, 50, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(2, result.Pages.Length);
        Assert.Equal(new[] { a.Id, fixedPart.Id }, result.Pages[0].Lines.Select(l => l.PartId));
        var rect = Assert.IsType<DrawRectangle>(Assert.Single(result.Pages[1].Commands));
        Assert.Equal(b.Id, rect.PartId);
        Assert.Equal(5, rect.Y);
    }

    [Fact]
    public void LimitOrImpossibleLineReturnsNoPartialDocument()
    {
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [DocumentPart.Create(text: "ABCDE")] };
        var layout = new PaginatedLayout(new FixedMeasurer());
        Assert.Empty(layout.Arrange(snapshot, new(20, 25, 5), 2).Pages);
        Assert.Empty(layout.Arrange(snapshot, new(20, 15, 5)).Pages);
    }

    [Fact]
    public void FixedOverflowCannotCreateAdditionalPages()
    {
        var fixedPart = DocumentPart.Create(text: "ABC") with { Placement = new(0, 0, 10) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [fixedPart] };
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(snapshot, new(20, 25, 5));
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Pages);
    }

    [Fact]
    public void EmptyDocumentStillHasOnePage()
    {
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(ProjectSnapshot.Create("Book"), PaperSize.A4);
        Assert.True(result.IsSuccess);
        Assert.Empty(Assert.Single(result.Pages).Lines);
    }
}
