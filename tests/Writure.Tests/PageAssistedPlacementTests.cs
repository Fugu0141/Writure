using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class PageAssistedPlacementTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }
    private static readonly PaperSize Paper = new(190, 160, 5);
    private static PaginatedLayoutResult Arrange(ProjectSnapshot snapshot) =>
        new PaginatedLayout(new Measurer()).Arrange(snapshot, Paper);
    private static TemplateDefinition Box() => new(Guid.NewGuid(), 1, "Box", 40, 20,
        [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, 40, 20, 0xff123456, "", null)]);
    private static DocumentPart Instance(TemplateDefinition d, FixedPlacement? placement = null) =>
        new(Guid.NewGuid(), PartKind.Body, "", placement, d.Reference, d.DefaultFields());
    private static PageRoot Root(PageLayout page, Guid id) => page.Roots.Single(r => r.PartId == id);
    private static ProjectSnapshot Book(TemplateDefinition d, params DocumentPart[] parts) =>
        ProjectSnapshot.Create("Book") with { Parts = [.. parts], TemplateDefinitions = [d] };

    [Fact]
    public void DirectFlowConversionKeepsMeasuredRootAndLogicalOrder()
    {
        var d = Box();
        var target = Instance(d);
        var text = DocumentPart.Create(text: "ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        var snapshot = Book(d, target, text);
        var before = Arrange(snapshot).Pages[0];
        var plan = PageAssistedPlacement.Convert(snapshot, 0, before, target.Id, Arrange);
        Assert.True(plan.IsSuccess, plan.Diagnostic);
        Assert.Equal(new FixedPlacement(0, 0, 40, 0, true), plan.Placement);
        Assert.Equal(Root(before, target.Id), Root(plan.Page!, target.Id));
        Assert.Equal(51, plan.Page!.Lines[0].X);
        Assert.Equal(text.Text, string.Concat(plan.Page.Lines.Select(l => l.Text)));
        var session = new DocumentSession(snapshot);
        session.CommitAssistedPlacement(snapshot, target.Id, plan.Placement!, plan.Moves);
        Assert.Equal(target with { Placement = plan.Placement }, session.Snapshot.Parts[0]);
        Assert.Equal(text, session.Snapshot.Parts[1]);
        Assert.True(session.Undo());
        Assert.True(snapshot.DocumentEquals(session.Snapshot));
        Assert.True(session.Redo());
        Assert.True(session.Snapshot.Parts[0].Placement!.Assisted);
    }

    [Fact]
    public void ConversionOfFreePreservesCoordinatesAndMissingRootIsRejected()
    {
        var d = Box();
        var target = Instance(d, new(70, 30, 40));
        var empty = DocumentPart.Create();
        var snapshot = Book(d, target, empty);
        var before = Arrange(snapshot).Pages[0];
        var plan = PageAssistedPlacement.Convert(snapshot, 0, before, target.Id, Arrange);
        Assert.True(plan.IsSuccess, plan.Diagnostic);
        Assert.Equal(target.Placement! with { Assisted = true }, plan.Placement);
        Assert.False(PageAssistedPlacement.Convert(snapshot, 0, before, empty.Id, Arrange).IsSuccess);
    }

    [Fact]
    public void MoveSnapsToMarginAndNoClickMutation()
    {
        var d = Box();
        var target = Instance(d, new(20, 20, 40, 0, true));
        var snapshot = Book(d, target);
        var page = Arrange(snapshot).Pages[0];
        var root = Root(page, target.Id);
        var drag = new PageAssistedDrag(snapshot, page, 0, root, new(30, 30));
        PageAssistedPlan Propose(PaperRect desired) => PageAssistedPlacement.Move(drag, desired, page, Arrange);
        Assert.False(drag.Move(new(31, 31), Propose));
        Assert.False(drag.Changed);
        Assert.True(drag.Move(new(13, 30), Propose));
        Assert.True(drag.LastAttemptValid);
        Assert.Equal(0, drag.Plan.Placement!.X);
        Assert.Equal(20, drag.Plan.Placement.Y);
        Assert.True(drag.Move(new(30, 30), Propose));
        Assert.False(drag.Changed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MoveOnlyRetreatsOptedInNeighborAndUndoIsAtomic(bool optedIn)
    {
        var d = Box();
        var target = Instance(d, new(10, 20, 40, 0, true));
        var neighbor = Instance(d, new(70, 20, 40, 0, optedIn));
        var body = DocumentPart.Create(text: new string('A', 50));
        var snapshot = Book(d, body, target, neighbor);
        var page = Arrange(snapshot).Pages[0];
        var drag = new PageAssistedDrag(snapshot, page, 0, Root(page, target.Id), new(20, 30));
        PageAssistedPlan Propose(PaperRect desired) => PageAssistedPlacement.Move(drag, desired, page, Arrange);
        Assert.True(drag.Move(new(40, 60), Propose));
        var last = drag.Plan;
        Assert.Equal(optedIn, drag.Move(new(80, 30), Propose));
        Assert.Equal(optedIn, drag.LastAttemptValid);
        if (!optedIn)
        {
            Assert.Same(last, drag.Plan);
            return;
        }
        var move = Assert.Single(drag.Plan.Moves);
        Assert.Equal(neighbor.Id, move.Id);
        Assert.Equal(body.Text, string.Concat(drag.Plan.Page!.Lines.Select(l => l.Text)));
        var session = new DocumentSession(snapshot);
        session.CommitAssistedPlacement(snapshot, target.Id, drag.Plan.Placement!, drag.Plan.Moves);
        Assert.Equal(body, session.Snapshot.Parts[0]);
        Assert.Equal(move.X, session.Snapshot.Parts[2].Placement!.X);
        Assert.Equal(move.Y, session.Snapshot.Parts[2].Placement!.Y);
        Assert.True(session.Undo());
        Assert.True(snapshot.DocumentEquals(session.Snapshot));
        Assert.Throws<InvalidOperationException>(() =>
            session.CommitAssistedPlacement(snapshot, target.Id, drag.Plan.Placement!, drag.Plan.Moves));
        Assert.True(session.Redo());
        Assert.Equal(drag.Plan.Placement, session.Snapshot.Parts[1].Placement);
    }
}
