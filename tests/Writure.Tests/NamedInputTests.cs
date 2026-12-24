using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class NamedInputTests
{
    private static TemplateDefinition Definition(bool multiple = true)
    {
        var body = new TemplateElement(Guid.NewGuid(), ElementKind.Text, 0, 20, 100, 40,
            0xff000000, "初期値", "body");
        var title = new TemplateElement(Guid.NewGuid(), ElementKind.Text, 0, 0, 100, 20,
            0xff000000, "Title", "title");
        return new(Guid.NewGuid(), 1, "Note", 100, 60, multiple ? [title, body] : [body]);
    }

    [Fact]
    public void LivePrefixConvertsInPlaceAndUndoRestoresLiteral()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@note", true);
        var p = s.ReplacePartText(id, "@note ", true);
        Assert.Equal(id, p.Id);
        Assert.Equal(t.Reference, p.Template);
        Assert.Equal(t.DefaultFields().ToArray(), p.FieldValues!.Value.ToArray());
        Assert.True(s.Undo());
        Assert.Equal("@note", s.Snapshot.Parts[0].Text);
        Assert.True(s.Redo());
        Assert.Equal(t.Reference, s.Snapshot.Parts[0].Template);
    }

    [Fact]
    public void ExplicitNamedInputPreservesOmittedDefaultsAndDecodesEscapes()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition();
        s.RegisterTemplate(t);
        var id = s.Snapshot.Parts[0].Id;
        var input = "@Note\r\nBODY << 日本語\\n次の行\\\\n";
        s.ReplacePartText(id, input, true);
        Assert.Null(s.Snapshot.Parts[0].Template);
        var p = s.ConvertNamedInput(id);
        Assert.Equal("Title", t.ResolveText(t.Elements[0], p));
        Assert.Equal("日本語\n次の行\\n", t.ResolveText(t.Elements[1], p));
        Assert.True(s.Undo());
        Assert.Equal(input, s.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void SingleFieldShorthandAndGuiInsertionAreIndependent()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        var t = Definition(false);
        s.RegisterTemplate(t);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@Note hello");
        var p = s.ConvertNamedInput(id);
        var b = s.InsertTemplate(id, t.Reference);
        Assert.Equal("hello", t.ResolveText(t.Elements[0], p));
        Assert.Equal("初期値", t.ResolveText(t.Elements[0], s.Snapshot.Parts[1]));
        Assert.Equal(b, s.Snapshot.Parts[1].Id);
    }

    [Theory]
    [InlineData("@Missing")]
    [InlineData("@Note value")]
    [InlineData("@Note\nbody << a\nBODY << b")]
    [InlineData("@Note\nunknown << a")]
    [InlineData("@Note\nnot a field")]
    [InlineData("@Note value\nbody << a")]
    public void InvalidInvocationNeverMutatesSnapshot(string input)
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(Definition());
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, input, true);
        var before = s.Snapshot;
        Assert.Throws<InvalidDataException>(() => s.ConvertNamedInput(id));
        Assert.Same(before, s.Snapshot);
        Assert.Equal(input, s.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void LiteralUnknownAndFixedBodyDoNotTrigger()
    {
        var s = new DocumentSession(ProjectSnapshot.Create("Book"));
        s.RegisterTemplate(Definition());
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "@Unknown", true);
        Assert.Equal("@Unknown ", s.ReplacePartText(id, "@Unknown ", true).Text);
        s.SetPlacement(s.Snapshot.Revision, id, new(0, 0, 100));
        s.ReplacePartText(id, "@Note", true);
        Assert.Equal("@Note ", s.ReplacePartText(id, "@Note ", true).Text);
        Assert.Throws<InvalidOperationException>(() => s.ConvertNamedInput(id));
    }
}
