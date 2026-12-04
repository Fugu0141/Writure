using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class WritingNavigationTests
{
    [Fact]
    public void EmptyGapDoesNotCreatePartAndTextInsertsExactlyOnce()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var initial = s.Snapshot;
        Assert.Null(s.InsertGapText(null, ""));
        Assert.Same(initial, s.Snapshot);
        var original = initial.Parts[0].Id;
        var start = s.InsertGapText(null, "日本語")!.Value;
        var middle = s.InsertGapText(start, "# literal")!.Value;
        var end = s.InsertGapText(original, "末尾")!.Value;
        Assert.Equal(new[] { start, middle, original, end }, s.Snapshot.Parts.Select(p => p.Id));
        Assert.Equal("# literal", s.Snapshot.Parts[1].Text);
        Assert.True(s.Undo());
        Assert.True(s.Undo());
        Assert.True(s.Undo());
        Assert.True(initial.DocumentEquals(s.Snapshot));
    }

    [Fact]
    public void FlowNavigationUsesLogicalFieldsAndGapsAndSkipsFixedOverlays()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var a = s.Snapshot.Parts[0].Id;
        var t = new TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 40,
            [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20, 0xff000000, "", "title"),
             new(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 20, 0xff000000, "", "body")]);
        s.RegisterTemplate(t);
        var b = s.InsertTemplate(a, t.Reference);
        var fixedId = s.InsertAfter(b, PartKind.Body);
        s.SetPlacement(s.Snapshot.Revision, fixedId, new(10, 10, 100));
        var order = WritingNavigation.Flow(s.Snapshot);
        Assert.Equal(new WritingTarget[] { new(null, IsGap: true), new(a), new(a, IsGap: true),
            new(b, t.Elements[0].Id), new(b, t.Elements[1].Id), new(b, IsGap: true) }, order.ToArray());
        Assert.Equal(order[4], WritingNavigation.AdjacentField(s.Snapshot, order[3], false));
        Assert.Equal(order[3], WritingNavigation.AdjacentField(s.Snapshot, order[4], true));
        Assert.Null(WritingNavigation.AdjacentField(s.Snapshot, order[3], true));
        Assert.Null(WritingNavigation.AdjacentField(s.Snapshot, order[4], false));
        Assert.Null(WritingNavigation.AdjacentField(s.Snapshot, order[2], false));
        Assert.Null(WritingNavigation.AdjacentField(s.Snapshot, new(Guid.NewGuid()), false));
        Assert.Equal(order[4], WritingNavigation.Adjacent(s.Snapshot, order[3], false));
        Assert.Equal(order[2], WritingNavigation.Adjacent(s.Snapshot, order[3], true));
        Assert.Null(WritingNavigation.Adjacent(s.Snapshot, order[^1], false));
        Assert.Null(WritingNavigation.Adjacent(s.Snapshot, new(fixedId), false));
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.InsertGapText(fixedId, "no"));
        Assert.Same(before, s.Snapshot);
    }
}
