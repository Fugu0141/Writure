namespace Writure.Core.Layout;

// Reserved rectangles come from a separate real measurement of explicitly
// Assisted fixed parts. Legacy Free overlays never enter this map.
internal readonly record struct FlowSpan(double X, double Width);

internal sealed class FlowObstacleMap(PaperSize paper, IReadOnlyDictionary<int, PaperRect[]> pages)
{
    public const double Gap = 6;
    private const double Epsilon = 0.00001;
    private double Left => paper.Margin;
    private double Right => paper.Width - paper.Margin;

    public bool HasPage(int page) => pages.ContainsKey(page);

    // Return the horizontal intervals clear for the entire requested height.
    public IReadOnlyList<FlowSpan> Spans(int page, double y, double height)
    {
        var occupied = Active(page, y, height).OrderBy(r => r.X);
        var result = new List<FlowSpan>();
        var x = Left;
        foreach (var r in occupied)
        {
            var start = Math.Max(Left, r.X - Gap);
            var end = Math.Min(Right, r.X + r.Width + Gap);
            if (start > x + Epsilon) result.Add(new(x, start - x));
            x = Math.Max(x, end);
        }
        if (x < Right - Epsilon) result.Add(new(x, Right - x));
        return result;
    }

    public bool IsClear(int page, PaperRect rect) =>
        Spans(page, rect.Y, rect.Height).Any(s => rect.X >= s.X - Epsilon &&
            rect.X + rect.Width <= s.X + s.Width + Epsilon);

    // Nothing can become wider until at least one active obstacle ends.
    public double? NextOpenY(int page, double y, double height) =>
        Active(page, y, height).Select(r => (double?)(r.Y + r.Height + Gap)).Min();

    private IEnumerable<PaperRect> Active(int page, double y, double height) =>
        pages.TryGetValue(page, out var roots)
            ? roots.Where(r => y < r.Y + r.Height + Gap - Epsilon &&
                y + height > r.Y - Gap + Epsilon)
            : [];
}
