using System.Collections.Immutable;
using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Xunit;

namespace Writure.Tests;

public sealed class ILTests
{
    [Fact]
    public void FastDragCrossesMultipleVariableHeightBlocksAndCommitsOnce()
    {
        var snapshot = ProjectSnapshot.Create("Book") with
        { Parts = [DocumentPart.Create(), DocumentPart.Create(), DocumentPart.Create(), DocumentPart.Create()] };
        var session = new DocumentSession(snapshot);
        var ids = snapshot.Parts.Select(p => p.Id).ToImmutableArray();
        var drag = new FlowDrag(snapshot.Revision, ids, ids[0], 10);
        Assert.True(drag.Move(250, [new(ids[0], 20), new(ids[1], 55), new(ids[2], 130), new(ids[3], 230)]));
        Assert.Equal(new[] { ids[1], ids[2], ids[3], ids[0] }, drag.Order.ToArray());
        Assert.Same(snapshot, session.Snapshot); // cancel means discarding the transient drag
        session.ReorderFlow(drag.Revision, drag.Order);
        Assert.Equal(1, session.Snapshot.Revision);
        Assert.True(session.Undo());
        Assert.Equal(ids.ToArray(), session.Snapshot.Parts.Select(p => p.Id).ToArray());
        Assert.False(session.CanUndo);
        Assert.True(session.Redo());
        Assert.Equal(ids[0], session.Snapshot.Parts[^1].Id);
    }

    [Fact]
    public void DragUsesUpdatedCentersAndHysteresis()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var drag = new FlowDrag(0, [a, b, c], a, 10);
        Assert.False(drag.Move(52, [new(a, 20), new(b, 50), new(c, 100)]));
        Assert.True(drag.Move(55, [new(a, 20), new(b, 50), new(c, 100)]));
        Assert.False(drag.Move(34, [new(b, 30), new(a, 60), new(c, 100)]));
        Assert.True(drag.Move(25, [new(b, 30), new(a, 60), new(c, 100)]));
        Assert.Equal(new[] { a, b, c }, drag.Order.ToArray());
    }

    [Fact]
    public void InvalidOrStaleDragDoesNotChangeSnapshot()
    {
        var session = new DocumentSession(ProjectSnapshot.Create("Book"));
        var id = session.Snapshot.Parts[0].Id;
        session.ReplacePartText(id, "changed");
        var before = session.Snapshot;
        Assert.Throws<InvalidOperationException>(() => session.ReorderFlow(0, [id]));
        Assert.Throws<ArgumentException>(() => session.ReorderFlow(before.Revision, [Guid.NewGuid()]));
        Assert.Same(before, session.Snapshot);
    }

    [Fact]
    public void FixedPartsRetainPlacementAndZOrderDuringFlowReorder()
    {
        var a = DocumentPart.Create(); var b = DocumentPart.Create();
        var fixedPart = DocumentPart.Create() with { Placement = new(12, 20, 180) };
        var session = new DocumentSession(ProjectSnapshot.Create("Book") with { Parts = [a, fixedPart, b] });
        session.ReorderFlow(0, [b.Id, a.Id]);
        Assert.Equal(new[] { b, fixedPart, a }, session.Snapshot.Parts.ToArray());
        session.SetPlacement(1, b.Id, FreePlacement.Clamp(PaperSize.A4, -10, 20, 180));
        Assert.Equal(0, session.Snapshot.Parts[0].Placement!.X);
        session.SetPlacement(2, b.Id, null);
        Assert.Null(session.Snapshot.Parts[0].Placement);
    }

    private sealed class FixedMeasurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    [Fact]
    public void FixedOverlayDoesNotPushFlowAndSharesPublicationCoordinates()
    {
        var a = DocumentPart.Create(text: "A");
        var fixedPart = DocumentPart.Create(text: "F") with { Placement = new(20, 50, 30) };
        var b = DocumentPart.Create(text: "B");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, fixedPart, b] };
        var page = new SinglePageLayout(new FixedMeasurer()).Arrange(snapshot, new(100, 100, 5)).Page!;
        Assert.Equal(new[] { "A", "B", "F" }, page.Lines.Select(x => x.Text));
        Assert.Equal(31, page.Lines[1].Baseline);
        Assert.Equal(25, page.Lines[2].X);
        Assert.Equal(63, page.Lines[2].Baseline);
    }
}
