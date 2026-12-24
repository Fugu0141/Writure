using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class LinkedTextLayoutTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }
    private static readonly PaperSize Paper = new(110, 80, 5);
    private static readonly Guid Part = Guid.NewGuid();
    private static LinkedTextRegion Region(double x, double y, double width, double height, int page = 0) =>
        new(Guid.NewGuid(), page, x, y, width, height);
    private static LinkedTextResult Arrange(string text, params LinkedTextRegion[] regions) =>
        new LinkedTextLayout(new Measurer()).Arrange(Part, text, Paper, regions);

    [Fact]
    public void FullWidthThenNarrowerRegionReflowsOneLogicalSource()
    {
        var first = Region(0, 0, 100, 10);
        var second = Region(0, 20, 40, 34);
        var text = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var result = Arrange(text, first, second);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(3, result.Fragments.Length);
        var a = result.Fragments[0];
        var b = result.Fragments[1];
        var c = result.Fragments[2];
        Assert.Equal(first.Id, a.RegionId);
        Assert.Equal(second.Id, b.RegionId);
        Assert.Null(c.RegionId);
        Assert.Equal(1, c.PageIndex);
        Assert.Equal(new[] { "ABCDEFGHIJ" }, a.Lines.Select(l => l.Text));
        Assert.Equal(new[] { "KLMN", "OPQR", "STUV" }, b.Lines.Select(l => l.Text));
        Assert.Equal("WXYZ", Assert.Single(c.Lines).Text);
        Assert.Equal((0, 10), (a.SourceStart, a.SourceEnd));
        Assert.Equal((10, 22), (b.SourceStart, b.SourceEnd));
        Assert.Equal((22, 26), (c.SourceStart, c.SourceEnd));
        Assert.All(result.Fragments.SelectMany(f => f.Lines), line => Assert.Equal(Part, line.PartId));
        Assert.All(b.Lines, line => Assert.Equal(40, line.InputWidth));
        var shortened = Arrange("XYZ", first, second);
        Assert.True(shortened.IsSuccess, shortened.Diagnostic);
        Assert.Equal(2, shortened.Fragments.Length);
        Assert.Equal("XYZ", Assert.Single(shortened.Fragments[0].Lines).Text);
        Assert.Empty(shortened.Fragments[1].Lines);
        var expanded = Arrange("0123456789" + text, first, second);
        Assert.Equal("ABCD", expanded.Fragments[1].Lines[0].Text);
    }

    [Fact]
    public void DeclaredOrderIsNotSpatialOrderAndUsesPhysicalPages()
    {
        var right = Region(60, 20, 40, 10);
        var left = Region(0, 0, 30, 10);
        var future = Region(0, 0, 50, 10, 2);
        var result = Arrange("ABCDEFGHIJKLMNO", right, left, future);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(new[] { "ABCD", "EFG", "HIJKL", "MNO" },
            result.Fragments.SelectMany(f => f.Lines).Select(l => l.Text));
        Assert.Equal(new[] { 0, 0, 2, 3 }, result.Fragments.Select(f => f.PageIndex));
        Assert.Equal(new[] { 65d, 5d, 5d, 5d }, result.Fragments.SelectMany(f => f.Lines).Select(l => l.X));
    }

    [Fact]
    public void TabsCrLfGraphemesAndTrailingEmptyLinePreserveSourceSpans()
    {
        var text = "A\tB\r\nC\u0301D\n";
        var first = Region(0, 0, 10, 10);
        var second = Region(0, 12, 40, 10);
        var third = Region(0, 24, 40, 46);
        var result = Arrange(text, first, second, third);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal("A", Assert.Single(result.Fragments[0].Lines).Text);
        var tab = Assert.Single(result.Fragments[1].Lines);
        Assert.Equal("    ", tab.Text);
        Assert.Equal(new[] { 1, 1, 1, 1, 2 }, tab.Source!.CaretOffsets.ToArray());
        Assert.Equal(new[] { "B", "C\u0301D", "" }, result.Fragments[2].Lines.Select(l => l.Text));
        Assert.Equal(new[] { 2, 5, text.Length }, result.Fragments[2].Lines.Select(l => l.Source!.Start));
        Assert.Equal(text, string.Concat(result.Fragments.Select(f => text[f.SourceStart..f.SourceEnd])));
        Assert.Equal(2, result.Fragments[1].SourceEnd);
    }

    [Fact]
    public void SmallRegionSkipsUnfitGraphemeRatherThanDroppingIt()
    {
        var first = Region(0, 0, 5, 10);
        var second = Region(0, 20, 30, 10);
        var result = Arrange("A\u0301B", first, second);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Empty(result.Fragments[0].Lines);
        Assert.Equal(0, result.Fragments[0].SourceEnd);
        Assert.Equal("A\u0301B", Assert.Single(result.Fragments[1].Lines).Text);
    }

    [Fact]
    public void ExplicitRegionsRespectReservationsAndOverflowAvoidsThem()
    {
        var layout = new LinkedTextLayout(new Measurer());
        var first = Region(0, 0, 20, 10);
        var reserved = new Dictionary<int, PaperRect[]>
        {
            [0] = [new(55, 5, 50, 20)],
            [1] = [new(5, 5, 40, 20)]
        };
        var text = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var result = layout.Arrange(Part, text, Paper, [first], reserved);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var continuation = result.Fragments[1];
        Assert.Equal(1, continuation.PageIndex);
        Assert.Equal(51, continuation.Lines[0].X);
        Assert.Equal(54, continuation.Lines[0].InputWidth);
        Assert.Contains(continuation.Lines, line => line.X == 5 && line.InputWidth == 100);
        Assert.Equal(text, string.Concat(result.Fragments.SelectMany(f => f.Lines).Select(l => l.Text)));
        Assert.False(layout.Arrange(Part, text, Paper, [Region(50, 0, 30, 10)], reserved).IsSuccess);
    }

    [Fact]
    public void InvalidGeometryIdsOrderAndPageLimitFailWithoutPartialOutput()
    {
        var first = Region(0, 0, 40, 10);
        var second = Region(20, 0, 40, 10);
        foreach (var result in new[] {
            Arrange("AB", first, second),
            Arrange("AB", first, second with { Id = first.Id, X = 50 }),
            Arrange("AB", first with { PageIndex = 1 }, second),
            Arrange("AB", first with { Width = 101 }),
            Arrange("AB", first with { Height = double.NaN }),
            new LinkedTextLayout(new Measurer()).Arrange(Part, "ABCDE", Paper, [first], pageLimit: 1)
        })
        {
            Assert.False(result.IsSuccess);
            Assert.Empty(result.Fragments);
        }
    }

    [Fact]
    public void EmptySourceKeepsEditableRegionsWithoutPrintingPlaceholder()
    {
        var first = Region(0, 0, 30, 10);
        var result = Arrange("", first);
        Assert.True(result.IsSuccess);
        var fragment = Assert.Single(result.Fragments);
        Assert.Equal(first.Id, fragment.RegionId);
        Assert.Empty(fragment.Lines);
        Assert.Equal(0, fragment.SourceEnd);
    }
}
