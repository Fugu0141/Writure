using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class AssistedFlowTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }

    private static readonly PaperSize Paper = new(110, 160, 5);
    private static PaginatedLayoutResult Arrange(ProjectSnapshot snapshot, PaperSize? paper = null, int limit = 2000) =>
        new PaginatedLayout(new Measurer()).Arrange(snapshot, paper ?? Paper, limit);
    private static TemplateDefinition Box(string name, double width, double height) =>
        new(Guid.NewGuid(), 1, name, width, height,
            [new(Guid.NewGuid(), ElementKind.Rectangle, 0, 0, width, height, 0xff123456, "", null)]);
    private static DocumentPart Instance(TemplateDefinition d, FixedPlacement? placement = null) =>
        new(Guid.NewGuid(), PartKind.Body, "", placement, d.Reference, d.DefaultFields());
    private static DrawLine[] Text(PageLayout page, Guid id) => page.Lines.Where(l => l.PartId == id).ToArray();

    [Fact]
    public void TextNarrowsBesideRightObstacleAndReturnsToFullWidth()
    {
        var figure = Box("Figure", 45, 20);
        var positioned = Instance(figure, new(55, 0, 45, 0, true));
        var body = DocumentPart.Create(text: "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, positioned], TemplateDefinitions = [figure] };
        var result = Arrange(snapshot);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var page = Assert.Single(result.Pages);
        var lines = Text(page, body.Id);
        Assert.Equal(body.Text, string.Concat(lines.Select(l => l.Text)));
        Assert.Equal(new[] { "ABCD", "EFGH", "IJKL", "MNOPQRSTUV", "WXYZ012345" }, lines.Select(l => l.Text));
        Assert.Equal(new double?[] { 49, 49, 49, 100, 100 }, lines.Select(l => l.InputWidth));
        Assert.Equal(new[] { 0, 4, 8, 12, 22 }, lines.Select(l => l.Source!.Start));
        Assert.Equal(new PaperRect(60, 5, 45, 20), page.Roots.Single(r => r.PartId == positioned.Id).Bounds);
        Assert.DoesNotContain(page.Roots, r => r.PartId == body.Id);
        Assert.Null(PageInputRegion.Find(page, new Measurer(), body.Id, null));
    }

    [Fact]
    public void LeftObstacleShiftsTextWithoutChangingOriginalTextOrCaretOffsets()
    {
        var figure = Box("Figure", 40, 20);
        var positioned = Instance(figure, new(0, 0, 40, 0, true));
        var body = DocumentPart.Create(text: "A\tB\r\nC\u0301DEFGHIJKLMNO");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, positioned], TemplateDefinitions = [figure] };
        var result = Arrange(snapshot);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var page = Assert.Single(result.Pages);
        var lines = Text(page, body.Id);
        Assert.Equal(51, lines[0].X);
        Assert.Equal(54, lines[0].InputWidth);
        Assert.Equal("A    ", lines[0].Text);
        Assert.Equal(new[] { 0, 1, 1, 1, 1, 2 }, lines[0].Source!.CaretOffsets.ToArray());
        Assert.Equal(2, lines[1].Source!.Start);
        Assert.Equal(5, lines[2].Source!.Start);
        Assert.StartsWith("C\u0301", lines[2].Text);
        Assert.Equal(body.Text.Replace("\t", "    ").Replace("\r\n", ""),
            string.Concat(lines.Select(l => l.Text)));
        Assert.Equal(body.Text.Length, lines[^1].Source!.CaretOffsets[^1]);
    }

    [Fact]
    public void FullWidthObstacleAdvancesPageWithoutDroppingText()
    {
        var figure = Box("Figure", 100, 35);
        var positioned = Instance(figure, new(0, 0, 100, 0, true));
        var body = DocumentPart.Create(text: "ABCDEFGHIJK");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, positioned], TemplateDefinitions = [figure] };
        var paper = new PaperSize(110, 50, 5);
        var result = Arrange(snapshot, paper);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(2, result.Pages.Length);
        Assert.Empty(Text(result.Pages[0], body.Id));
        Assert.Equal(body.Text, string.Concat(Text(result.Pages[1], body.Id).Select(l => l.Text)));
        Assert.False(Arrange(snapshot, paper, 1).IsSuccess);
    }

    [Fact]
    public void LegacyFreeOverlayDoesNotChangeExistingLineLayout()
    {
        var figure = Box("Figure", 45, 20);
        var positioned = Instance(figure, new(55, 0, 45));
        var body = DocumentPart.Create(text: "ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, positioned], TemplateDefinitions = [figure] };
        var baseline = Arrange(snapshot with { Parts = [body] });
        var result = Arrange(snapshot);
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(Text(baseline.Pages[0], body.Id), Text(result.Pages[0], body.Id));
        Assert.Equal(baseline.Pages[0].Roots[0], result.Pages[0].Roots[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RigidFlowRootsFindSpaceWithoutChangingDimensions(bool spatial)
    {
        var obstacle = Box("Obstacle", 40, 50);
        var rigid = Box("Rigid", 40, 20);
        var fixedPart = Instance(obstacle, new(0, 0, 40, 0, true));
        var template = Instance(rigid);
        var body = DocumentPart.Create(text: "AB") with { Size = new(40, 20) };
        var snapshot = ProjectSnapshot.Create("Book") with
        {
            Parts = [template, body, fixedPart], TemplateDefinitions = [obstacle, rigid], SpatialFlow = spatial
        };
        var result = Arrange(snapshot);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var roots = result.Pages[0].Roots.ToDictionary(r => r.PartId, r => r.Bounds);
        Assert.Equal(new PaperRect(51, 5, 40, 20), roots[template.Id]);
        Assert.Equal(new PaperRect(51, 31, 40, 20), roots[body.Id]);
        Assert.Equal(new PaperRect(5, 5, 40, 50), roots[fixedPart.Id]);
    }

    [Fact]
    public void MultipleObstacleIntervalsLeaveOnlyTheMiddleBand()
    {
        var figure = Box("Figure", 25, 30);
        var left = Instance(figure, new(0, 0, 25, 0, true));
        var right = Instance(figure, new(75, 0, 25, 0, true));
        var body = DocumentPart.Create(text: "ABCDEF");
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, left, right], TemplateDefinitions = [figure] };
        var result = Arrange(snapshot);
        Assert.True(result.IsSuccess, result.Diagnostic);
        var lines = Text(result.Pages[0], body.Id);
        Assert.All(lines, line => { Assert.Equal(36, line.X); Assert.Equal(38, line.InputWidth); });
        Assert.Equal(new[] { "ABC", "DEF" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void ObstacleUsesMeasuredTextHeightRatherThanRequestedHeight()
    {
        var fixedText = DocumentPart.Create(text: "ABCDEFGHIJKL") with
        {
            Placement = new(0, 0, 20, 0, true), Size = new(20, 10)
        };
        var body = DocumentPart.Create(text: new string('Z', 65));
        var result = Arrange(ProjectSnapshot.Create("Book") with { Parts = [body, fixedText] });
        Assert.True(result.IsSuccess, result.Diagnostic);
        var page = Assert.Single(result.Pages);
        var rect = page.Roots.Single(r => r.PartId == fixedText.Id).Bounds;
        Assert.Equal(70, rect.Height);
        var lines = Text(page, body.Id);
        Assert.Equal(body.Text, string.Concat(lines.Select(l => l.Text)));
        Assert.All(lines.Where(l => l.Baseline - 8 < rect.Y + rect.Height + 6),
            l => Assert.Equal(31, l.X));
        Assert.Contains(lines, l => l.X == 5 && l.InputWidth == 100);
    }

    [Fact]
    public void LongSizedBodyKeepsWidthAndTextAcrossFutureObstaclePages()
    {
        var obstacle = Box("Obstacle", 100, 34);
        var fixedPart = Instance(obstacle, new(0, 0, 100, 1, true));
        var body = DocumentPart.Create(text: new string('A', 30)) with { Size = new(40, 10) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, fixedPart], TemplateDefinitions = [obstacle] };
        var result = Arrange(snapshot, new(110, 50, 5));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Empty(Text(result.Pages[1], body.Id));
        var lines = result.Pages.SelectMany(p => Text(p, body.Id)).ToArray();
        Assert.Equal(body.Text, string.Concat(lines.Select(l => l.Text)));
        Assert.All(lines, l => Assert.Equal(40, l.InputWidth));
    }

    [Fact]
    public void AssistedResizeReflowsNonrectangularFlowAndKeepsFixedRoots()
    {
        var target = DocumentPart.Create(text: "A") with { Placement = new(0, 0, 50, 0, true), Size = new(50, 40) };
        var body = DocumentPart.Create(text: "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");
        var distant = DocumentPart.Create(text: "F") with { Placement = new(0, 120, 20) };
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [body, target, distant] };
        var page = Arrange(snapshot).Pages[0];
        Assert.DoesNotContain(page.Roots, r => r.PartId == body.Id);
        var root = page.Roots.Single(r => r.PartId == target.Id);
        var drag = new PageResizeDrag(snapshot, Paper, 0, root, new(55, 25), PageResizeHandle.East);
        var desired = root.Bounds with { Width = 30 };
        var plan = PageResizeAssist.Propose(drag, desired, page, true, doc => Arrange(doc));
        Assert.True(plan.IsSuccess, plan.Diagnostic);
        Assert.Empty(plan.Moves);
        Assert.Equal(41, Text(plan.Page!, body.Id)[0].X);
        Assert.Equal(44, Text(page, body.Id)[0].InputWidth);
        Assert.Equal(64, Text(plan.Page!, body.Id)[0].InputWidth);
        Assert.Equal(body.Text, string.Concat(Text(plan.Page!, body.Id).Select(l => l.Text)));
        Assert.Equal(page.Roots.Single(r => r.PartId == distant.Id), plan.Page!.Roots.Single(r => r.PartId == distant.Id));
        var session = new DocumentSession(snapshot);
        session.SetAssistedResize(snapshot, target.Id, drag.SizeFor(desired), drag.PlacementFor(desired), plan.Moves);
        Assert.Equal(body, session.Snapshot.Parts[0]);
        Assert.True(session.Undo());
        Assert.True(snapshot.DocumentEquals(session.Snapshot));
    }
}
