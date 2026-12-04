using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageRangeEditingTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void SecondPageCanGrowShrinkAndRestoreWithoutReplacingOtherPages()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "ABCDEFGHIJ");
        var before = session.Snapshot;
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(before, new(30, 34, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var region = PageInputRegion.Find(result.Pages[1], m, id, null)!;
        var draft = new PageEditDraft(before, new(id, null, 5, "EF"), region);
        Assert.True(draft.IsPageRange);
        Assert.Equal("EFGH", draft.OriginalEditableText);
        Assert.Equal(1, draft.InitialCaret);
        draft.Apply(session, "123456");
        Assert.Equal("ABCD123456IJ", session.Snapshot.Parts[0].Text);
        Assert.Equal(10, draft.CurrentEnd);
        draft.Apply(session, "");
        Assert.Equal("ABCDIJ", session.Snapshot.Parts[0].Text);
        Assert.Equal(4, draft.CurrentEnd);
        draft.RestoreOriginal(session);
        Assert.True(before.DocumentEquals(session.Snapshot));
        Assert.Equal(id, Assert.Single(session.Snapshot.Parts).Id);
        Assert.True(session.Undo());
        Assert.Equal("ABCDIJ", session.Snapshot.Parts[0].Text);
        Assert.Throws<InvalidOperationException>(() => draft.Apply(session, "stale"));
    }

    [Fact]
    public void CrLfBetweenPagesRemainsOutsideEditedRange()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "AB\r\nCD\r\nEF");
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(session.Snapshot, new(30, 22, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var region = PageInputRegion.Find(result.Pages[1], m, id, null)!;
        var draft = new PageEditDraft(session.Snapshot, new(id, null, 4, "CD"), region);
        Assert.True(draft.IsPageRange);
        draft.Apply(session, "日本");
        Assert.Equal("AB\r\n日本\r\nEF", session.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void ExpandedTabAtBoundaryUsesWholeInputFallback()
    {
        var p = DocumentPart.Create(text: "A\tB\r\nCD");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(snapshot, new(30, 22, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var region = PageInputRegion.Find(result.Pages[2], m, p.Id, null)!;
        var draft = new PageEditDraft(snapshot, new(p.Id, null, 1, " B"), region);
        Assert.False(draft.IsPageRange);
        Assert.Equal(p.Text, draft.OriginalEditableText);
        Assert.Equal(1, draft.InitialCaret);
    }

    [Fact]
    public void FragmentOfTemplateFieldPreservesOtherFieldsAndRejectsOutsideChange()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 20, 30,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 20, 10, 0xff000000, "", "title"),
             new(Guid.NewGuid(), ElementKind.Text, 0, 12, 20, 18, 0xff000000, "", "body", Sizing: TextSizing.WrapGrow)]);
        s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[0].Id, "H");
        s.ReplaceFieldText(id, t.Elements[1].Id, "ABCD\r\nEFGH");
        var m = new Measurer();
        var result = new PaginatedLayout(m).Arrange(s.Snapshot, new(40, 46, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var region = PageInputRegion.Find(result.Pages[^1], m, id, t.Elements[1].Id)!;
        var draft = new PageEditDraft(s.Snapshot, new(id, t.Elements[1].Id, region.SourceStart, ""), region);
        Assert.True(draft.IsPageRange);
        var original = draft.OriginalText;
        draft.Apply(s, "X");
        var part = s.Snapshot.Parts[0];
        Assert.Equal(t.Reference, part.Template);
        Assert.Equal("H", part.FieldValues!.Value[0].Text);
        Assert.Equal(original[..region.SourceStart] + "X" + original[region.SourceEnd..], part.FieldValues!.Value[1].Text);
        s.ReplaceFieldText(id, t.Elements[0].Id, "Y");
        var changed = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => draft.RestoreOriginal(s));
        Assert.Same(changed, s.Snapshot);
    }

    [Fact]
    public void UnsafeGraphemeOrCrLfBoundaryFallsBackRatherThanSplitting()
    {
        var p = DocumentPart.Create(text: "A\r\n\U0001F642B");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [p] };
        var style = TextStyle.For(PartKind.Body);
        Assert.False(new PageEditDraft(snapshot, new(p.Id, null, 3, ""),
            new(new(0, 0, 10, 10), style, 2, 5)).IsPageRange);
        Assert.False(new PageEditDraft(snapshot, new(p.Id, null, 3, ""),
            new(new(0, 0, 10, 10), style, 3, 4)).IsPageRange);
    }
}
