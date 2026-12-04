using System.Collections.Immutable;

namespace Writure.Core.IL;

// UI coordinates are arbitrary consistent vertical units. Core owns only the
// transient permutation; no edit is made until the caller commits the result.
public readonly record struct FlowCenter(Guid Id, double Y);

public sealed class FlowDrag
{
    public long Revision { get; }
    public Guid DraggedId { get; }
    public ImmutableArray<Guid> Order { get; private set; }
    private double _lastY;

    public FlowDrag(long revision, ImmutableArray<Guid> order, Guid draggedId, double startY)
    {
        if (order.IsDefaultOrEmpty || order.Distinct().Count() != order.Length ||
            !order.Contains(draggedId) || !double.IsFinite(startY))
            throw new ArgumentException("Invalid drag start.");
        Revision = revision;
        Order = order;
        DraggedId = draggedId;
        _lastY = startY;
    }

    public bool Move(double y, IReadOnlyList<FlowCenter> centers, double hysteresis = 4)
    {
        if (!double.IsFinite(y) || !double.IsFinite(hysteresis) || hysteresis < 0 ||
            centers.Count != Order.Length || !centers.Select(c => c.Id).SequenceEqual(Order) ||
            centers.Any(c => !double.IsFinite(c.Y)))
            throw new ArgumentException("Invalid flow geometry.");
        for (var i = 1; i < centers.Count; i++)
            if (centers[i].Y < centers[i - 1].Y)
                throw new ArgumentException("Flow centers must be in visual order.");

        var old = Order.IndexOf(DraggedId);
        var target = old;
        if (y > _lastY)
            while (target + 1 < centers.Count && y > centers[target + 1].Y + hysteresis) target++;
        else if (y < _lastY)
            while (target > 0 && y < centers[target - 1].Y - hysteresis) target--;
        _lastY = y;
        if (target == old) return false;
        Order = Order.RemoveAt(old).Insert(target, DraggedId);
        return true;
    }
}
