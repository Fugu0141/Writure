using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class InstanceGeometryTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void ResizeOnlySelectedInstanceAndKeepTextAndDefinition()
    {
        var field = new TemplateElement(Guid.NewGuid(), ElementKind.Text, 5, 5, 90, 20,
            0xff000000, "ABCD", "body", Sizing: TextSizing.WrapGrow);
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 30, [field]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var a = s.InsertTemplate(null, t.Reference);
        var b = s.InsertTemplate(a, t.Reference);
        var original = s.Snapshot;
        var proposal = DocumentSession.ProposeInstanceSize(original, a, new(40, 30));
        Assert.Same(original, s.Snapshot);
        s.SetInstanceSize(original, a, new(40, 30));
        Assert.Equal("ABCD", s.Snapshot.Parts.Single(p => p.Id == a).FieldValues!.Value[0].Text);
        Assert.Null(s.Snapshot.Parts.Single(p => p.Id == b).Size);
        Assert.Equal(t, s.Snapshot.GetTemplate(t.Reference));
        var result = new PaginatedLayout(new Measurer()).Arrange(proposal, new(150, 150, 5));
        Assert.True(result.IsSuccess);
        Assert.Equal(40, result.Pages[0].Roots.Single(r => r.PartId == a).Bounds.Width);
        Assert.Equal(new[] { "ABC", "D" }, result.Pages[0].Lines.Where(l => l.PartId == a).Select(l => l.Text));
        Assert.Throws<InvalidOperationException>(() => s.SetInstanceSize(original, a, new(50, 30)));
        Assert.True(s.Undo()); Assert.True(original.DocumentEquals(s.Snapshot));
    }

    [Fact]
    public void ImageFitPreservesAspectRatioAndComplexShrinkRejects()
    {
        var image = new TemplateElement(Guid.NewGuid(), ElementKind.Image, 0, 0, 100, 50,
            0xffffffff, "", null, ImageId: new string('a', 64));
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Picture", 100, 50, [image]);
        var resized = InstanceGeometry.Resolve(t, new(40, 40));
        Assert.Equal(40, resized.Elements[0].Width);
        Assert.Equal(20, resized.Elements[0].Height);
        var complex = t with { Elements = [image, new(Guid.NewGuid(), ElementKind.Rectangle, 80, 0, 20, 10, 0xff000000, "", null)] };
        Assert.Throws<InvalidDataException>(() => InstanceGeometry.Resolve(complex, new(40, 40)));
    }
}
