using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class InputRuleTests
{
    private static TemplateDefinition Definition() => new(Guid.NewGuid(), 1, "Note", 100, 60,
        [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 60, 0xff000000, "default", "body")]);

    [Fact]
    public void ReassignStandardAndAddCustomWithoutChangingExistingParts()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        var first = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(first, "#", true);
        s.ReplacePartText(first, "# ", true);
        s.SetInputRule(new("#", t.Id), true);
        s.SetInputRule(new("!point", t.Id));
        var id = s.InsertAfter(first, PartKind.Body);
        s.ReplacePartText(id, "#", true);
        Assert.Equal(t.Reference, s.ReplacePartText(id, "# ", true).Template);
        Assert.Equal(PartKind.Heading, s.Snapshot.Parts[0].Kind);
        var next = s.InsertAfter(id, PartKind.Body);
        s.ReplacePartText(next, "!point", true);
        var p = s.ReplacePartText(next, "!point ", true);
        Assert.Equal(t.Reference, p.Template);
        Assert.Equal("default", p.FieldValues!.Value[0].Text);
        s.ReplaceFieldText(next, t.Elements[0].Id, "changed");
        Assert.Equal("default", s.Snapshot.Parts[1].FieldValues!.Value[0].Text);
    }

    [Fact]
    public void ConflictsAndMissingTargetsDoNotMutateHistory()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.SetInputRule(new("#", null)));
        Assert.Throws<InvalidOperationException>(() => s.SetInputRule(new("!new", null), true));
        Assert.Throws<InvalidDataException>(() => s.SetInputRule(new("!new", Guid.NewGuid())));
        Assert.Throws<InvalidDataException>(() => s.SetInputRule(new("@Note", null)));
        Assert.Same(before, s.Snapshot);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void RuleUndoRemovalAndResetPreserveDefault()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        s.SetInputRule(new("#", t.Id), true);
        s.RemoveInputRule("#");
        Assert.Null(InputRules.Effective(s.Snapshot).Single().TemplateId);
        Assert.True(s.Undo());
        Assert.Equal(t.Id, InputRules.Effective(s.Snapshot).Single().TemplateId);
        Assert.True(s.Redo());
        Assert.Empty(s.Snapshot.RuleOverrides);
    }

    [Fact]
    public void PasteAndFixedPlacementRemainLiteral()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.SetInputRule(new("!heading", null));
        var id = s.Snapshot.Parts[0].Id;
        Assert.Equal("!heading text", s.ReplacePartText(id, "!heading text", true).Text);
        s.SetPlacement(s.Snapshot.Revision, id, new(0, 0, 100));
        s.ReplacePartText(id, "!heading", true);
        Assert.Equal("!heading ", s.ReplacePartText(id, "!heading ", true).Text);
    }
}
