using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class TemplateTests
{
    private static TemplateDefinition Definition() => new(Guid.NewGuid(), 1, "Note", 200, 90,
        [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 200, 90, 0xffeeeeee, "", null),
         new(Guid.NewGuid(), ElementKind.Text, 8, 8, 184, 20, 0xff000000, "Note", null, 12, true),
         new(Guid.NewGuid(), ElementKind.Text, 8, 32, 184, 50, 0xff000000, "", "body")]);

    [Fact]
    public void InstancesHaveIndependentFieldsAndUndo()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        var a = s.InsertTemplate(null, t.Reference);
        var b = s.InsertTemplate(a, t.Reference);
        s.ReplaceFieldText(a, t.Elements[2].Id, "日本語");
        Assert.Equal("日本語", s.Snapshot.Parts[0].FieldValues!.Value[0].Text);
        Assert.Equal("", s.Snapshot.Parts[1].FieldValues!.Value[0].Text);
        Assert.True(s.Undo());
        Assert.Equal("", s.Snapshot.Parts[0].FieldValues!.Value[0].Text);
        Assert.True(s.Redo());
        Assert.Equal(b, s.Snapshot.Parts[1].Id);
    }

    [Fact]
    public void InvalidGeometryAndDuplicateNamesAreTransactional()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        Assert.Throws<InvalidDataException>(() => s.RegisterTemplate(t with { Width = 30 }));
        Assert.Empty(s.Snapshot.Definitions);
        Assert.False(s.CanUndo);
        s.RegisterTemplate(t);
        var before = s.Snapshot;
        Assert.Throws<InvalidDataException>(() => s.RegisterTemplate(t with { Id = Guid.NewGuid() }));
        Assert.Same(before, s.Snapshot);
    }

    [Fact]
    public void RegisterAndInsertUndoAsIndependentOperations()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        s.InsertTemplate(null, t.Reference);
        Assert.True(s.Undo());
        Assert.Single(s.Snapshot.Definitions);
        Assert.True(s.Undo());
        Assert.Empty(s.Snapshot.Definitions);
        Assert.False(s.IsDirty);
        Assert.True(s.Redo());
        Assert.True(s.Redo());
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
    }
}
