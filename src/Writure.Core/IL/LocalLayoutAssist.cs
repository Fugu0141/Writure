using System.Collections.Immutable;
using Writure.Core.Layout;

namespace Writure.Core.IL;

// All rectangles share one physical page's coordinate system. Immovable
// rectangles include explicit fixed placements and incomplete page fragments.
public sealed record AssistRoot(Guid Id, PaperRect Bounds, bool Movable = true);
public sealed record AssistChange(Guid Id, PaperRect Bounds);
public sealed record AssistResult(ImmutableArray<AssistChange> Changes, string? Diagnostic)
{
    public bool IsSuccess => Diagnostic is null;
}

public sealed record AssistOptions(double Gap = 6, double SnapDistance = 8,
    double Neighborhood = 96, double MaxTravel = 144, int MaxNeighbors = 4);

// No model, UI, or global packing dependency. Returned changes are a
// proposal only; callers must remeasure and validate the entire transaction.
public static class LocalLayoutAssist
{
    private const double Epsilon = 0.00001;

    public static AssistResult Propose(PaperRect area, IReadOnlyList<AssistRoot> roots,
        Guid targetId, PaperRect desired, AssistOptions? options = null, bool enabled = true,
        bool preserveExistingOverlaps = false)
    {
        var opt = options ?? new();
        if (!Valid(area) || !Valid(desired) || opt.MaxNeighbors is < 0 or > 16 ||
            !new[] { opt.Gap, opt.SnapDistance, opt.Neighborhood, opt.MaxTravel }
                .All(v => double.IsFinite(v) && v >= 0) ||
            roots.Any(r => r.Id == Guid.Empty || !Valid(r.Bounds) || !Inside(area, r.Bounds)) ||
            roots.Select(r => r.Id).Distinct().Count() != roots.Count)
            throw new ArgumentException("配置候補の入力が不正です。");
        var target = roots.SingleOrDefault(r => r.Id == targetId)
            ?? throw new ArgumentException("操作対象がありません。");
        AssistResult Fail(string why) => new([], why);
        if (!Inside(area, desired)) return Fail("希望位置が印刷可能域の外です。");
        if (Same(target.Bounds, desired)) return new([], null);
        if (!enabled) return new([new(targetId, desired)], null);
        if (!target.Movable) return Fail("固定されたパーツは自動整列できません。");

        var others = roots.Where(r => r.Id != targetId).ToArray();
        var resizing = !SameDimensions(target.Bounds, desired);
        // During resizing keep the chosen anchor. Moving an edge is the user's
        // decision; only a pure move may snap to nearby edges.
        var proposals = resizing ? new[] { desired } : SnapCandidates(area, desired, others, opt);
        foreach (var candidate in proposals)
        {
            var map = others.ToDictionary(r => r.Id, r => r.Bounds);
            map.Add(targetId, candidate);
            var blocked = others.Where(r => Overlap(candidate, r.Bounds) &&
                    (!preserveExistingOverlaps || !Overlap(target.Bounds, r.Bounds)))
                .OrderBy(r => Separation(target.Bounds, r.Bounds))
                .ThenBy(r => r.Bounds.Y).ThenBy(r => r.Bounds.X).ThenBy(r => r.Id).ToArray();
            if (blocked.Length > opt.MaxNeighbors ||
                blocked.Any(r => !r.Movable || Separation(target.Bounds, r.Bounds) > opt.Neighborhood))
                continue;

            var valid = true;
            foreach (var root in blocked)
            {
                // No cascading movement. Keep all other original/accepted
                // rectangles as obstacles, even those awaiting a move.
                var next = FindRetreat(area, root.Bounds, candidate,
                    map.Where(p => p.Key != root.Id).Select(p => p.Value), opt);
                if (next is not PaperRect rect) { valid = false; break; }
                map[root.Id] = rect;
            }
            if (!valid) continue;

            var shrinking = desired.Width < target.Bounds.Width - Epsilon ||
                desired.Height < target.Bounds.Height - Epsilon;
            if (shrinking && blocked.Length < opt.MaxNeighbors)
                FillNewGap(area, target.Bounds, candidate, others, map, targetId, opt, blocked.Length);

            var changes = roots.Where(r => !Same(r.Bounds, map[r.Id]))
                .Select(r => new AssistChange(r.Id, map[r.Id])).ToImmutableArray();
            return new(changes, null);
        }
        return Fail("近傍だけでは安全に配置できません。");
    }

    private static PaperRect[] SnapCandidates(PaperRect area, PaperRect desired,
        AssistRoot[] others, AssistOptions opt)
    {
        var xs = new List<double> { area.X, Right(area) - desired.Width };
        var ys = new List<double> { area.Y, Bottom(area) - desired.Height };
        foreach (var root in others.Where(r => Separation(r.Bounds, desired) <= opt.SnapDistance + opt.Gap))
        {
            var r = root.Bounds;
            xs.AddRange([r.X, Right(r) - desired.Width, Right(r) + opt.Gap, r.X - opt.Gap - desired.Width]);
            ys.AddRange([r.Y, Bottom(r) - desired.Height, Bottom(r) + opt.Gap, r.Y - opt.Gap - desired.Height]);
        }
        // One candidate per nearby coordinate combination, with the untouched
        // desired location as fallback. Prefer more aligned axes, then distance.
        var nearX = xs.Where(x => Math.Abs(x - desired.X) <= opt.SnapDistance).Distinct()
            .OrderBy(x => Math.Abs(x - desired.X)).ThenBy(x => x).Take(8).ToArray();
        var nearY = ys.Where(y => Math.Abs(y - desired.Y) <= opt.SnapDistance).Distinct()
            .OrderBy(y => Math.Abs(y - desired.Y)).ThenBy(y => y).Take(8).ToArray();
        var snapped = (from x in nearX.Append(desired.X).Distinct()
                       from y in nearY.Append(desired.Y).Distinct()
                       let r = desired with { X = x, Y = y }
                       where Inside(area, r) && !Same(r, desired)
                       orderby -(nearX.Contains(x) ? 1 : 0) - (nearY.Contains(y) ? 1 : 0), Travel(desired, r), y, x
                       select r).ToList();
        snapped.Add(desired);
        return snapped.ToArray();
    }

