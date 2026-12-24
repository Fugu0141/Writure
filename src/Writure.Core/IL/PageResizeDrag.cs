using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

public enum PageResizeHandle
{
    NorthWest, North, NorthEast, East, SouthEast, South, SouthWest, West
}

// A physical-page resize draft. Flowing roots keep their top-left anchor;
// fixed roots may resize from any edge. The caller validates and previews
// each candidate before it replaces the last accepted geometry.
public sealed class PageResizeDrag
{
    private const double MinimumWidth = 12;
    private const double MinimumHeight = 12;
    private const double MaximumWidth = 600;
    private const double MaximumHeight = 840;

    private readonly PaperRect _area;
    private readonly PaperPoint _start;
    private readonly PageResizeHandle _handle;
    private readonly FixedPlacement? _originalPlacement;

    public ProjectSnapshot Snapshot { get; }
    public Guid PartId { get; }
    public int PageIndex { get; }
    public PaperSize Paper { get; }
    public PaperRect Original { get; }
    public PaperRect Candidate { get; private set; }
    public bool IsFixed => _originalPlacement is not null;
    public bool Changed => !Same(Original, Candidate);
    public bool LastAttemptValid { get; private set; } = true;
    public string? Diagnostic { get; private set; }

    public PageResizeDrag(ProjectSnapshot snapshot, PaperSize paper, int pageIndex,
        PageRoot root, PaperPoint start, PageResizeHandle handle)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        paper.Validate();
        if (pageIndex < 0 || pageIndex >= FixedPlacement.MaxPageCount ||
            !Enum.IsDefined(handle) ||
            !new[] { root.Bounds.X, root.Bounds.Y, root.Bounds.Width, root.Bounds.Height, start.X, start.Y }.All(double.IsFinite) ||
            root.Bounds.Width <= 0 || root.Bounds.Height <= 0)
            throw new ArgumentException("リサイズ対象またはポインター座標が不正です。");

        var part = snapshot.Parts.SingleOrDefault(p => p.Id == root.PartId)
            ?? throw new ArgumentException("リサイズ対象のパーツがありません。");
        if (part.Placement is { } placement && placement.PageIndex != pageIndex)
            throw new InvalidOperationException("固定位置と表示ページが一致しません。");
        if (part.Placement is null && handle is not (PageResizeHandle.East or PageResizeHandle.South or PageResizeHandle.SouthEast))
            throw new ArgumentException("流し込みパーツは右辺・下辺からリサイズしてください。");

