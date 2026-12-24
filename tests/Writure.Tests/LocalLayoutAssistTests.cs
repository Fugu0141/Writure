using Writure.Core.IL;
using Writure.Core.Layout;
using Xunit;

namespace Writure.Tests;

public sealed class LocalLayoutAssistTests
{
    private static readonly PaperRect Area = new(0, 0, 160, 300);
    private static AssistRoot Root(double x, double y, double w, double h, bool movable = true) =>
        new(Guid.NewGuid(), new(x, y, w, h), movable);

    [Fact]
    public void ShrinkingFigurePullsOnlyNearbyBodyIntoNewSpace()
    {
        var figure = Root(0, 0, 100, 40);
        var body = Root(0, 46, 70, 30);
        var distant = Root(0, 200, 150, 30);
        var roots = new[] { figure, body, distant };
        var result = LocalLayoutAssist.Propose(Area, roots, figure.Id, new(0, 0, 70, 40));
        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Changes.Length);
        Assert.Equal(new PaperRect(76, 0, 70, 30), result.Changes.Single(c => c.Id == body.Id).Bounds);
        Assert.DoesNotContain(result.Changes, c => c.Id == distant.Id);
        Assert.Equal(new PaperRect(0, 46, 70, 30), body.Bounds);
        var repeated = LocalLayoutAssist.Propose(Area, roots.Reverse().ToArray(), figure.Id, new(0, 0, 70, 40));
        Assert.Equal(result.Changes.OrderBy(c => c.Id), repeated.Changes.OrderBy(c => c.Id));
    }

    [Fact]
    public void FixedNeighborAndDisabledIlAreNeverPulled()
    {
        var figure = Root(0, 0, 100, 40);
        var body = Root(0, 46, 70, 30, false);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id, new(0, 0, 70, 40));
        Assert.True(result.IsSuccess); Assert.Single(result.Changes);
        var disabled = LocalLayoutAssist.Propose(Area, [figure, body with { Movable = true }],
            figure.Id, new(0, 0, 70, 40), enabled: false);
        Assert.True(disabled.IsSuccess); Assert.Single(disabled.Changes);
    }

    [Fact]
    public void ExpandingFigureMovesCollidingNeighborWithoutResizingIt()
    {
        var figure = Root(0, 0, 50, 40);
        var body = Root(56, 0, 40, 30);
        var fixedBox = Root(120, 0, 40, 40, false);
        var result = LocalLayoutAssist.Propose(Area, [figure, body, fixedBox], figure.Id, new(0, 0, 80, 40));
        Assert.True(result.IsSuccess);
        Assert.Equal(new PaperRect(56, 46, 40, 30), result.Changes.Single(c => c.Id == body.Id).Bounds);
        Assert.DoesNotContain(result.Changes, c => c.Id == fixedBox.Id);
    }

    [Fact]
    public void CollisionWithFixedObstacleFailsWithoutPartialChange()
    {
        var figure = Root(0, 0, 50, 40);
        var fixedBox = Root(56, 0, 40, 30, false);
        var result = LocalLayoutAssist.Propose(Area, [figure, fixedBox], figure.Id, new(0, 0, 80, 40));
        Assert.False(result.IsSuccess); Assert.Empty(result.Changes);
    }

    [Fact]
    public void MoveSnapsToNeighborEdgeAndPageMargin()
    {
        var a = Root(0, 60, 40, 30);
        var b = Root(60, 0, 50, 40, false);
        var result = LocalLayoutAssist.Propose(Area, [a, b], a.Id, new(17, 3, 40, 30));
        Assert.True(result.IsSuccess);
        Assert.Equal(new PaperRect(14, 0, 40, 30), Assert.Single(result.Changes).Bounds);
    }

    [Fact]
    public void BlockedGapDoesNotMoveUnrelatedParts()
    {
        var figure = Root(0, 0, 100, 40);
        var body = Root(0, 46, 70, 30);
        // A protected overlap in the original geometry must not be moved or
        // treated as permission to create a new overlap with the body.
        var obstacle = Root(100, 0, 60, 40, false);
        var result = LocalLayoutAssist.Propose(Area, [figure, body, obstacle], figure.Id, new(0, 0, 70, 40));
        Assert.True(result.IsSuccess);
        Assert.Single(result.Changes);
    }

    [Fact]
    public void ShrinkingDoesNotMoveAnImmovableNeighborOrUnrelatedRoots()
    {
        var figure = Root(0, 0, 100, 40);
        var protectedBody = Root(0, 46, 70, 30, false);
        var distant = Root(0, 200, 80, 30);
        var result = LocalLayoutAssist.Propose(Area, [figure, protectedBody, distant],
            figure.Id, new(0, 0, 70, 40));
        Assert.True(result.IsSuccess);
        Assert.Single(result.Changes);
        Assert.Equal(figure.Id, result.Changes[0].Id);
        Assert.Equal(new PaperRect(0, 46, 70, 30), protectedBody.Bounds);
        Assert.Equal(new PaperRect(0, 200, 80, 30), distant.Bounds);
    }

    [Fact]
    public void ExpansionCannotMoveANeighborBeyondTheConfiguredTravelLimit()
    {
        var figure = Root(0, 0, 50, 40);
        var body = Root(56, 0, 40, 30);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id,
            new(0, 0, 80, 40), new AssistOptions(MaxTravel: 20));
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Changes);
        Assert.Equal(new PaperRect(56, 0, 40, 30), body.Bounds);
    }

    [Fact]
    public void FixedTargetCanOnlyBeMovedByItsExplicitUserRequestWhenIlIsDisabled()
    {
        var fixedPart = Root(20, 20, 40, 30, false);
        var overlap = Root(30, 25, 40, 30, false);
        var assisted = LocalLayoutAssist.Propose(Area, [fixedPart, overlap],
            fixedPart.Id, new(60, 20, 40, 30));
        Assert.False(assisted.IsSuccess);
        Assert.Empty(assisted.Changes);

        var direct = LocalLayoutAssist.Propose(Area, [fixedPart, overlap],
            fixedPart.Id, new(60, 20, 40, 30), enabled: false);
        Assert.True(direct.IsSuccess);
        Assert.Equal(new AssistChange(fixedPart.Id, new(60, 20, 40, 30)),
            Assert.Single(direct.Changes));
    }

    [Fact]
    public void DisabledIlStillRejectsGeometryOutsideThePrintableArea()
    {
        var body = Root(20, 20, 40, 30);
        var result = LocalLayoutAssist.Propose(Area, [body], body.Id,
            new(-1, 20, 40, 30), enabled: false);
        Assert.False(result.IsSuccess);
        Assert.Empty(result.Changes);
    }


    [Fact]
    public void ShrinkingFromWestCanFillTheNewLeftStrip()
    {
        var figure = Root(30, 30, 100, 40);
        var body = Root(30, 76, 40, 30);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id, new(60, 30, 70, 40));

        Assert.True(result.IsSuccess);
        Assert.Equal(new PaperRect(14, 30, 40, 30), result.Changes.Single(c => c.Id == body.Id).Bounds);
    }

    [Fact]
    public void ShrinkingFromNorthCanFillTheNewTopStrip()
    {
        var figure = Root(0, 70, 100, 80);
        var body = Root(106, 70, 40, 30);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id, new(0, 110, 100, 40));

        Assert.True(result.IsSuccess);
        Assert.Equal(new PaperRect(0, 74, 40, 30), result.Changes.Single(c => c.Id == body.Id).Bounds);
    }

    [Fact]
    public void ShrinkingFromSouthCanFillTheNewBottomStrip()
    {
        var figure = Root(0, 70, 100, 80);
        var body = Root(106, 90, 40, 30);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id, new(0, 70, 100, 40));

        Assert.True(result.IsSuccess);
        Assert.Equal(new PaperRect(0, 116, 40, 30), result.Changes.Single(c => c.Id == body.Id).Bounds);
    }

    [Fact]
    public void ShrinkDoesNotPullARootThatOverlappedTheOriginalTarget()
    {
        var figure = Root(30, 30, 100, 40);
        var body = Root(32, 35, 20, 20);
        var result = LocalLayoutAssist.Propose(Area, [figure, body], figure.Id, new(60, 30, 70, 40));

        Assert.True(result.IsSuccess);
        Assert.Single(result.Changes);
        Assert.Equal(figure.Id, result.Changes[0].Id);
    }
}
