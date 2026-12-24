namespace Writure.Core.Layout;

public readonly record struct PaperRect(double X, double Y, double Width, double Height);
public sealed record PageInputRegion(PaperRect Bounds, TextStyle Style, int SourceStart, int SourceEnd)
{
    // All visible lines of this logical input on the specified page. The
    // region is a projection only; it never becomes a stored text fragment.
    public static PageInputRegion? Find(PageLayout page, ITextMeasurer measurer, Guid partId, Guid? fieldId)
    {
        // Until region-aware editing is connected, use whole-source fallback.
        if (!page.LinkedFragments.IsDefaultOrEmpty && page.LinkedFragments.Any(f => f.PartId == partId))
            return null;
        var lines = page.Lines.Where(l => l.PartId == partId && l.Source is { } source &&
            source.FieldId == fieldId && l.InputWidth is > 0).ToArray();
        if (lines.Length == 0) return null;
        var left = double.PositiveInfinity; var top = double.PositiveInfinity;
        var right = double.NegativeInfinity; var bottom = double.NegativeInfinity;
        var start = int.MaxValue; var end = 0;
        double? firstX = null, firstWidth = null, previousY = null, previousStep = null;
        foreach (var line in lines)
        {
            var extent = measurer.Measure(line.Text, line.Style);
            var metrics = measurer.GetMetrics(line.Style);
            var x = line.X + Math.Min(0, extent.Left);
            // A native rectangular editor cannot accurately represent a
            // paragraph that goes around a figure. Use whole-input fallback
            // instead of pretending the union rectangle is a text field.
            var width = line.InputWidth!.Value;
            var y = line.Baseline - metrics.AboveBaseline;
            if (fieldId is null && firstX is double anchor &&
                (Math.Abs(anchor - x) > 0.00001 || Math.Abs(firstWidth!.Value - width) > 0.00001 ||
                 Math.Abs(previousY!.Value + previousStep!.Value - y) > 0.00001))
                return null;
            firstX ??= x;
            firstWidth ??= width;
            previousY = y;
            previousStep = metrics.AboveBaseline + metrics.BelowBaseline + metrics.Leading;
            left = Math.Min(left, x);
            right = Math.Max(right, x + line.InputWidth!.Value);
            top = Math.Min(top, line.Baseline - metrics.AboveBaseline);
            bottom = Math.Max(bottom, line.Baseline + metrics.BelowBaseline);
            start = Math.Min(start, line.Source!.Start);
            var offsets = line.Source.CaretOffsets;
            end = Math.Max(end, offsets.IsDefaultOrEmpty ? line.Source.Start : offsets[^1]);
        }
        if (!new[] { left, top, right, bottom }.All(double.IsFinite)) return null;
        left = Math.Clamp(left, 0, page.Paper.Width);
        right = Math.Clamp(right, 0, page.Paper.Width);
        top = Math.Clamp(top, 0, page.Paper.Height);
        bottom = Math.Clamp(bottom, 0, page.Paper.Height);
        return right > left && bottom > top
            ? new(new(left, top, right - left, bottom - top), lines[0].Style, start, end) : null;
    }
}

// Same centered Uniform mapping for hit testing and overlay placement.
// Scale includes the preview raster's rounded pixel dimensions.
public readonly record struct PageImageTransform(double OffsetX, double OffsetY, double Scale)
{
    public static PageImageTransform? Create(double viewWidth, double viewHeight,
        double pixelWidth, double pixelHeight, double pixelsPerPoint)
    {
        if (!new[] { viewWidth, viewHeight, pixelWidth, pixelHeight, pixelsPerPoint }
            .All(v => double.IsFinite(v) && v > 0)) return null;
        var pixelScale = Math.Min(viewWidth / pixelWidth, viewHeight / pixelHeight);
        var scale = pixelScale * pixelsPerPoint;
        if (!double.IsFinite(scale) || scale <= 0) return null;
        return new((viewWidth - pixelWidth * pixelScale) / 2,
            (viewHeight - pixelHeight * pixelScale) / 2, scale);
    }

    public PaperRect ToView(PaperRect rect) => new(OffsetX + rect.X * Scale, OffsetY + rect.Y * Scale,
        rect.Width * Scale, rect.Height * Scale);

    public PaperPoint ToPaper(double x, double y) => new((x - OffsetX) / Scale, (y - OffsetY) / Scale);
}
