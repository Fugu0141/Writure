using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class TemplateLayoutTests
{
    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void TemplateCommandsRespectZOrderAndFlowHeight()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 80, 40,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 80, 40, 0xffeeeeee, "", null),
             new(Guid.NewGuid(), ElementKind.Text, 5, 5, 60, 20, 0xff123456, "ABC", "text")]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        s.InsertTemplate(null, t.Reference);
        s.ReplacePartText(s.Snapshot.Parts[1].Id, "Next");
        var result = new SinglePageLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(100, 100, 5));
        Assert.True(result.IsSuccess);
        var page = result.Page!;
        Assert.IsType<DrawRectangle>(page.Commands[0]);
        var text = Assert.IsType<DrawLine>(page.Commands[1]);
        Assert.Equal("ABC", text.Text);
        Assert.Equal(10, text.X);
        Assert.Equal(18, text.Baseline);
        Assert.Equal(0xff123456u, text.Style.Color);
        Assert.Equal(59, page.Lines[1].Baseline);
    }

    [Fact]
    public void PlaceholderDoesNotAffectPublicationGeometryOrText()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 80, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 20, 20, 0xff000000, "", "body",
                Sizing: TextSizing.WrapGrow, Placeholder: new string('X', 200), IsDefaultInput: true)]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t); s.InsertTemplate(null, t.Reference);
        s.ReplacePartText(s.Snapshot.Parts[1].Id, "Next");
        var snapshot = s.Snapshot;
        var withoutHint = snapshot with
        {
            TemplateDefinitions = [t with { Elements = [t.Elements[0] with { Placeholder = null }] }]
        };
        var layout = new SinglePageLayout(new FixedMeasurer());
        var actual = layout.Arrange(snapshot, new(100, 100, 5));
        var expected = layout.Arrange(withoutHint, new(100, 100, 5));
        Assert.True(actual.IsSuccess);
        Assert.True(expected.IsSuccess);
        Assert.Equal(expected.Page!.Lines.ToArray(), actual.Page!.Lines.ToArray());
        Assert.DoesNotContain(actual.Page.Lines, l => l.Text.Contains('X'));
    }

    [Fact]
    public void PublicationRetainsOldStyleUntilExplicitMigration()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 80, 30,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 80, 20, 0xff111111, "", "body")]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t);
        var a = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(a, t.Elements[0].Id, "ABC");
        var newer = t with { Version = 2, Elements = [t.Elements[0] with { Color = 0xff445566 }] };
        s.RegisterTemplateVersion(newer);
        var layout = new SinglePageLayout(new FixedMeasurer());
        var before = layout.Arrange(s.Snapshot, new(100, 100, 5));
        Assert.True(before.IsSuccess);
        Assert.Equal(0xff111111u, before.Page!.Lines.Single(l => l.Text == "ABC").Style.Color);
        s.ApplyLatestTemplate(t.Id, a);
        var after = layout.Arrange(s.Snapshot, new(100, 100, 5));
        Assert.True(after.IsSuccess);
        Assert.Equal(0xff445566u, after.Page!.Lines.Single(l => l.Text == "ABC").Style.Color);
        Assert.True(s.Undo());
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
    }

    [Fact]
    public void OverflowFailsWithoutPartialPage()
    {
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 80, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 10, 10, 0xff000000, "AB", null)]);
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(t); s.InsertTemplate(null, t.Reference);
        var result = new SinglePageLayout(new FixedMeasurer()).Arrange(s.Snapshot, new(100, 100, 5));
        Assert.False(result.IsSuccess);
        Assert.Null(result.Page);
    }
}