        Snapshot = snapshot;
        PartId = root.PartId;
        PageIndex = pageIndex;
        Paper = paper;
        Original = Candidate = root.Bounds;
        _originalPlacement = part.Placement;
        _start = start;
        _handle = handle;
        _area = new(paper.Margin, paper.Margin,
            paper.Width - 2 * paper.Margin, paper.Height - 2 * paper.Margin);
        if (!Inside(_area, root.Bounds))
            throw new ArgumentException("リサイズ対象が印刷可能域の外にあります。");
    }

    // A rejected pointer position leaves Candidate untouched. Returning to a
    // valid point clears the diagnostic and permits a normal commit.
    public bool Move(PaperPoint point, Func<PaperRect, string?> validate)
    {
        ArgumentNullException.ThrowIfNull(validate);
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new ArgumentException("ポインター座標が不正です。");

        var desired = Calculate(point);
        if (Same(desired, Candidate))
        {
            Diagnostic = null;
            LastAttemptValid = true;
            return false;
        }

        var diagnostic = validate(desired);
        if (diagnostic is not null)
        {
            Diagnostic = diagnostic;
            LastAttemptValid = false;
            return false;
        }

        Candidate = desired;
        Diagnostic = null;
        LastAttemptValid = true;
        return true;
    }

    public InstanceSize SizeFor(PaperRect bounds) => new(bounds.Width, bounds.Height);

    public FixedPlacement? PlacementFor(PaperRect bounds) => _originalPlacement is { } placement
        ? placement with
        {
            X = bounds.X - Paper.Margin,
            Y = bounds.Y - Paper.Margin,
            Width = bounds.Width
        }
        : null;

    // Validate actual measured bounds, not the pointer's requested size.
    // Text and adaptive templates can grow during measurement, and a shelf
    // reflow can change a root's anchor even when the request was in bounds.
    public string? ValidateMeasured(PageLayout before, PageLayout after, bool rejectNewCollisions)
    {
        if (before.Paper != Paper || after.Paper != Paper)
            return "変更前後の用紙が一致しません。";
        if (after.Roots.IsDefault)
            return "変更後の配置情報がありません。";
        var root = after.Roots.SingleOrDefault(r => r.PartId == PartId);
        if (root is null)
            return "変更後のパーツがこのページ内の単一領域に収まりません。";
        var actual = root.Bounds;
        if (!new[] { actual.X, actual.Y, actual.Width, actual.Height }.All(double.IsFinite) ||
            actual.Width <= 0 || actual.Height <= 0 || !Inside(_area, actual))
            return "再計測したパーツが印刷可能域の外にあります。";

        var west = _handle is PageResizeHandle.NorthWest or PageResizeHandle.West or PageResizeHandle.SouthWest;
        var north = _handle is PageResizeHandle.NorthWest or PageResizeHandle.North or PageResizeHandle.NorthEast;
        var originalX = west ? Original.X + Original.Width : Original.X;
        var actualX = west ? actual.X + actual.Width : actual.X;
        var originalY = north ? Original.Y + Original.Height : Original.Y;
        var actualY = north ? actual.Y + actual.Height : actual.Y;
        if (Math.Abs(actualX - originalX) > 0.00001 || Math.Abs(actualY - originalY) > 0.00001)
            return "再計測後にリサイズの基準辺を維持できません。";

        if (!rejectNewCollisions) return null;
        if (HasIncompleteRoots(before) || HasIncompleteRoots(after))
            return "このページには分割されたパーツがあるため、ILの衝突判定ができません。IL OFFで確認してください。";

        var existing = before.Roots.Where(r => r.PartId != PartId && Overlap(r.Bounds, Original))
            .Select(r => r.PartId).ToHashSet();
        if (after.Roots.Any(r => r.PartId != PartId && !existing.Contains(r.PartId) && Overlap(r.Bounds, actual)))
            return "再計測後に別のパーツとの新しい重なりが生じます。";
        return null;
    }

    internal static bool HasIncompleteRoots(PageLayout page)
    {
        if (page.Roots.IsDefault) return true;
        var complete = page.Roots.Select(r => r.PartId).ToHashSet();
        var drawn = page.Commands.IsDefault
            ? page.Lines.Select(line => line.PartId)
            : page.Commands.Select(command => command switch
            {
                DrawLine line => line.PartId,
                DrawImage image => image.PartId,
                DrawRectangle rectangle => rectangle.PartId,
                _ => Guid.Empty
            });
        return drawn.Any(id => !complete.Contains(id));
    }

    internal static bool Overlap(PaperRect a, PaperRect b) =>
        a.X < b.X + b.Width - 0.00001 && a.X + a.Width > b.X + 0.00001 &&
        a.Y < b.Y + b.Height - 0.00001 && a.Y + a.Height > b.Y + 0.00001;

    private PaperRect Calculate(PaperPoint point)
    {
        var dx = point.X - _start.X;
        var dy = point.Y - _start.Y;
        var left = Original.X;
        var right = Original.X + Original.Width;
        var top = Original.Y;
        var bottom = Original.Y + Original.Height;
        if (_handle is PageResizeHandle.NorthWest or PageResizeHandle.West or PageResizeHandle.SouthWest)
            left += dx;
        if (_handle is PageResizeHandle.NorthEast or PageResizeHandle.East or PageResizeHandle.SouthEast)
            right += dx;
        if (_handle is PageResizeHandle.NorthWest or PageResizeHandle.North or PageResizeHandle.NorthEast)
            top += dy;
        if (_handle is PageResizeHandle.SouthWest or PageResizeHandle.South or PageResizeHandle.SouthEast)
            bottom += dy;
        var west = _handle is PageResizeHandle.NorthWest or PageResizeHandle.West or PageResizeHandle.SouthWest;
        var east = _handle is PageResizeHandle.NorthEast or PageResizeHandle.East or PageResizeHandle.SouthEast;
        var north = _handle is PageResizeHandle.NorthWest or PageResizeHandle.North or PageResizeHandle.NorthEast;
        var south = _handle is PageResizeHandle.SouthWest or PageResizeHandle.South or PageResizeHandle.SouthEast;

        var minWidth = Math.Min(MinimumWidth, Original.Width);
        var maxWidth = Math.Max(minWidth, Math.Min(MaximumWidth, _area.Width));
        if (west)
        {
            var minLeft = Math.Max(_area.X, right - maxWidth);
            var maxLeft = Math.Min(right - minWidth, _area.X + _area.Width);
            left = Math.Clamp(left, minLeft, maxLeft);
        }
        else if (east)
        {
            var minRight = Math.Max(left + minWidth, _area.X);
            var maxRight = Math.Min(left + maxWidth, _area.X + _area.Width);
            right = Math.Clamp(right, minRight, maxRight);
        }

        var minHeight = Math.Min(MinimumHeight, Original.Height);
        var maxHeight = Math.Max(minHeight, Math.Min(MaximumHeight, _area.Height));
        if (north)
        {
            var minTop = Math.Max(_area.Y, bottom - maxHeight);
            var maxTop = Math.Min(bottom - minHeight, _area.Y + _area.Height);
            top = Math.Clamp(top, minTop, maxTop);
        }
        else if (south)
        {
            var minBottom = Math.Max(top + minHeight, _area.Y);
            var maxBottom = Math.Min(top + maxHeight, _area.Y + _area.Height);
            bottom = Math.Clamp(bottom, minBottom, maxBottom);
        }

        return new(left, top, right - left, bottom - top);
    }

    private static bool Inside(PaperRect area, PaperRect value) =>
        value.X >= area.X - 0.00001 && value.Y >= area.Y - 0.00001 &&
        value.X + value.Width <= area.X + area.Width + 0.00001 &&
        value.Y + value.Height <= area.Y + area.Height + 0.00001;

    private static bool Same(PaperRect a, PaperRect b) =>
        Math.Abs(a.X - b.X) < 0.00001 && Math.Abs(a.Y - b.Y) < 0.00001 &&
        Math.Abs(a.Width - b.Width) < 0.00001 && Math.Abs(a.Height - b.Height) < 0.00001;
}
