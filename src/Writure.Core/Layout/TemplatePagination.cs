using System.Collections.Immutable;
using Writure.Core.Templates;

namespace Writure.Core.Layout;

internal sealed record TemplateFragment(double Height, ImmutableArray<DrawCommand> Commands);
internal sealed record TemplateSplit(bool FirstOnNewPage, ImmutableArray<TemplateFragment> Fragments);

// Split measured geometry, never the logical document. Full-root rectangles
// are sliceable backgrounds; every other rectangle, image and line is atomic.
internal static class TemplatePagination
{
    private const double Epsilon = 0.00001;
    private sealed record Item(double Top, double Bottom, DrawCommand Command, bool Background);

    public static TemplateSplit Split(Guid partId, TemplateDefinition definition, MeasuredTemplate measured,
        ITextMeasurer measurer, double firstCapacity, double fullCapacity, int pageBudget)
    {
        var items = new List<Item>();
        foreach (var item in measured.Elements)
        {
            var e = item.Source;
            if (e.Kind == ElementKind.Rectangle)
            {
                var background = e.X == 0 && e.Y == 0 && e.Width == definition.Width && e.Height == definition.Height;
                items.Add(new(e.Y, e.Y + item.Height,
                    new DrawRectangle(partId, e.X, e.Y, item.Width, item.Height, e.Color), background));
            }
            else if (e.Kind == ElementKind.Image)
                items.Add(new(e.Y, e.Y + item.Height,
                    new DrawImage(partId, e.ImageId!, e.X, e.Y, item.Width, item.Height), false));
            else
            {
                var metrics = measurer.GetMetrics(item.Style);
                if (!double.IsFinite(metrics.AboveBaseline) || !double.IsFinite(metrics.BelowBaseline) ||
                    metrics.AboveBaseline <= 0 || metrics.BelowBaseline < 0)
                    throw new InvalidDataException("文字計測結果が不正です。");
                foreach (var line in item.Lines)
                {
                    var baseline = e.Y + line.Baseline;
                    items.Add(new(Math.Max(0, baseline - metrics.AboveBaseline),
                        Math.Min(measured.Height, baseline + metrics.BelowBaseline),
                        new DrawLine(partId, line.Text, item.Style, e.X + line.X, baseline,
                            e.IsField ? new TextSource(e.Id, line.SourceStart, line.CaretOffsets) : null,
                            e.IsField ? item.Width : null), false));
                }
            }
        }

        // Merge strictly overlapping ink/atomic-object intervals. Touching
        // intervals still have a legal cut at their common boundary.
        var occupied = new List<(double Top, double Bottom)>();
        foreach (var i in items.Where(i => !i.Background).OrderBy(i => i.Top))
        {
            if (occupied.Count != 0 && i.Top < occupied[^1].Bottom)
                occupied[^1] = (occupied[^1].Top, Math.Max(occupied[^1].Bottom, i.Bottom));
            else occupied.Add((i.Top, i.Bottom));
        }

        var ends = new List<double>();
        var offset = 0d;
        var capacity = Math.Max(0, firstCapacity);
        var firstOnNewPage = false;
        var interval = 0;
        while (offset < measured.Height)
        {
            var cut = Math.Min(measured.Height, offset + capacity);
            while (interval < occupied.Count && occupied[interval].Bottom <= cut) interval++;
            if (interval < occupied.Count && occupied[interval].Top < cut && cut < occupied[interval].Bottom)
                cut = occupied[interval].Top;
            if (cut <= offset + Epsilon)
            {
                if (ends.Count == 0 && !firstOnNewPage && capacity < fullCapacity - Epsilon)
                {
                    firstOnNewPage = true;
                    capacity = fullCapacity;
                    continue;
                }
                throw new InvalidDataException("画像・図形・文字行を切断せずに分割できません。要素の配置を変更してください。");
            }
            if (ends.Count + (firstOnNewPage ? 1 : 0) >= pageBudget)
                throw new InvalidDataException("ページ数の上限を超えています。");
            ends.Add(cut);
            offset = cut;
            capacity = fullCapacity;
        }

        var buffers = ends.Select(_ => ImmutableArray.CreateBuilder<DrawCommand>()).ToArray();
        // Traverse the original drawing order to preserve z-order on each page.
        // Binary search assigns each atomic object exactly once.
        foreach (var item in items)
        {
            if (item.Background)
            {
                var background = (DrawRectangle)item.Command;
                for (var j = 0; j < ends.Count; j++)
                {
                    var start = j == 0 ? 0 : ends[j - 1];
                    buffers[j].Add(background with { Y = 0, Height = ends[j] - start });
                }
                continue;
            }
            var index = ends.BinarySearch(item.Top);
            index = index >= 0 ? index + 1 : ~index;
            if (index >= ends.Count || item.Bottom > ends[index] + Epsilon)
                throw new InvalidDataException("パーツ分割の境界が不正です。");
            var origin = index == 0 ? 0 : ends[index - 1];
            buffers[index].Add(Translate(item.Command, 0, -origin));
        }
        return new(firstOnNewPage, ends.Select((end, i) =>
            new TemplateFragment(end - (i == 0 ? 0 : ends[i - 1]), buffers[i].ToImmutable())).ToImmutableArray());
    }

    public static DrawCommand Translate(DrawCommand command, double x, double y) => command switch
    {
        DrawLine l => l with { X = l.X + x, Baseline = l.Baseline + y },
        DrawRectangle r => r with { X = r.X + x, Y = r.Y + y },
        DrawImage i => i with { X = i.X + x, Y = i.Y + y },
        _ => throw new InvalidDataException("未対応の描画命令です。")
    };
}
