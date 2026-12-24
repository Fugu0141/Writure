using System.Collections.Immutable;
using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

public sealed record PageAssistedPlan(FixedPlacement? Placement, PageLayout? Page,
    ImmutableArray<AssistedMove> Moves, string? Diagnostic)
{
    public bool IsSuccess => Placement is not null && Page is not null && Diagnostic is null;
    public static PageAssistedPlan Fail(string reason) => new(null, null, [], reason);
}

// The physical root is the anchor; logical order, body text and instance size
// are never changed by the placement operation.
public static class PageAssistedPlacement
{
    public static PageAssistedPlan Convert(ProjectSnapshot snapshot, int pageIndex, PageLayout before,
        Guid id, Func<ProjectSnapshot, PaginatedLayoutResult> arrange)
    {
        var root = before.Roots.SingleOrDefault(r => r.PartId == id);
        var part = snapshot.Parts.Single(p => p.Id == id);
        if (root is null || part.Placement?.Assisted == true)
            return PageAssistedPlan.Fail("単一ページに収まるパーツを選択してください。");
        var at = part.Placement is { } old ? old with { Assisted = true } :
            new FixedPlacement(Math.Max(0, root.Bounds.X - before.Paper.Margin),
                Math.Max(0, root.Bounds.Y - before.Paper.Margin), root.Bounds.Width, pageIndex, true);
        return Measure(snapshot, before, root, at, root.Bounds, [], arrange);
    }

    public static PageAssistedPlan Move(PageAssistedDrag drag, PaperRect desired, PageLayout before,
        Func<ProjectSnapshot, PaginatedLayoutResult> arrange)
    {
        var old = drag.Snapshot.Parts.Single(p => p.Id == drag.PartId).Placement!;
        if (Same(desired, drag.Root)) return new(old, before, [], null);
        if (!SameSize(desired, drag.Root))
            return PageAssistedPlan.Fail("移動中に寸法を変更できません。");
        var paper = before.Paper;
        var fixedParts = drag.Snapshot.Parts.Where(p => p.Placement?.PageIndex == drag.PageIndex)
            .ToDictionary(p => p.Id);
        var roots = before.Roots.Where(r => fixedParts.ContainsKey(r.PartId))
            .Select(r => new AssistRoot(r.PartId, r.Bounds, fixedParts[r.PartId].Placement!.Assisted)).ToArray();
        var area = new PaperRect(paper.Margin, paper.Margin, paper.Width - 2 * paper.Margin,
            paper.Height - 2 * paper.Margin);
        var suggestion = LocalLayoutAssist.Propose(area, roots, drag.PartId, desired,
            preserveExistingOverlaps: true);
        if (!suggestion.IsSuccess) return PageAssistedPlan.Fail(suggestion.Diagnostic!);
        var target = suggestion.Changes.SingleOrDefault(c => c.Id == drag.PartId)?.Bounds ?? drag.Root;
        var at = old with { X = Math.Max(0, target.X - paper.Margin), Y = Math.Max(0, target.Y - paper.Margin) };
        var moves = suggestion.Changes.Where(c => c.Id != drag.PartId)
            .Select(c => new AssistedMove(c.Id, Math.Max(0, c.Bounds.X - paper.Margin),
                Math.Max(0, c.Bounds.Y - paper.Margin))).ToImmutableArray();
        return Measure(drag.Snapshot, before, new(drag.PartId, drag.Root), at, target, moves, arrange);
    }