    private static PaperRect? FindRetreat(PaperRect area, PaperRect original,
        PaperRect target, IEnumerable<PaperRect> obstacles, AssistOptions opt)
    {
        var occupied = obstacles.ToArray();
        var candidates = new[]
        {
            original with { X = Right(target) + opt.Gap },
            original with { X = target.X - opt.Gap - original.Width },
            original with { Y = Bottom(target) + opt.Gap },
            original with { Y = target.Y - opt.Gap - original.Height },
            original with { X = Right(target) + opt.Gap, Y = target.Y },
            original with { X = target.X, Y = Bottom(target) + opt.Gap }
        };
        return candidates.Where(r => Travel(original, r) <= opt.MaxTravel &&
                Inside(area, r) && occupied.All(o => !Overlap(o, r)))
            .OrderBy(r => Travel(original, r)).ThenBy(r => r.Y).ThenBy(r => r.X)
            .Select(r => (PaperRect?)r).FirstOrDefault();
    }

    private static void FillNewGap(PaperRect area, PaperRect before, PaperRect after,
        AssistRoot[] others, Dictionary<Guid, PaperRect> map, Guid targetId,
        AssistOptions opt, int alreadyMoved)
    {
        // Move at most one nearby, not-yet-moved neighbor per operation.
        // Only newly opened space is eligible, not an arbitrary empty region.
        if (alreadyMoved >= opt.MaxNeighbors) return;
        var candidates = new List<(Guid Id, PaperRect Old, PaperRect Next)>();
        foreach (var root in others.Where(r => r.Movable && Same(r.Bounds, map[r.Id]) &&
                     Separation(before, r.Bounds) <= opt.Neighborhood))
        {
            var r = root.Bounds;
            // A resize may release any of the four edges, depending on the
            // user's handle. Only an edge moved inward opens a new strip.
            // Do not pull a root already overlapping the original target.
            if (Overlap(before, r)) continue;
            if (Right(after) < Right(before) - Epsilon)
                Consider(r with { X = Right(after) + opt.Gap, Y = after.Y });
            if (after.X > before.X + Epsilon)
                Consider(r with { X = after.X - opt.Gap - r.Width, Y = after.Y });
            if (Bottom(after) < Bottom(before) - Epsilon)
                Consider(r with { X = after.X, Y = Bottom(after) + opt.Gap });
            if (after.Y > before.Y + Epsilon)
                Consider(r with { X = after.X, Y = after.Y - opt.Gap - r.Height });

            void Consider(PaperRect next)
            {
                if (!Inside(area, next) || Travel(r, next) > opt.MaxTravel ||
                    !Overlap(before, next) || Overlap(after, next) ||
                    map.Any(p => p.Key != root.Id && p.Key != targetId && Overlap(p.Value, next))) return;
                candidates.Add((root.Id, r, next));
            }
        }
        var best = candidates.OrderBy(c => Travel(c.Old, c.Next)).ThenBy(c => c.Next.Y)
            .ThenBy(c => c.Next.X).ThenBy(c => c.Id).FirstOrDefault();
        if (best.Id != Guid.Empty) map[best.Id] = best.Next;
    }

    private static double Right(PaperRect r) => r.X + r.Width;
    private static double Bottom(PaperRect r) => r.Y + r.Height;
    private static bool Valid(PaperRect r) =>
        new[] { r.X, r.Y, r.Width, r.Height, Right(r), Bottom(r) }.All(double.IsFinite) &&
        r.Width > 0 && r.Height > 0;
    private static bool Inside(PaperRect area, PaperRect r) => r.X >= area.X - Epsilon &&
        r.Y >= area.Y - Epsilon && Right(r) <= Right(area) + Epsilon && Bottom(r) <= Bottom(area) + Epsilon;
    private static bool Overlap(PaperRect a, PaperRect b) => a.X < Right(b) - Epsilon &&
        Right(a) > b.X + Epsilon && a.Y < Bottom(b) - Epsilon && Bottom(a) > b.Y + Epsilon;
    private static bool SameDimensions(PaperRect a, PaperRect b) =>
        Math.Abs(a.Width - b.Width) <= Epsilon && Math.Abs(a.Height - b.Height) <= Epsilon;
    private static bool Same(PaperRect a, PaperRect b) => SameDimensions(a, b) && Travel(a, b) <= Epsilon;
    private static double Travel(PaperRect a, PaperRect b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
    private static double Separation(PaperRect a, PaperRect b) =>
        Math.Max(0, Math.Max(a.X - Right(b), b.X - Right(a))) +
        Math.Max(0, Math.Max(a.Y - Bottom(b), b.Y - Bottom(a)));
}
