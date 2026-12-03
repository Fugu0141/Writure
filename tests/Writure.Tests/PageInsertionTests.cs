using System.Collections.Immutable;
using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageInsertionTests
{
    private static PageLayout Page(params Guid[] ids) => new(new(100, 100, 5),
        ids.Select(id => new DrawLine(id, "A", TextStyle.For(PartKind.Body), 5, 13)).ToImmutableArray());

    [Fact]
    public void InteriorContinuationHasNoGapAndFixedOverlayIsNotAnAnchor()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        var b = s.InsertAfter(a, PartKind.Body);
        var fixedId = s.InsertAfter(a, PartKind.Body);
        s.SetPlacement(s.Snapshot.Revision, fixedId, new(10, 10, 50, 1));
        var index = new PagePartIndex([Page(a), Page(a, fixedId), Page(a, b)]);
        Assert.Empty(PageInsertion.Gaps(s.Snapshot, index, 1));
        var gaps = PageInsertion.Gaps(s.Snapshot, index, 2);
        Assert.Equal(new Guid?[] { a, b }, gaps.Select(g => g.After));
        Assert.DoesNotContain(gaps, g => g.After == fixedId);
    }

    [Fact]
    public void BlankDocumentHasLogicalStartAndEnd()
    {
        var snapshot = ProjectSnapshot.Create("Book");
        var index = new PagePartIndex([Page()]);
        Assert.Equal(new Guid?[] { null, snapshot.Parts[0].Id }, PageInsertion.Gaps(snapshot, index, 0).Select(g => g.After));
    }

    [Fact]
    public void InsertWithTextAndTemplateFieldsIsAtomicAndKeepsFixedPlacement()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(a, "before");
        var b = s.InsertAfter(a, PartKind.Body);
        s.ReplacePartText(b, "after");
        var fixedId = s.InsertAfter(a, PartKind.Body);
        var placement = new FixedPlacement(10, 10, 50, 1);
        s.SetPlacement(s.Snapshot.Revision, fixedId, placement);
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20, 0xff000000, "", "title"),
             new(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 20, 0xff000000, "", "body")]);
        s.RegisterTemplate(t);
        var before = s.Snapshot;
        var inserted = s.InsertPaperPart(before, a, PartKind.Body, "", t.Reference,
            [new(t.Elements[0].Id, "Title"), new(t.Elements[1].Id, "Body")]);
        Assert.Equal(new[] { a, inserted, fixedId, b }, s.Snapshot.Parts.Select(p => p.Id));
        Assert.Equal(placement, s.Snapshot.Parts[2].Placement);
        Assert.Equal("Title", s.Snapshot.Parts[1].FieldValues!.Value[0].Text);
        Assert.Equal(before.Revision + 1, s.Snapshot.Revision);
        Assert.Throws<InvalidOperationException>(() => s.InsertPaperPart(before, a, PartKind.Body, "stale"));
        Assert.True(s.Undo());
        Assert.True(before.DocumentEquals(s.Snapshot));
        var heading = s.InsertPaperPart(s.Snapshot, null, PartKind.Heading, "# literal");
        Assert.Equal(heading, s.Snapshot.Parts[0].Id);
        Assert.Equal("# literal", s.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void InvalidAnchorEmptyTextAndInvalidFieldsDoNotMutate()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        s.SetPlacement(s.Snapshot.Revision, a, new(10, 10, 50));
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.InsertPaperPart(before, a, PartKind.Body, "text"));
        Assert.Throws<ArgumentException>(() => s.InsertPaperPart(before, null, PartKind.Body, ""));
        Assert.Same(before, s.Snapshot);
    }
}
