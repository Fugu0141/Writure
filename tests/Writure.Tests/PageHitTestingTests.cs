using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Editing;
using Writure.Core.Templates;
using Writure.Infrastructure.Publishing;
using Xunit;

namespace Writure.Tests;

public sealed class PageHitTestingTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void UniformMappingAccountsForLetterboxingAndRasterScale()
    {
        var p = PageHitTesting.FromUniformImage(100, 50, 200, 100, 100, 100, 2);
        Assert.Equal(new PaperPoint(25, 25), p);
        Assert.Null(PageHitTesting.FromUniformImage(49, 50, 200, 100, 100, 100, 2));
        Assert.Null(PageHitTesting.FromUniformImage(double.NaN, 50, 200, 100, 100, 100, 2));
    }

    [Fact]
    public void CaretMappingSurvivesWrappedTabAndCrLf()
    {
        var part = DocumentPart.Create(text: "A\tB\r\nCD");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var measure = new Measurer();
        var result = new PaginatedLayout(measure).Arrange(snapshot, new(30, 22, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(new[] { 0, 1, 1 }, result.Pages[0].Lines[0].Source!.CaretOffsets.ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, result.Pages[2].Lines[0].Source!.CaretOffsets.ToArray());
        var target = PageHitTesting.Find(result.Pages[2], measure, new(15, 13));
        Assert.NotNull(target); Assert.Equal(2, target.Start); Assert.Equal(part.Id, target.PartId);
        Assert.Equal(7, PageHitTesting.Find(result.Pages[3], measure, new(25, 13))!.Start);
        Assert.Null(PageHitTesting.Find(result.Pages[3], measure, new(2, 13)));
    }

    [Fact]
    public void GraphemeCaretDoesNotSplitSurrogatePairOrCombiningSequence()
    {
        var part = DocumentPart.Create(text: "a\u0301\U0001F642b");
        var measure = new Measurer();
        var result = new PaginatedLayout(measure).Arrange(ProjectSnapshot.Create("Book") with { Parts = [part] },
            new(100, 50, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var target = PageHitTesting.Find(result.Pages[0], measure, new(35, 13));
        Assert.NotNull(target); Assert.Contains(target.Start, new[] { 0, 2, 4, 5 });
        Assert.Equal(2, target.Start);
    }

    [Fact]
    public void TopmostTextWinsAndFixedLabelDoesNotSelectCoveredInput()
    {
        var id = Guid.NewGuid(); var other = Guid.NewGuid(); var style = TextStyle.For(PartKind.Body);
        var editable = new DrawLine(id, "abc", style, 5, 13, new(null, 0, [0, 1, 2, 3]));
        var label = new DrawLine(other, "abc", style, 5, 13);
        var page = new PageLayout(new(100, 100, 5), [editable, label]);
        Assert.Null(PageHitTesting.Find(page, new Measurer(), new(15, 13)));
        var field = Guid.NewGuid();
        page = page with { Lines = [editable, label with { Source = new(field, 8, [8, 9, 10, 11]) }] };
        var target = PageHitTesting.Find(page, new Measurer(), new(15, 13));
        Assert.NotNull(target); Assert.Equal(other, target.PartId); Assert.Equal(field, target.FieldId);
        Assert.Equal(9, target.Start);
    }

    [Fact]
    public void PreparedPublicationUsesItsOwnMeasuredLineForClick()
    {
        var p = DocumentPart.Create(text: "Hello Writure");
        using var publication = PreparedPublication.Create(ProjectSnapshot.Create("Book") with { Parts = [p] });
        var line = Assert.Single(publication.Page.Lines);
        var target = publication.HitTestText(0, new(line.X, line.Baseline));
        Assert.NotNull(target); Assert.Equal(p.Id, target.PartId); Assert.Equal(0, target.Start);
    }
}
