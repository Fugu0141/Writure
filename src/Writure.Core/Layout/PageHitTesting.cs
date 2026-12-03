using System.Globalization;

namespace Writure.Core.Layout;

public readonly record struct PaperPoint(double X, double Y);

public static class PageHitTesting
{
    // Map an image displayed with Uniform stretch back to publication points.
    // Use raster dimensions (including rounding), not the nominal paper ratio.
    public static PaperPoint? FromUniformImage(double x, double y, double viewWidth, double viewHeight,
        double pixelWidth, double pixelHeight, double pixelsPerPoint)
    {
        if (new[] { x, y, viewWidth, viewHeight, pixelWidth, pixelHeight, pixelsPerPoint }.Any(v => !double.IsFinite(v)) ||
            viewWidth <= 0 || viewHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0 || pixelsPerPoint <= 0)
            return null;
        var scale = Math.Min(viewWidth / pixelWidth, viewHeight / pixelHeight);
        var width = pixelWidth * scale;
        var height = pixelHeight * scale;
        var localX = x - (viewWidth - width) / 2;
        var localY = y - (viewHeight - height) / 2;
        if (localX < 0 || localY < 0 || localX > width || localY > height) return null;
        return new(localX / scale / pixelsPerPoint, localY / scale / pixelsPerPoint);
    }

    // Hit-test editable line boxes in reverse drawing order. Do not invent a
    // target in page whitespace or fixed labels. Graphics are not text targets.
    // Native controls remain the sole owners of editable text.
    public static PageTextTarget? Find(PageLayout page, ITextMeasurer measurer, PaperPoint point)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X < 0 || point.Y < 0 || point.X > page.Paper.Width || point.Y > page.Paper.Height)
            return null;
        foreach (var line in page.Lines.Reverse())
        {
            var metrics = measurer.GetMetrics(line.Style);
            if (point.Y < line.Baseline - metrics.AboveBaseline ||
                point.Y > line.Baseline + metrics.BelowBaseline) continue;
            var extent = measurer.Measure(line.Text, line.Style);
            var left = line.X + Math.Min(0, extent.Left);
            var right = line.X + Math.Max(line.Text.Length == 0 ? 4 : 0, Math.Max(extent.Advance, extent.Right));
            if (point.X < left || point.X > right) continue;
            // A fixed label above another line must not edit the covered text.
            if (line.Source is not { } source || source.CaretOffsets.IsDefault ||
                source.CaretOffsets.Length != line.Text.Length + 1) return null;
            var local = point.X - line.X;
            var best = 0;
            var distance = Math.Abs(local);
            var enumerator = StringInfo.GetTextElementEnumerator(line.Text);
            while (enumerator.MoveNext())
            {
                var end = enumerator.ElementIndex + enumerator.GetTextElement().Length;
                var advance = measurer.Measure(line.Text[..end], line.Style).Advance;
                var d = Math.Abs(local - advance);
                if (d < distance) { distance = d; best = end; }
            }
            return new(line.PartId, source.FieldId, source.CaretOffsets[best], line.Text);
        }
        return null;
    }
}
