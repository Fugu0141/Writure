using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class LayoutTests
{
    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(
            new System.Globalization.StringInfo(text).LengthInTextElements * 10, 0,
            new System.Globalization.StringInfo(text).LengthInTextElements * 10);
    }

    [Fact]
    public void WrapsWithoutLossAndUsesStableIdentity()
    {
        var part = DocumentPart.Create(PartKind.Body, "日本語ABC\r\n終");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var layout = new SinglePageLayout(new FixedMeasurer()).Arrange(snapshot, new(50, 100, 5));
        Assert.True(layout.IsSuccess);
        Assert.Equal(new[] { "日本語A", "BC", "終" }, layout.Page!.Lines.Select(l => l.Text));
        Assert.All(layout.Page.Lines, l => Assert.Equal(part.Id, l.PartId));
        Assert.Equal(new[] { 13d, 25d, 37d }, layout.Page.Lines.Select(l => l.Baseline));
        Assert.Equal(snapshot.Revision, layout.Revision);
    }

    [Fact]
    public void GraphemeIsNeverSplit()
    {
        var part = DocumentPart.Create(text: "a\u0301b");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var result = new SinglePageLayout(new FixedMeasurer()).Arrange(snapshot, new(20, 100, 5));
        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "a\u0301", "b" }, result.Page!.Lines.Select(l => l.Text));
    }

    [Fact]
    public void OverflowNeverReturnsPartialPage()
    {
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [DocumentPart.Create(text: "abcdef")] };
        var result = new SinglePageLayout(new FixedMeasurer()).Arrange(snapshot, new(20, 25, 5));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Page);
        Assert.NotNull(result.Diagnostic);
    }

    [Fact]
    public void EmptyPlaceholderIsNotPrintedAndA4DimensionsArePhysical()
    {
        var result = new SinglePageLayout(new FixedMeasurer()).Arrange(ProjectSnapshot.Create("Book"), PaperSize.A4);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Page!.Lines);
        Assert.Equal(595.27559, result.Page.Paper.Width, 4);
        Assert.Equal(841.88976, result.Page.Paper.Height, 4);
    }
}
