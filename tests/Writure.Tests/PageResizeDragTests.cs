using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class PageResizeDragTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void FlowResizeKeepsTopLeftAndChangesIndependentDimensions()
    {
        var part = DocumentPart.Create(text: "ABCD") with { Size = new(80, 24) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(150, 150, 5);
        var page = new PaginatedLayout(new Measurer()).Arrange(snapshot, paper).Pages[0];
        var root = Assert.Single(page.Roots);
        var start = new PaperPoint(root.Bounds.X + root.Bounds.Width, root.Bounds.Y + root.Bounds.Height);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, start, PageResizeHandle.SouthEast);

        Assert.True(drag.Move(new(start.X + 10, start.Y + 8), _ => null));
        Assert.Equal(new PaperRect(root.Bounds.X, root.Bounds.Y, 90, 32), drag.Candidate);
        Assert.Null(drag.PlacementFor(drag.Candidate));
        Assert.Equal(new InstanceSize(90, 32), drag.SizeFor(drag.Candidate));
    }

    [Fact]
    public void ClickingAResizeHandleDoesNotChangeGeometry()
    {
        var part = DocumentPart.Create(text: "ABCD") with { Size = new(80, 24) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(150, 150, 5);
        var root = Assert.Single(new PaginatedLayout(new Measurer()).Arrange(snapshot, paper).Pages[0].Roots);
        var start = new PaperPoint(root.Bounds.X + root.Bounds.Width - 3, root.Bounds.Y + root.Bounds.Height - 3);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, start, PageResizeHandle.SouthEast);

        Assert.False(drag.Move(start, _ => null));
        Assert.Equal(root.Bounds, drag.Candidate);
        Assert.False(drag.Changed);
    }

    [Fact]
    public void FixedResizeKeepsOppositeCornerAndUpdatesPageLocalPlacement()
    {
        var part = DocumentPart.Create(text: "AB\nCD") with { Placement = new(10, 20, 40, 0) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(100, 100, 5);
        var page = new PaginatedLayout(new Measurer()).Arrange(snapshot, paper).Pages[0];
        var root = Assert.Single(page.Roots);
        var drag = new PageResizeDrag(snapshot, paper, 0, root,
            new(root.Bounds.X, root.Bounds.Y), PageResizeHandle.NorthWest);

        Assert.True(drag.Move(new(root.Bounds.X + 10, root.Bounds.Y + 5), _ => null));
        Assert.Equal(new PaperRect(25, 30, 30, 17), drag.Candidate);
        Assert.Equal(new FixedPlacement(20, 25, 30), drag.PlacementFor(drag.Candidate));
    }

    [Fact]
    public void FlowCannotMoveItsPositionByDraggingAnAnchorEdge()
    {
        var part = DocumentPart.Create(text: "AB") with { Size = new(40, 20) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(100, 100, 5);
        var page = new PaginatedLayout(new Measurer()).Arrange(snapshot, paper).Pages[0];

        Assert.Throws<ArgumentException>(() => new PageResizeDrag(snapshot, paper, 0,
            Assert.Single(page.Roots), new(45, 25), PageResizeHandle.NorthWest));
    }

    [Fact]
    public void InvalidPointerCandidateDoesNotReplaceLastValidPreview()
    {
        var part = DocumentPart.Create(text: "ABCD") with { Size = new(80, 24) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(150, 150, 5);
        var root = Assert.Single(new PaginatedLayout(new Measurer()).Arrange(snapshot, paper).Pages[0].Roots);
        var start = new PaperPoint(root.Bounds.X + root.Bounds.Width, root.Bounds.Y + root.Bounds.Height);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, start, PageResizeHandle.SouthEast);

        Assert.True(drag.Move(new(start.X + 10, start.Y + 8), r => null));
        var accepted = drag.Candidate;
        Assert.False(drag.Move(new(start.X - 50, start.Y + 8), r => "幅が不足しています。"));
        Assert.Equal(accepted, drag.Candidate);
        Assert.False(drag.LastAttemptValid);
        Assert.Equal("幅が不足しています。", drag.Diagnostic);
        Assert.False(drag.Move(new(start.X + 10, start.Y + 8), r => null));
        Assert.True(drag.LastAttemptValid);
        Assert.Null(drag.Diagnostic);
    }

    [Fact]
    public void GeometryAndFixedAnchorCommitAsOneUndoEntry()
    {
        var part = DocumentPart.Create(text: "AB\nCD") with { Placement = new(10, 20, 40, 0) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var session = new DocumentSession(snapshot);

        session.SetInstanceGeometry(snapshot, part.Id, new(30, 17), new(20, 25, 30));

        var resized = Assert.Single(session.Snapshot.Parts);
        Assert.Equal(new InstanceSize(30, 17), resized.Size);
        Assert.Equal(new FixedPlacement(20, 25, 30), resized.Placement);
        Assert.True(session.Undo());
        Assert.True(snapshot.DocumentEquals(session.Snapshot));
    }

    [Fact]
    public void MeasuredTextGrowthCannotIntroduceNewFixedCollision()
    {
        var target = DocumentPart.Create(text: "ABCDEFGH") with
        {
            Placement = new(0, 0, 80), Size = new(80, 10)
        };
        var neighbor = DocumentPart.Create(text: "A") with { Placement = new(0, 25, 30) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [target, neighbor] };
        var paper = new PaperSize(150, 150, 5);
        var layout = new PaginatedLayout(new Measurer());
        var before = layout.Arrange(snapshot, paper).Pages[0];
        var root = before.Roots.Single(r => r.PartId == target.Id);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, new(85, 10), PageResizeHandle.East);
        var desired = root.Bounds with { Width = 20 };
        var proposed = DocumentSession.ProposeInstanceGeometry(snapshot, target.Id,
            drag.SizeFor(desired), drag.PlacementFor(desired));
        var result = layout.Arrange(proposed, paper);
        Assert.True(result.IsSuccess);
        var after = result.Pages[0];
        Assert.True(after.Roots.Single(r => r.PartId == target.Id).Bounds.Height > desired.Height);

        Assert.NotNull(drag.ValidateMeasured(before, after, rejectNewCollisions: true));
        Assert.Null(drag.ValidateMeasured(before, after, rejectNewCollisions: false));
    }

    [Fact]
    public void NorthResizeRejectsMeasuredGrowthThatMovesTheSouthAnchor()
    {
        var part = DocumentPart.Create(text: "AB\nCD") with { Placement = new(10, 20, 40) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        var paper = new PaperSize(100, 100, 5);
        var layout = new PaginatedLayout(new Measurer());
        var before = layout.Arrange(snapshot, paper).Pages[0];
        var root = Assert.Single(before.Roots);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, new(35, root.Bounds.Y), PageResizeHandle.North);
        var desired = root.Bounds with { Y = root.Bounds.Y + 5, Height = root.Bounds.Height - 5 };
        var proposed = DocumentSession.ProposeInstanceGeometry(snapshot, part.Id,
            drag.SizeFor(desired), drag.PlacementFor(desired));
        var result = layout.Arrange(proposed, paper);
        Assert.True(result.IsSuccess);

        Assert.NotNull(drag.ValidateMeasured(before, result.Pages[0], rejectNewCollisions: false));
    }

    [Fact]
    public void FixedCollisionGatePreservesIntentionalExistingOverlap()
    {
        var first = DocumentPart.Create(text: "AB") with { Placement = new(10, 10, 40) };
        var second = DocumentPart.Create(text: "CD") with { Placement = new(20, 10, 40) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [first, second] };
        var paper = new PaperSize(100, 100, 5);
        var layout = new PaginatedLayout(new Measurer());
        var before = layout.Arrange(snapshot, paper).Pages[0];
        var root = before.Roots.Single(r => r.PartId == first.Id);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, new(55, 20), PageResizeHandle.East);
        var desired = root.Bounds with { Width = 45 };
        var proposed = DocumentSession.ProposeInstanceGeometry(snapshot, first.Id,
            drag.SizeFor(desired), drag.PlacementFor(desired));
        var result = layout.Arrange(proposed, paper);
        Assert.True(result.IsSuccess);

        Assert.Null(drag.ValidateMeasured(before, result.Pages[0], rejectNewCollisions: true));
    }

    [Fact]
    public void ResizeCannotSilentlyMoveAFlowRootToAnotherPageOrRow()
    {
        var first = DocumentPart.Create(text: "AB") with { Size = new(70, 20) };
        var second = DocumentPart.Create(text: "CD") with { Size = new(40, 20) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [first, second], SpatialFlow = true };
        var paper = new PaperSize(150, 150, 5);
        var layout = new PaginatedLayout(new Measurer());
        var before = layout.Arrange(snapshot, paper).Pages[0];
        var root = before.Roots.Single(r => r.PartId == second.Id);
        var drag = new PageResizeDrag(snapshot, paper, 0, root, new(121, 15), PageResizeHandle.East);
        var proposed = DocumentSession.ProposeInstanceGeometry(snapshot, second.Id, new(80, 20), null);
        var result = layout.Arrange(proposed, paper);
        Assert.True(result.IsSuccess);

        Assert.NotNull(drag.ValidateMeasured(before, result.Pages[0], rejectNewCollisions: false));
        Assert.NotNull(drag.ValidateMeasured(before, before with { Roots = [before.Roots[0]] }, rejectNewCollisions: false));
    }
}
