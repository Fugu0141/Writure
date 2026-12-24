using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

// A frozen drag in physical points. Preserve the measured width/height and
// the grab offset; only the existing FixedPlacement is persisted.
public sealed class PageFreeDrag
{
    public ProjectSnapshot Snapshot { get; }
    public Guid PartId { get; }
    public PaperSize Paper { get; }
    public int PageIndex { get; }
    public PaperRect Root { get; }
    public FixedPlacement Candidate { get; private set; }
    private readonly PaperPoint _start;
    private readonly FixedPlacement? _original;
    private bool _moved;
    public bool Changed => _moved && Candidate != _original &&
        (Math.Abs(Candidate.X - (Root.X - Paper.Margin)) > 0.001 ||
         Math.Abs(Candidate.Y - (Root.Y - Paper.Margin)) > 0.001);

    public PageFreeDrag(ProjectSnapshot snapshot, PaperSize paper, int pageIndex, PageRoot root, PaperPoint start)
    {
        paper.Validate();
        if (pageIndex < 0 || pageIndex >= FixedPlacement.MaxPageCount ||
            !new[] { root.Bounds.X, root.Bounds.Y, root.Bounds.Width, root.Bounds.Height, start.X, start.Y }.All(double.IsFinite) ||
            root.Bounds.Width <= 0 || root.Bounds.Height <= 0 ||
            root.Bounds.Width > paper.Width - 2 * paper.Margin + 0.00001 ||
            root.Bounds.Height > FreePlacement.PageHeight(paper) + 0.00001)
            throw new ArgumentException("自由配置できない占有領域です。");
        Snapshot = snapshot; PartId = root.PartId; Paper = paper; PageIndex = pageIndex;
        Root = root.Bounds; _start = start;
        _original = snapshot.Parts.Single(p => p.Id == PartId).Placement;
        if (_original is not null && _original.PageIndex != pageIndex)
            throw new InvalidOperationException("固定位置と表示ページが一致しません。");
        Candidate = _original ?? new(Math.Max(0, Root.X - paper.Margin), Math.Max(0, Root.Y - paper.Margin), Root.Width, pageIndex);
    }

    public bool Move(PaperPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) throw new ArgumentException("Invalid pointer.");
        var dx = point.X - _start.X; var dy = point.Y - _start.Y;
        if (!_moved && Math.Abs(dx) <= 3 && Math.Abs(dy) <= 3) return false;
        _moved = true;
        var x = Root.X - Paper.Margin + dx;
        var y = Root.Y - Paper.Margin + dy;
        var width = Math.Min(Root.Width, Paper.Width - 2 * Paper.Margin);
        // Unlike the continuous editor, the physical page knows actual height.
        var next = new FixedPlacement(Math.Clamp(x, 0, Math.Max(0, Paper.Width - 2 * Paper.Margin - width)),
            Math.Clamp(y, 0, Math.Max(0, FreePlacement.PageHeight(Paper) - Root.Height)), width, PageIndex, _original?.Assisted == true);
        if (Candidate == next) return false;
        Candidate = next;
        return true;
    }

    public PaperRect Preview => new(Paper.Margin + Candidate.X, Paper.Margin + Candidate.Y, Candidate.Width, Root.Height);
}
