using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class InputCompletionTests
{
    private static TemplateDefinition Definition() => new(Guid.NewGuid(), 1, "Note", 100, 60,
        [new(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20, 0xff000000, "Title", "title", Placeholder: "タイトル"),
         new(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 40, 0xff000000, "", "body", Placeholder: "本文", IsDefaultInput: true)]);

    [Fact]
    public void ShorthandUsesExplicitDefaultAndPlaceholderIsNotContent()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@Note 内容");
        var p = s.ConvertNamedInput(id);
        Assert.Equal("Title", t.ResolveText(t.Elements[0], p));
        Assert.Equal("内容", t.ResolveText(t.Elements[1], p));
        Assert.Equal("", t.DefaultFields()[1].Text);
    }

    [Fact]
    public void InvalidFieldSettingsDoNotMutateSession()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        Assert.Throws<InvalidDataException>(() => s.RegisterTemplate(t with
            { Elements = t.Elements.SetItem(0, t.Elements[0] with { IsDefaultInput = true }) }));
        Assert.Throws<InvalidDataException>(() => s.RegisterTemplate(t with
            { Elements = t.Elements.SetItem(0, t.Elements[0] with { FieldName = null }) }));
        Assert.Empty(s.Snapshot.Definitions);
        Assert.False(s.CanUndo);
    }

    [Fact]
    public void CompletionExpandsAndUndoRestoresPrefix()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(); s.RegisterTemplate(t);
        s.SetInputRule(new("!point", t.Id));
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@n");
        var candidate = InputCompletion.Suggest(s.Snapshot.Parts[0], s.Snapshot).Single();
        Assert.Equal("@Note", candidate.Label);
        s.ApplyInputCandidate(id, candidate);
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
        Assert.True(s.Undo());
        Assert.Equal("@n", s.Snapshot.Parts[0].Text);
        s.ReplacePartText(id, "!p");
        var rule = InputCompletion.Suggest(s.Snapshot.Parts[0], s.Snapshot).Single();
        s.ApplyInputCandidate(id, rule);
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
    }

    [Fact]
    public void FieldCompletionPreservesEarlierLinesAndRejectsStaleCandidate()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(Definition());
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@Note\ntitle << Keep\nb");
        var candidate = InputCompletion.Suggest(s.Snapshot.Parts[0], s.Snapshot).Single();
        Assert.False(candidate.Expand);
        s.ApplyInputCandidate(id, candidate);
        Assert.Equal("@Note\ntitle << Keep\nbody << ", s.Snapshot.Parts[0].Text);
        var before = s.Snapshot;
        Assert.Throws<InvalidOperationException>(() => s.ApplyInputCandidate(id, candidate));
        Assert.Same(before, s.Snapshot);
        Assert.Empty(InputCompletion.Suggest(s.Snapshot.Parts[0], s.Snapshot));
    }

    [Fact]
    public void ExplicitKeyboardCompletionRequiresEndCaretAndNoSelection()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(Definition());
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@No");
        var part = s.Snapshot.Parts[0];
        Assert.Empty(InputCompletion.SuggestAtCaret(part, s.Snapshot, 1, 1, 1));
        Assert.Empty(InputCompletion.SuggestAtCaret(part, s.Snapshot, 3, 1, 3));
        var candidate = Assert.Single(InputCompletion.SuggestAtCaret(part, s.Snapshot, 3, 3, 3));
        s.ApplyInputCandidate(id, candidate);
        Assert.NotNull(s.Snapshot.Parts[0].Template);
        Assert.True(s.Undo());
        Assert.Equal("@No", s.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void NoSuggestionsForOrdinaryTextOrFixedBodies()
    {
        var snapshot = ProjectSnapshot.Create("Book");
        var p = snapshot.Parts[0] with { Text = "ordinary text" };
        Assert.Empty(InputCompletion.Suggest(p, snapshot));
        Assert.Empty(InputCompletion.Suggest(p with { Text = "#", Placement = new(0, 0, 100) }, snapshot));
    }
}
