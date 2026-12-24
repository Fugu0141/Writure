using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class TemplatePaginationTests
{
    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    private static TemplateDefinition Definition() => new(Guid.NewGuid(), 1, "Note", 40, 20,
        [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 40, 20, 0xffeeeeee, "", null),
         new(Guid.NewGuid(), ElementKind.Text, 0, 0, 20, 20, 0xff000000, "", "body", Sizing: TextSizing.WrapGrow)]);

    [Fact]
    public void LongTemplateContinuesFromRemainingSpaceWithBackgroundAndIdentity()
    {
        var t = Definition();
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var prior = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(prior, "AB");
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(prior, t.Reference);
        s.ReplaceFieldText(id, t.Elements[1].Id, "CDEFGHIJKLMN");
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(50, 45, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.True(result.Pages.Length >= 3);
        Assert.Equal("CD", result.Pages[0].Lines.Last().Text);
        var all = result.Pages.SelectMany(p => p.Lines).Where(l => l.PartId == id).ToArray();
        Assert.Equal("CDEFGHIJKLMN", string.Concat(all.Select(l => l.Text)));
        foreach (var page in result.Pages)
        {
            var bg = Assert.Single(page.Commands.OfType<DrawRectangle>());
            Assert.Equal(id, bg.PartId);
            Assert.True(bg.Y >= 5 && bg.Y + bg.Height <= 40.00001);
            Assert.All(page.Lines.Where(l => l.PartId == id), l =>
            {
                Assert.True(l.Baseline - 8 >= bg.Y - 0.00001);
                Assert.True(l.Baseline + 2 <= bg.Y + bg.Height + 0.00001);
            });
            Assert.True(page.Commands.IndexOf(bg) < page.Commands.IndexOf(page.Lines.Last()));
        }
        Assert.Equal(2, s.Snapshot.Parts.Length);
    }

    [Fact]
    public void MultipleFieldsAndAtomicImageKeepContentAndDrawingOrder()
    {
        var t = Definition();
        var extra = new TemplateElement(Guid.NewGuid(), ElementKind.Text, 20, 0, 20, 20, 0xff000000,
            "", "side", Sizing: TextSizing.WrapGrow);
        var image = new TemplateElement(Guid.NewGuid(), ElementKind.Image, 20, 20, 20, 10, 0xff000000,
            "", null, ImageId: new string('a', 64));
        t = t with { Height = 30, Elements = [
            t.Elements[0] with { Height = 30 }, t.Elements[1], extra, image] };
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[1].Id, "ABCDEFGHIJKL");
        s.ReplaceFieldText(id, extra.Id, "XY");
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(50, 45, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal("ABCDEFGHIJKL", string.Concat(result.Pages.SelectMany(p => p.Lines)
            .Where(l => l.PartId == id && l.X == 5).Select(l => l.Text)));
        Assert.Equal("XY", Assert.Single(result.Pages.SelectMany(p => p.Lines)
            .Where(l => l.PartId == id && l.X == 25)).Text);
        var draw = Assert.Single(result.Pages.SelectMany(p => p.Commands).OfType<DrawImage>());
        Assert.Equal(image.ImageId, draw.ImageId);
        Assert.Equal(10, draw.Height);
        Assert.True(draw.Y >= 5 && draw.Y + draw.Height <= 40);
    }

    [Fact]
    public void AtomicObstacleOrPageLimitFailsWithoutPartialPages()
    {
        var t = Definition();
        var obstacle = new TemplateElement(Guid.NewGuid(), ElementKind.Rectangle, 20, 0, 20, 40, 0xff000000, "", null);
        t = t with { Height = 40, Elements = [t.Elements[0] with { Height = 40 }, t.Elements[1], obstacle] };
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[1].Id, "ABCDEFGHIJKL");
        var result = new PaginatedLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(50, 45, 5));
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Pages);
        Assert.Contains("分割できません", result.Diagnostic);

        var normal = Definition();
        var s2 = new DocumentSession(ProjectSnapshot.Create("Book"));
        s2.RegisterTemplate(normal);
        var p = s2.InsertTemplate(null, normal.Reference);
        s2.ReplaceFieldText(p, normal.Elements[1].Id, "ABCDEFGHIJKL");
        Assert.Empty(new PaginatedLayout(new FixedMeasurer()).Arrange(s2.Snapshot, new(50, 45, 5), 1).Pages);
    }
}
