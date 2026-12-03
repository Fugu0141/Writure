using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

public static class FreePlacement
{
    // Keep the root's horizontal extent and its top inside the printable area.
    // Actual text height is checked by publication; it is never silently clipped.
    public static FixedPlacement Clamp(PaperSize paper, double x, double y, double width, int pageIndex = 0)
    {
        paper.Validate();
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || width <= 0 ||
            pageIndex < 0 || pageIndex >= FixedPlacement.MaxPageCount)
            throw new ArgumentException("Invalid free placement.");
        var availableWidth = paper.Width - 2 * paper.Margin;
        var availableHeight = paper.Height - 2 * paper.Margin;
        width = Math.Min(width, availableWidth);
        return new(Math.Clamp(x, 0, availableWidth - width),
            Math.Clamp(y, 0, Math.Max(0, availableHeight - 24)), width, pageIndex);
    }

    public static double PageHeight(PaperSize paper)
    {
        paper.Validate();
        return paper.Height - 2 * paper.Margin;
    }

    // The continuous editor uses consecutive printable-height bands for fixed
    // coordinates. These bands are not native text line-break measurements.
    public static double SurfaceY(PaperSize paper, FixedPlacement placement)
    {
        placement.Validate();
        return placement.PageIndex * PageHeight(paper) + placement.Y;
    }

    public static FixedPlacement FromSurface(PaperSize paper, double x, double surfaceY, double width)
    {
        var height = PageHeight(paper);
        if (!double.IsFinite(surfaceY)) throw new ArgumentException("Invalid surface position.");
        var position = Math.Max(0, surfaceY);
        var page = (int)Math.Min(FixedPlacement.MaxPageCount - 1, Math.Floor(position / height));
        return Clamp(paper, x, position - page * height, width, page);
    }
}
