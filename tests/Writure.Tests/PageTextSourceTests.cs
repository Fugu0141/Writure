using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageTextSourceTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void WrappedTabsAndCrLfRetainOriginalUtf16Offsets()
    {
        var p = DocumentPart.Create(text: "A\tB\r\nCD");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        var result = new PaginatedLayout(new Measurer()).Arrange(snapshot, new(30, 22, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var lines = result.Pages.SelectMany(page => page.Lines).ToArray();
        Assert.Equal(new[] { "A ", "  ", " B", "CD" }, lines.Select(l => l.Text));
        Assert.Equal(new[] { 0, 1, 1, 5 }, lines.Select(l => l.Source!.Start));
        var index = new PagePartIndex(result.Pages);
        Assert.Equal(5, Assert.Single(index.TextTargets(3)).Start);
        Assert.Equal(p.Id, Assert.Single(index.TextTargets(3)).PartId);
    }

    [Fact]
    public void SplitTemplatePreservesFieldSourceAndNeverOffersFixedLabel()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 20, 30,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 20, 10, 0xff000000, "H", null),
             new(Guid.NewGuid(), ElementKind.Text, 0, 12, 20, 18, 0xff000000, "", "body", Sizing: TextSizing.WrapGrow)]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[1].Id, "ABCD\r\nEFGH");
        var result = new PaginatedLayout(new Measurer()).Arrange(s.Snapshot, new(40, 46, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.True(result.Pages.Length > 1);
        var index = new PagePartIndex(result.Pages);
        var targets = Enumerable.Range(0, index.PageCount).SelectMany(p => index.TextTargets(p)).ToArray();
        Assert.Equal(new[] { 0, 2, 6, 8 }, targets.Select(t => t.Start));
        Assert.All(targets, target => { Assert.Equal(id, target.PartId); Assert.Equal(t.Elements[1].Id, target.FieldId); });
        Assert.Null(result.Pages[0].Lines.First(l => l.Text == "H").Source);
    }
}
