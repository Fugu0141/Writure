using System.Collections.Immutable;
using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

// Page-local coordinates, physical points relative to printable area's origin.
// The neighbor's measured size, logical order and placement mode are unchanged.
public sealed record AssistedMove(Guid Id, double X, double Y);

public sealed record PageResizePlan(PageLayout? Page, ImmutableArray<AssistedMove> Moves, string? Diagnostic)
{
    public bool IsSuccess => Page is not null && Diagnostic is null;
}

// Plan from the frozen starting paper every time. The measurer is injected so
// the same pipeline can use publication's actual fonts and be tested in Core.
public static class PageResizeAssist
{
    private const double Epsilon = 0.00001;

    public static PageResizePlan Propose(PageResizeDrag drag, PaperRect desired,
        PageLayout before, bool enabled, Func<ProjectSnapshot, PaginatedLayoutResult> arrange)
    {
        PageResizePlan Fail(string why) => new(null, [], why);
        if (desired == drag.Original) return new(before, [], null);

        var size = drag.SizeFor(desired);
        var placement = drag.PlacementFor(desired);
        var initial = DocumentSession.ProposeAssistedResize(drag.Snapshot, drag.PartId, size, placement, []);
        var first = arrange(initial);
        if (!first.IsSuccess) return Fail(first.Diagnostic ?? "この寸法では組版できません。");
        if (drag.PageIndex >= first.Pages.Length) return Fail("変更後のページが存在しません。");
        var measured = first.Pages[drag.PageIndex];
        if (drag.ValidateMeasured(before, measured, false) is { } anchorError)
            return Fail(anchorError);
        if (!enabled || !drag.IsFixed) return new(measured, [], null);

        // An explicitly Assisted target is now an ordinary-flow obstacle.
        // Flow text/roots can reflow, so only fixed roots participate in the
        // local relocation transaction. Free target behavior remains guarded.
        var obstacleTarget = placement?.Assisted == true;
        var fixedIds = drag.Snapshot.Parts.Where(p => p.Placement is not null)
            .Select(p => p.Id).ToHashSet();
        PageRoot[] Relevant(PageLayout page) => page.Roots
            .Where(r => !obstacleTarget || fixedIds.Contains(r.PartId)).ToArray();

        if (!obstacleTarget &&
            (PageResizeDrag.HasIncompleteRoots(before) || PageResizeDrag.HasIncompleteRoots(measured)))
            return Fail("分割されたパーツがあるページでは自由配置の近傍移動を利用できません。IL OFFで確認してください。");

        var target = measured.Roots.Single(r => r.PartId == drag.PartId);
        var assistedIds = drag.Snapshot.Parts
            .Where(p => p.Placement is { Assisted: true } at && at.PageIndex == drag.PageIndex)
            .Select(p => p.Id).ToHashSet();
        var roots = Relevant(before).Select(r => new AssistRoot(r.PartId, r.Bounds,
            r.PartId == drag.PartId || assistedIds.Contains(r.PartId))).ToArray();
        var margin = drag.Paper.Margin;
        var area = new PaperRect(margin, margin, drag.Paper.Width - margin * 2, drag.Paper.Height - margin * 2);
        var suggestion = LocalLayoutAssist.Propose(area, roots, drag.PartId, target.Bounds,
            preserveExistingOverlaps: true);
        if (!suggestion.IsSuccess) return Fail(suggestion.Diagnostic!);

        var neighbors = suggestion.Changes.Where(c => c.Id != drag.PartId).ToArray();
        var moves = neighbors.Select(c => new AssistedMove(c.Id, Math.Max(0, c.Bounds.X - margin),
            Math.Max(0, c.Bounds.Y - margin))).ToImmutableArray();
        if (!moves.IsEmpty)
        {
            var candidate = DocumentSession.ProposeAssistedResize(drag.Snapshot, drag.PartId, size, placement, moves);
            var final = arrange(candidate);
            if (!final.IsSuccess || drag.PageIndex >= final.Pages.Length)
                return Fail(final.Diagnostic ?? "補助配置を再計測できません。");
            measured = final.Pages[drag.PageIndex];
        }

        if (drag.ValidateMeasured(before, measured, !obstacleTarget) is { } collisionError)
            return Fail(collisionError);
        var oldRoots = Relevant(before);
        var finalRoots = Relevant(measured);
        if (finalRoots.Length != oldRoots.Length ||
            !finalRoots.Select(r => r.PartId).ToHashSet().SetEquals(oldRoots.Select(r => r.PartId)))
            return Fail("近傍配置の再計測でパーツの構成が変わりました。");

        var existing = oldRoots.Where(r => r.PartId != drag.PartId &&
            PageResizeDrag.Overlap(r.Bounds, drag.Original)).Select(r => r.PartId).ToHashSet();
        var expected = oldRoots.ToDictionary(r => r.PartId, r => r.Bounds);
        expected[drag.PartId] = target.Bounds;
        foreach (var change in neighbors) expected[change.Id] = change.Bounds;
        foreach (var root in finalRoots)
        {
            if (!Same(root.Bounds, expected[root.PartId]))
                return Fail("再計測で予定外の固定パーツ配置または寸法変更が生じました。");
            if (root.PartId == drag.PartId && finalRoots.Any(other => other.PartId != root.PartId &&
                !existing.Contains(other.PartId) && PageResizeDrag.Overlap(root.Bounds, other.Bounds)))
                return Fail("再計測で新しい固定パーツの重なりが生じました。");
            if (moves.Any(m => m.Id == root.PartId) &&
                finalRoots.Any(other => other.PartId != root.PartId &&
                    PageResizeDrag.Overlap(root.Bounds, other.Bounds)))
                return Fail("再計測で補助配置先に重なりが生じました。");
        }
        return new(measured, moves, null);
    }

    private static bool Same(PaperRect a, PaperRect b) =>
        Math.Abs(a.X - b.X) <= Epsilon && Math.Abs(a.Y - b.Y) <= Epsilon &&
        Math.Abs(a.Width - b.Width) <= Epsilon && Math.Abs(a.Height - b.Height) <= Epsilon;
}
