using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class PageResizeAssistTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    private static readonly PaperSize Paper = new(170, 230, 5);
    private static PaginatedLayoutResult Arrange(ProjectSnapshot doc) =>
        new PaginatedLayout(new Measurer()).Arrange(doc, Paper);
    private static DocumentPart Fixed(double x, double y, double w, double h, bool assisted = false) =>
        DocumentPart.Create(text: "A") with { Placement = new(x, y, w, 0, assisted), Size = new(w, h) };

    [Fact]
    public void ShrinkPullsOptedInNeighborAndCommitsOneUndo()
    {
        var a = Fixed(0, 0, 100, 40);
        var b = Fixed(0, 46, 70, 30, true);
        var remote = Fixed(0, 160, 70, 30, true);
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, b, remote] };
        var page = Arrange(snapshot).Pages[0];
        var root = page.Roots.Single(r => r.PartId == a.Id);
        var drag = new PageResizeDrag(snapshot, Paper, 0, root, new(105, 25), PageResizeHandle.East);
        var desired = root.Bounds with { Width = 70 };
        var plan = PageResizeAssist.Propose(drag, desired, page, true, Arrange);

        Assert.True(plan.IsSuccess, plan.Diagnostic);
        Assert.Equal(new AssistedMove(b.Id, 76, 0), Assert.Single(plan.Moves));
        var session = new DocumentSession(snapshot);
        session.SetAssistedResize(snapshot, a.Id, drag.SizeFor(desired), drag.PlacementFor(desired), plan.Moves);
        Assert.Equal(b.Placement! with { X = 76, Y = 0 }, session.Snapshot.Parts[1].Placement);
        Assert.Equal(b.Size, session.Snapshot.Parts[1].Size);
        Assert.Equal(remote, session.Snapshot.Parts[2]);
        Assert.Equal(snapshot.Parts.Select(p => p.Id), session.Snapshot.Parts.Select(p => p.Id));
        Assert.Equal(plan.Page!.Roots.ToArray(), Arrange(session.Snapshot).Pages[0].Roots.ToArray());
        Assert.True(session.Undo());
        Assert.True(snapshot.DocumentEquals(session.Snapshot));
        Assert.False(session.CanUndo);
        Assert.True(session.Redo());
        Assert.Equal(76, session.Snapshot.Parts[1].Placement!.X);
        Assert.Throws<InvalidOperationException>(() =>
            session.SetAssistedResize(snapshot, a.Id, drag.SizeFor(desired), drag.PlacementFor(desired), plan.Moves));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void DisabledIlOrUnoptedNeighborDoesNotMove(bool assisted, bool enabled)
    {
        var a = Fixed(0, 0, 100, 40);
        var b = Fixed(0, 46, 70, 30, assisted);
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, b] };
        var page = Arrange(snapshot).Pages[0];
        var root = page.Roots[0];
        var drag = new PageResizeDrag(snapshot, Paper, 0, root, new(105, 25), PageResizeHandle.East);
        var plan = PageResizeAssist.Propose(drag, root.Bounds with { Width = 70 }, page, enabled, Arrange);
        Assert.True(plan.IsSuccess, plan.Diagnostic);
        Assert.Empty(plan.Moves);
        Assert.Equal(page.Roots[1], plan.Page!.Roots[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExpansionOnlyMovesOptedInNeighbor(bool optedIn)
    {
        var a = Fixed(0, 0, 50, 40);
        var b = Fixed(56, 0, 40, 30, optedIn);
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [a, b] };
        var page = Arrange(snapshot).Pages[0];
        var root = page.Roots[0];
        var drag = new PageResizeDrag(snapshot, Paper, 0, root, new(55, 25), PageResizeHandle.East);
        var plan = PageResizeAssist.Propose(drag, root.Bounds with { Width = 80 }, page, true, Arrange);
        Assert.Equal(optedIn, plan.IsSuccess);
        if (optedIn) Assert.Equal(new AssistedMove(b.Id, 86, 0), Assert.Single(plan.Moves));
        else Assert.Empty(plan.Moves);
    }

    [Fact]
    public void UnexpectedRemeasurementRejectsTheWholeCandidate()
    {
        var target = Fixed(0, 0, 100, 40);
        var neighbor = Fixed(0, 46, 70, 30, true);
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [target, neighbor] };
        var page = Arrange(snapshot).Pages[0];
        var root = page.Roots[0];
        var drag = new PageResizeDrag(snapshot, Paper, 0, root, new(105, 25), PageResizeHandle.East);
        var calls = 0;
        var plan = PageResizeAssist.Propose(drag, root.Bounds with { Width = 70 }, page, true, proposed =>
        {
            var layout = Arrange(proposed);
            if (++calls == 1) return layout;
            var measured = layout.Pages[0];
            var moved = measured.Roots.Single(r => r.PartId == neighbor.Id);
            measured = measured with { Roots = measured.Roots.SetItem(measured.Roots.IndexOf(moved),
                moved with { Bounds = moved.Bounds with { Y = moved.Bounds.Y + 1 } }) };
            return layout with { Pages = layout.Pages.SetItem(0, measured) };
        });
        Assert.Equal(2, calls);
        Assert.False(plan.IsSuccess);
        Assert.Empty(plan.Moves);
        Assert.Null(plan.Page);
        Assert.Equal(new FixedPlacement(0, 46, 70, 0, true), snapshot.Parts[1].Placement);
    }

    [Fact]
    public void ForgedMoveOfFreeOrOtherPagePartIsRejected()
    {
        var target = Fixed(0, 0, 50, 40);
        var free = Fixed(56, 0, 40, 30);
        var other = Fixed(0, 0, 40, 30, true) with { Placement = new(0, 0, 40, 1, true) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [target, free, other] };
        var session = new DocumentSession(snapshot);
        foreach (var id in new[] { free.Id, other.Id, target.Id })
            Assert.Throws<InvalidOperationException>(() =>
                session.SetAssistedResize(snapshot, target.Id, new(80, 40), new(0, 0, 80), [new(id, 90, 0)]));
        Assert.Same(snapshot, session.Snapshot);
        Assert.False(session.CanUndo);
    }

    [Fact]
    public void OptInAndPlacementSurviveSaveDraftAndReopen()
    {
        var folder = Directory.CreateTempSubdirectory("writure-assisted-").FullName;
        if (OperatingSystem.IsMacOS() && (folder.StartsWith("/var/") || folder.StartsWith("/tmp/")))
            folder = "/private" + folder;
        try
        {
            string entry;
            var store = new JsonProjectStore();
            using (var lease = store.Create(folder, "Book"))
            {
                entry = lease.EntryPath;
                var session = new DocumentSession(lease.Snapshot);
                var id = session.Snapshot.Parts[0].Id;
                session.ReplacePartText(id, "A");
                session.SetPlacement(session.Snapshot.Revision, id, new(10, 20, 70));
                lease.Save(session.Snapshot);
                Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
                session.SetAssistedPlacement(session.Snapshot, id, true);
                var recovery = (IProjectRecovery)lease;
                recovery.WriteDraft(session.Snapshot);
                Assert.True(recovery.ReadDraft()!.Snapshot.Parts[0].Placement!.Assisted);
                lease.Save(session.Snapshot);
                Assert.Contains("\"formatVersion\": 12", File.ReadAllText(entry));
            }
            using var reopened = store.Open(entry);
            Assert.Equal(new FixedPlacement(10, 20, 70, 0, true), reopened.Snapshot.Parts[0].Placement);
        }
        finally { Directory.Delete(folder, true); }
    }
}
