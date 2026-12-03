using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PaperGapConversionTests
{
    private static TemplateDefinition Note() => new(Guid.NewGuid(), 1, "Note", 100, 40,
        [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20, 0xff000000, "Title", "title"),
         new(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 20, 0xff000000, "", "body", IsDefaultInput: true)]);

    [Fact]
    public void SequentialHeadingTriggerRetainsIdAndUndoRestoresPrefix()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var d = new PaperGapDraft(s.Snapshot, null);
        d.Apply(s, "#");
        var id = d.PartId;
        d.Apply(s, "# ");
        Assert.Equal(id, d.CurrentPart!.Id);
        Assert.Equal(PartKind.Heading, d.CurrentPart.Kind);
        Assert.Equal("", d.CurrentPart.Text);
        d.Apply(s, "Heading");
        Assert.Equal("Heading", d.CurrentPart.Text);
        Assert.Equal(id, d.CurrentPart.Id);
        Assert.True(s.Undo());
        Assert.True(s.Undo());
        Assert.Equal("#", s.Snapshot.Parts[0].Text);
        Assert.Equal(PartKind.Body, s.Snapshot.Parts[0].Kind);
    }

    [Fact]
    public void PastedTriggerAndUnknownPrefixRemainLiteral()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var d = new PaperGapDraft(s.Snapshot, null);
        d.Apply(s, "# ");
        Assert.Equal(PartKind.Body, d.CurrentPart!.Kind);
        Assert.Equal("# ", d.CurrentPart.Text);
        d.Apply(s, "@Unknown");
        d.Apply(s, "@Unknown ");
        Assert.Equal("@Unknown ", d.CurrentPart.Text);
        var before = s.Snapshot;
        Assert.Throws<InvalidDataException>(() => d.ConvertNamed(s));
        Assert.Same(before, s.Snapshot);
    }

    [Theory]
    [InlineData("@Note")]
    [InlineData("!point")]
    [InlineData("#")]
    public void SameRulesExpandTemplateAndEachFieldRemainsIndependent(string token)
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Note();
        s.RegisterTemplate(t);
        s.SetInputRule(new InputRule("!point", t.Id));
        s.SetInputRule(new InputRule("#", t.Id), true);
        var d = new PaperGapDraft(s.Snapshot, null);
        d.Apply(s, token);
        var id = d.PartId;
        d.Apply(s, token + " ");
        Assert.Equal(id, d.CurrentPart!.Id);
        Assert.Equal(t.Reference, d.CurrentPart.Template);
        Assert.Equal("Title", d.CurrentPart.FieldValues!.Value[0].Text);
        d.ApplyField(s, t.Elements[1].Id, "# literal");
        Assert.Equal("# literal", d.CurrentPart.FieldValues!.Value[1].Text);
        Assert.Equal("Title", d.CurrentPart.FieldValues!.Value[0].Text);
        s.InsertAfter(id, PartKind.Body);
        Assert.Throws<InvalidOperationException>(() => d.ApplyField(s, t.Elements[1].Id, "stale"));
    }

    [Fact]
    public void ExplicitNamedConversionSupportsMultilineAndRejectsBadFieldsWithoutMutation()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Note(); s.RegisterTemplate(t);
        var d = new PaperGapDraft(s.Snapshot, null);
        d.Apply(s, "@Note\nmissing << value");
        var before = s.Snapshot;
        Assert.Throws<InvalidDataException>(() => d.ConvertNamed(s));
        Assert.Same(before, s.Snapshot);
        d.Apply(s, "@Note\ntitle << Test\nbody << Text");
        d.ConvertNamed(s);
        Assert.Equal(t.Reference, d.CurrentPart!.Template);
        Assert.Equal("Test", d.CurrentPart.FieldValues!.Value[0].Text);
        Assert.Equal("Text", d.CurrentPart.FieldValues!.Value[1].Text);
    }
}
