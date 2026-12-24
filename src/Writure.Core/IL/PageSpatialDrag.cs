using System.Collections.Immutable;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

// Transient rectangular path adapter. Layout callback is pure with respect to
// the document; rendering and session commit remain separate responsibilities.
public sealed class PageSpatialDrag
{
    private readonly ImmutableArray<Guid> _original;
    private readonly ImmutableArray<Guid> _group;
    private readonly Dictionary<Guid, PaperRect> _dimensions;
    private PaperPoint _last;
    public ProjectSnapshot Snapshot { get; }
    public Guid DraggedId { get; }
    public ImmutableArray<Guid> Order { get; private set; }
    public PageLayout Preview { get; private set; }
    public bool Changed => !_original.SequenceEqual(Order);

    public static ImmutableArray<Guid> Group(ProjectSnapshot snapshot, PageLayout page, Guid id)
    {
        if (!snapshot.SpatialFlow || page.Roots.IsDefaultOrEmpty) return [];
        var roots = page.Roots.Select(r => r.PartId).ToHashSet();
        var flow = snapshot.Parts.Where(p => p.Placement is null).Select(p => p.Id).ToImmutableArray();
        var at = flow.IndexOf(id);
        if (at < 0 || !roots.Contains(id)) return [];
        var first = at; var last = at;
        while (first > 0 && roots.Contains(flow[first - 1])) first--;
        while (last + 1 < flow.Length && roots.Contains(flow[last + 1])) last++;
        return flow.Skip(first).Take(last - first + 1).ToImmutableArray();
    }

    public PageSpatialDrag(ProjectSnapshot snapshot, PageLayout page, Guid id, PaperPoint start)
    {
        if (!double.IsFinite(start.X) || !double.IsFinite(start.Y)) throw new ArgumentException("Invalid pointer.");
        _group = Group(snapshot, page, id);
        if (_group.Length < 2) throw new ArgumentException("移動対象となる連続パーツがありません。");
        Snapshot = snapshot; DraggedId = id; Preview = page; _last = start;
        _original = Order = snapshot.Parts.Where(p => p.Placement is null).Select(p => p.Id).ToImmutableArray();
        _dimensions = page.Roots.Where(r => _group.Contains(r.PartId)).ToDictionary(r => r.PartId, r => r.Bounds);
    }

    // Liang-Barsky slab intersection. No hit if the segment starts inside a
    // target: after a reflow it must leave and enter again to swap it again.
    private static double? Entry(PaperRect r, PaperPoint a, PaperPoint b)
    {
        if (a.X >= r.X && a.X <= r.X + r.Width && a.Y >= r.Y && a.Y <= r.Y + r.Height) return null;
        var lo = 0d; var hi = 1d;
        bool Slab(double start, double delta, double min, double max)
        {
            if (Math.Abs(delta) < 1e-9) return start >= min && start <= max;
            var x = (min - start) / delta; var y = (max - start) / delta;
            lo = Math.Max(lo, Math.Min(x, y)); hi = Math.Min(hi, Math.Max(x, y));
            return lo <= hi;
        }
        return Slab(a.X, b.X - a.X, r.X, r.X + r.Width) &&
            Slab(a.Y, b.Y - a.Y, r.Y, r.Y + r.Height) ? lo : null;
    }

    public bool Move(PaperPoint end, Func<ImmutableArray<Guid>, PageLayout?> arrange)
    {
        if (!double.IsFinite(end.X) || !double.IsFinite(end.Y)) throw new ArgumentException("Invalid pointer.");
        var start = _last; _last = end;
        if (Math.Abs(end.X - start.X) + Math.Abs(end.Y - start.Y) < 0.01) return false;
        var visited = new HashSet<Guid> { DraggedId };
        var changed = false;
        // Each target may be crossed at most once per pointer event. Recompute
        // the rectangles after every exchange, never use stale row geometry.
        while (visited.Count < _group.Length)
        {
            var hit = Preview.Roots.Where(r => _group.Contains(r.PartId) && !visited.Contains(r.PartId))
                .Select(r => (Root: r, T: Entry(r.Bounds, start, end)))
                .Where(r => r.T.HasValue).OrderBy(r => r.T).FirstOrDefault();
            if (hit.Root is null) break;
            visited.Add(hit.Root.PartId);
            var t = hit.T!.Value;
            start = new(start.X + (end.X - start.X) * t, start.Y + (end.Y - start.Y) * t);
            var a = Order.IndexOf(DraggedId); var b = Order.IndexOf(hit.Root.PartId);
            var candidate = Order.SetItem(a, hit.Root.PartId).SetItem(b, DraggedId);
            var page = arrange(candidate);
            if (page is null || page.Roots.IsDefaultOrEmpty) continue;
            var actual = page.Roots.Where(r => _group.Contains(r.PartId)).ToDictionary(r => r.PartId, r => r.Bounds);
            if (actual.Count != _group.Length || actual.Any(p =>
                Math.Abs(p.Value.Width - _dimensions[p.Key].Width) > 0.00001 ||
                Math.Abs(p.Value.Height - _dimensions[p.Key].Height) > 0.00001)) continue;
            Order = candidate; Preview = page; changed = true;
        }
        return changed;
    }
}
