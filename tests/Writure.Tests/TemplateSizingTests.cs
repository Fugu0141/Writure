using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Writure.Core.Editing;
using Xunit;

namespace Writure.Tests;

public sealed class TemplateSizingTests
{
    private sealed class ScaledMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(style.Size * .8, style.Size * .2, 0);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * style.Size, 0, text.Length * style.Size);
    }
    private static TemplateElement Text(TextSizing mode, string value, double? max = null) =>
        new(Guid.NewGuid(), ElementKind.Text, 0, 0, 30, 12, 0xff000000, value, "body", 12, false,
            Sizing: mode, MaximumWidth: max);
    private static TemplateDefinition Definition(params TemplateElement[] elements) =>
        new(Guid.NewGuid(), 1, "Note", 40, 20, [..elements]);
    private static MeasuredTemplate Resolve(TemplateDefinition d, double w = 100, double h = 100) =>
        new TemplateSizing(new ScaledMeasurer()).Resolve(d, e => e.Text, w, h);

    [Fact]
    public void ManualRejectsOverflowAndShrinkKeepsOriginalGeometry()
    {
        Assert.Throws<InvalidDataException>(() => Resolve(Definition(Text(TextSizing.Manual, "ABCD"))));
        var definition = Definition(Text(TextSizing.ShrinkToFit, "ABCD"));
        var item = Resolve(definition).Elements[0];
        Assert.Equal(7.5, item.Style.Size);
        Assert.Equal(30, item.Width);
        Assert.Equal(12, item.Height);
        Assert.Equal("ABCD", item.Lines[0].Text);
        Assert.Equal(12, definition.Elements[0].FontSize);
    }

    [Fact]
    public void GrowExpandsRootBackgroundAndNextFlowPart()
    {
        var bg = new TemplateElement(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 40, 20, 0xffaaaaaa, "", null);
        var d = Definition(bg, Text(TextSizing.WrapGrow, "ABCDEF"));
        var result = Resolve(d);
        Assert.Equal(36, result.Height, 5);
        Assert.Equal(36, result.Elements[0].Height, 5);
        Assert.Equal(new[] { "AB", "CD", "EF" }, result.Elements[1].Lines.Select(l => l.Text));
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(d); s.InsertTemplate(null, d.Reference);
        s.ReplacePartText(s.Snapshot.Parts[^1].Id, "N");
        var page = new SinglePageLayout(new ScaledMeasurer()).Arrange(s.Snapshot, new(100, 100, 5)).Page!;
        Assert.Equal(36, Assert.IsType<DrawRectangle>(page.Commands[0]).Height, 5);
        Assert.Equal(56.6, page.Lines[^1].Baseline, 5);
    }

    [Fact]
    public void FreeWidthHonorsConfiguredAndPaperLimits()
    {
        var d = Definition(Text(TextSizing.FreeWidth, "ABCDE", 55));
        var result = Resolve(d, 50);
        Assert.Equal(50, result.Width);
        Assert.Equal(24, result.Height, 5);
        Assert.Equal(new[] { "ABCD", "E" }, result.Elements[0].Lines.Select(l => l.Text));
    }

    [Fact]
    public void GrowthRejectsNewCollisionAndPaperOverflow()
    {
        var d = Definition(Text(TextSizing.WrapGrow, "ABCDEF"),
            new TemplateElement(Guid.NewGuid(), ElementKind.Rectangle, 0, 15, 30, 5, 0xffaaaaaa, "", null));
        Assert.Throws<InvalidDataException>(() => Resolve(d));
        Assert.Throws<InvalidDataException>(() => Resolve(Definition(Text(TextSizing.WrapGrow, "ABCDEF")), h: 30));
    }
}
