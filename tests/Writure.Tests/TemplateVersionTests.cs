using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class TemplateVersionTests
{
    private static TemplateDefinition Definition() => new(Guid.NewGuid(), 1, "Note", 100, 60,
        [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 30, 0xff000000, "", "body")]);

    [Fact]
    public void RegistrationPreservesOldInstancesAndNewInputUsesLatest()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.ReplaceFieldText(id, t.Elements[0].Id, "old text");
        s.SetInputRule(new("!point", t.Id));
        var newer = t with { Version = 2, Name = "Point" };
        s.RegisterTemplateVersion(newer);
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
        Assert.Equal("old text", s.Snapshot.Parts[0].FieldValues!.Value[0].Text);
        var body = s.Snapshot.Parts[1].Id;
        s.ReplacePartText(body, "@Note", true);
        Assert.Equal("@Note ", s.ReplacePartText(body, "@Note ", true).Text);
        s.ReplacePartText(body, "@Point", true);
        Assert.Equal(newer.Reference, s.ReplacePartText(body, "@Point ", true).Template);
        var next = s.InsertAfter(body, PartKind.Body);
        s.ReplacePartText(next, "!point", true);
        Assert.Equal(newer.Reference, s.ReplacePartText(next, "!point ", true).Template);
    }

    [Fact]
    public void IndividualAndBatchMigrationKeepValuesByIdAndUndoAtomically()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        var a = s.InsertTemplate(null, t.Reference);
        var b = s.InsertTemplate(a, t.Reference);
        s.ReplaceFieldText(a, t.Elements[0].Id, "A");
        s.ReplaceFieldText(b, t.Elements[0].Id, "B");
        var extra = new TemplateElement(Guid.NewGuid(), ElementKind.Text, 0, 30, 100, 30, 0xff000000, "new", "title");
        var newer = t with { Version = 2, Elements = [extra, t.Elements[0] with { FieldName = "renamed" }] };
        s.RegisterTemplateVersion(newer);
        s.ApplyLatestTemplate(t.Id, a);
        Assert.Equal(newer.Reference, s.Snapshot.Parts[0].Template);
        Assert.Equal(t.Reference, s.Snapshot.Parts[1].Template);
        Assert.Equal("A", newer.ResolveText(newer.Elements[1], s.Snapshot.Parts[0]));
        Assert.Equal("new", newer.ResolveText(extra, s.Snapshot.Parts[0]));
        s.ApplyLatestTemplate(t.Id, null);
        Assert.Equal("B", newer.ResolveText(newer.Elements[1], s.Snapshot.Parts[1]));
        Assert.True(s.Undo());
        Assert.Equal(t.Reference, s.Snapshot.Parts[1].Template);
        Assert.Equal(newer.Reference, s.Snapshot.Parts[0].Template);
        Assert.True(s.Redo());
        Assert.Equal(newer.Reference, s.Snapshot.Parts[1].Template);
    }

    [Fact]
    public void BatchRejectsLostTextWithoutPartialMutation()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        var a = s.InsertTemplate(null, t.Reference);
        var b = s.InsertTemplate(a, t.Reference);
        s.ReplaceFieldText(b, t.Elements[0].Id, "keep me");
        var newer = t with { Version = 2, Elements = [t.Elements[0] with { FieldName = null }] };
        s.RegisterTemplateVersion(newer);
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.ApplyLatestTemplate(t.Id, null));
        Assert.Same(before, s.Snapshot);
        s.ApplyLatestTemplate(t.Id, a);
        Assert.Equal(newer.Reference, s.Snapshot.Parts[0].Template);
        Assert.Equal("keep me", s.Snapshot.Parts[1].FieldValues!.Value[0].Text);
    }

    [Fact]
    public void VersionGapsAndFixedWidthChangesAreRejected()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        var id = s.InsertTemplate(null, t.Reference);
        s.SetPlacement(s.Snapshot.Revision, id, new(5, 5, 100));
        Assert.Throws<InvalidDataException>(() => s.RegisterTemplateVersion(t with { Version = 3 }));
        s.RegisterTemplateVersion(t with { Version = 2, Width = 120 });
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.ApplyLatestTemplate(t.Id, id));
        Assert.Same(before, s.Snapshot);
    }
}
