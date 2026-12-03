using Writure.Core.Layout;
using Writure.Core.Model;

namespace Writure.Core.IL;

public static class FreePlacement
{
    // Keep the root's horizontal extent and its top inside the printable area.
    // Actual text height is checked by publication; it is never silently clipped.
    public static FixedPlacement Clamp(PaperSize paper, double x, double y, double width)
    {
        paper.Validate();
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || width <= 0)
            throw new ArgumentException("Invalid free placement.");
        var availableWidth = paper.Width - 2 * paper.Margin;
        var availableHeight = paper.Height - 2 * paper.Margin;
        width = Math.Min(width, availableWidth);
        return new(Math.Clamp(x, 0, availableWidth - width),
            Math.Clamp(y, 0, Math.Max(0, availableHeight - 24)), width);
    }
}
