using System.Collections.Immutable;
using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

public readonly record struct PageFlowBlock(Guid Id, int Index, double Top, double Bottom);

// Conservative physical-page IL adapter. Only contiguous, fully drawn parts
// with both boundaries on this page are eligible. Invisible inputs and split
// parts are barriers, not guessed geometry. The existing FlowDrag owns order.
public sealed class PageFlowDrag
{
    private readonly ImmutableArray<Guid> _original;
    private readonly ImmutableArray<PageFlowBlock> _blocks;
    private readonly Dictionary<Guid, double> _heights;
    private readonly FlowDrag _drag;
    public ProjectSnapshot Snapshot { get; }
    public Guid DraggedId => _drag.DraggedId;
    public ImmutableArray<Guid> Order => _original.Take(_blocks[0].Index).Concat(_drag.Order)
        .Concat(_original.Skip(_blocks[0].Index + _blocks.Length)).ToImmutableArray();
    public bool Changed => !_original.SequenceEqual(Order);
    public double Top => _blocks[0].Top;
    public double Bottom => _blocks[^1].Bottom;

    public static ImmutableArray<PageFlowBlock> Blocks(ProjectSnapshot snapshot,
        PageLayout page, PagePartIndex index, int pageIndex)
    {
        if (page.FlowGaps.IsDefaultOrEmpty) return [];
        var flow = snapshot.Parts.Where(p => p.Placement is null).ToArray();
        var result = ImmutableArray.CreateBuilder<PageFlowBlock>();
        for (var i = 0; i < flow.Length; i++)
        {
            Guid? previous = i == 0 ? null : flow[i - 1].Id;
            var start = page.FlowGaps.FirstOrDefault(g => g.After == previous);
            var end = page.FlowGaps.FirstOrDefault(g => g.After == flow[i].Id);
            var pages = index.PagesForPart(flow[i].Id);
            if (start is null || end is null || pages.Length != 1 || pages[0] != pageIndex ||
                !double.IsFinite(start.Y) || !double.IsFinite(end.Y) || end.Y <= start.Y) continue;
            result.Add(new(flow[i].Id, i, start.Y, end.Y));
        }
        return result.ToImmutable();
    }

    public PageFlowDrag(ProjectSnapshot snapshot, ImmutableArray<PageFlowBlock> blocks, Guid id, double startY)
    {
        Snapshot = snapshot;
        _original = snapshot.Parts.Where(p => p.Placement is null).Select(p => p.Id).ToImmutableArray();
        var at = -1;
        for (var i = 0; i < blocks.Length; i++) if (blocks[i].Id == id) { at = i; break; }
        if (at < 0) throw new ArgumentException("紙面の移動対象がありません。");
        var first = at; var last = at;
        while (first > 0 && Adjacent(blocks[first - 1], blocks[first])) first--;
        while (last + 1 < blocks.Length && Adjacent(blocks[last], blocks[last + 1])) last++;
        _blocks = blocks.Skip(first).Take(last - first + 1).ToImmutableArray();
        if (_blocks.Length < 2 || _blocks.Any(b => b.Index < 0 || b.Index >= _original.Length ||
            _original[b.Index] != b.Id || !double.IsFinite(b.Top) || !double.IsFinite(b.Bottom) || b.Bottom <= b.Top))
            throw new ArgumentException("同じページに連続する移動先がありません。");
        _heights = _blocks.ToDictionary(b => b.Id, b => b.Bottom - b.Top);
        _drag = new FlowDrag(snapshot.Revision, _blocks.Select(b => b.Id).ToImmutableArray(), id, startY);
    }

    private static bool Adjacent(PageFlowBlock a, PageFlowBlock b) =>
        b.Index == a.Index + 1 && Math.Abs(a.Bottom - b.Top) < 0.001;

    public static bool CanMove(ImmutableArray<PageFlowBlock> blocks, int i) =>
        i >= 0 && i < blocks.Length &&
        ((i > 0 && Adjacent(blocks[i - 1], blocks[i])) ||
         (i + 1 < blocks.Length && Adjacent(blocks[i], blocks[i + 1])));

    public ImmutableArray<PageFlowBlock> Preview()
    {
        var y = Top;
        var result = ImmutableArray.CreateBuilder<PageFlowBlock>();
        foreach (var id in _drag.Order)
        {
            var bottom = y + _heights[id];
            result.Add(new(id, _blocks[0].Index + result.Count, y, bottom));
            y = bottom;
        }
        return result.ToImmutable();
    }

    public bool Move(double y) => _drag.Move(y, Preview().Select(b =>
        new FlowCenter(b.Id, (b.Top + b.Bottom) / 2)).ToArray());
}