    private static PageAssistedPlan Measure(ProjectSnapshot snapshot, PageLayout before, PageRoot root,
        FixedPlacement at, PaperRect target, ImmutableArray<AssistedMove> moves,
        Func<ProjectSnapshot, PaginatedLayoutResult> arrange)
    {
        var proposed = DocumentSession.ProposeAssistedPlacement(snapshot, root.PartId, at, moves);
        var result = arrange(proposed);
        if (!result.IsSuccess || at.PageIndex >= result.Pages.Length)
            return PageAssistedPlan.Fail(result.Diagnostic ?? "配置先を再計測できません。");
        var page = result.Pages[at.PageIndex];
        var fixedIds = snapshot.Parts.Where(p => p.Placement?.PageIndex == at.PageIndex)
            .Select(p => p.Id).ToHashSet();
        var previous = before.Roots.Where(r => fixedIds.Contains(r.PartId))
            .ToDictionary(r => r.PartId, r => r.Bounds);
        var expected = new Dictionary<Guid, PaperRect>(previous) { [root.PartId] = target };
        foreach (var move in moves)
            expected[move.Id] = expected[move.Id] with { X = before.Paper.Margin + move.X,
                Y = before.Paper.Margin + move.Y };
        var actual = page.Roots.Where(r => expected.ContainsKey(r.PartId)).ToArray();
        if (actual.Length != expected.Count || !actual.Select(r => r.PartId).ToHashSet().SetEquals(expected.Keys))
            return PageAssistedPlan.Fail("固定パーツの構成が変化しました。");
        foreach (var item in actual)
        {
            if (!Same(item.Bounds, expected[item.PartId]))
                return PageAssistedPlan.Fail("再計測で予定外の位置または寸法変更が生じました。");
            if (item.PartId == root.PartId && actual.Any(other => other.PartId != item.PartId &&
                PageResizeDrag.Overlap(item.Bounds, other.Bounds) &&
                (!previous.TryGetValue(other.PartId, out var old) || !PageResizeDrag.Overlap(root.Bounds, old))))
                return PageAssistedPlan.Fail("固定パーツに新しい重なりが生じました。");
            if (moves.Any(m => m.Id == item.PartId) &&
                actual.Any(other => other.PartId != item.PartId && PageResizeDrag.Overlap(item.Bounds, other.Bounds)))
                return PageAssistedPlan.Fail("近傍の移動先に重なりが生じました。");
        }
        return new(at, page, moves, null);
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= 0.00001;
    private static bool SameSize(PaperRect a, PaperRect b) => Near(a.Width, b.Width) && Near(a.Height, b.Height);
    private static bool Same(PaperRect a, PaperRect b) => SameSize(a, b) && Near(a.X, b.X) && Near(a.Y, b.Y);
}

// A frozen same-page gesture. Keep the last successful preview on failure,
// but never commit that preview if the actual release position is invalid.
public sealed class PageAssistedDrag
{
    private readonly PageFreeDrag _geometry;
    private readonly FixedPlacement _original;
    public ProjectSnapshot Snapshot => _geometry.Snapshot;
    public Guid PartId => _geometry.PartId;
    public int PageIndex => _geometry.PageIndex;
    public PaperRect Root => _geometry.Root;
    public PaperRect Requested { get; private set; }
    public PageAssistedPlan Plan { get; private set; }
    public string? Diagnostic { get; private set; }
    public bool LastAttemptValid => Diagnostic is null;
    public bool Changed => Plan.Placement != _original || !Plan.Moves.IsEmpty;

    public PageAssistedDrag(ProjectSnapshot snapshot, PageLayout before, int pageIndex, PageRoot root, PaperPoint start)
    {
        _original = snapshot.Parts.Single(p => p.Id == root.PartId).Placement
            ?? throw new InvalidOperationException("補助配置を選択してください。");
        if (!_original.Assisted) throw new InvalidOperationException("補助配置を選択してください。");
        _geometry = new(snapshot, before.Paper, pageIndex, root, start);
        Requested = root.Bounds;
        Plan = new(_original, before, [], null);
    }

    public bool Move(PaperPoint point, Func<PaperRect, PageAssistedPlan> arrange)
    {
        if (!_geometry.Move(point)) return false;
        Requested = _geometry.Preview;
        var next = arrange(Requested);
        Diagnostic = next.IsSuccess ? null : next.Diagnostic ?? "配置候補を計測できません。";
        if (!next.IsSuccess) return false;
        Plan = next;
        return true;
    }
}
