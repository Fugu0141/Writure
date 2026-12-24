using System.Collections.Immutable;
using System.Globalization;
using Writure.Core.Model;

namespace Writure.Core.Layout;

// A fragment refers to its parent logical body via DrawLine.PartId. Source
// offsets include consumed newline separators, and adjacent fragments never
// duplicate original characters. A null RegionId is automatic overflow.
public sealed record LinkedTextFragment(Guid? RegionId, int PageIndex, PaperRect Bounds,
    int SourceStart, int SourceEnd, ImmutableArray<DrawLine> Lines);

public sealed record LinkedTextResult(ImmutableArray<LinkedTextFragment> Fragments, string? Diagnostic)
{
    public bool IsSuccess => Diagnostic is null;
}

// Pure measured composition of one source through explicit fixed-capacity
// regions in declared order. No document, storage or UI mutation.
public sealed class LinkedTextLayout(ITextMeasurer measurer)
{
    private const double Epsilon = 0.00001;

    public LinkedTextResult Arrange(Guid partId, string text, PaperSize paper,
        IReadOnlyList<LinkedTextRegion> regions,
        IReadOnlyDictionary<int, PaperRect[]>? reserved = null,
        int pageLimit = FixedPlacement.MaxPageCount)
    {
        LinkedTextResult Fail(string message) => new([], message);
        paper.Validate();
        if (partId == Guid.Empty || text is null || regions.Count is < 1 or > LinkedTextRegion.MaxRegions ||
            pageLimit is < 1 or > FixedPlacement.MaxPageCount)
            return Fail("連結本文の入力が不正です。");

        var area = new PaperRect(paper.Margin, paper.Margin,
            paper.Width - 2 * paper.Margin, paper.Height - 2 * paper.Margin);
        var ids = new HashSet<Guid>();
        var seen = new Dictionary<int, List<PaperRect>>();
        var lastPage = -1;
        var obstacles = new FlowObstacleMap(paper, reserved ?? new Dictionary<int, PaperRect[]>());
        foreach (var region in regions)
        {
            if (region is null) return Fail("連結本文領域がありません。");
            try { region.Validate(); }
            catch (InvalidDataException ex) { return Fail(ex.Message); }
            if (!ids.Add(region.Id) || region.PageIndex < lastPage || region.PageIndex >= pageLimit)
                return Fail("連結本文領域のID・ページ順・ページ上限が不正です。");
            lastPage = region.PageIndex;
            var box = region.OnPaper(paper);
            if (!Inside(area, box)) return Fail("連結本文領域が印刷可能域の外です。");
            if (!obstacles.IsClear(region.PageIndex, box)) return Fail("連結本文領域が補助配置と重なります。");
            if (!seen.TryGetValue(region.PageIndex, out var previous))
                seen.Add(region.PageIndex, previous = []);
            if (previous.Any(r => Overlap(r, box))) return Fail("連結本文領域同士が重なります。");
            previous.Add(box);
        }

        var style = TextStyle.For(PartKind.Body);
        var metrics = measurer.GetMetrics(style);
        var ink = metrics.AboveBaseline + metrics.BelowBaseline;
        var step = ink + metrics.Leading;
        if (!new[] { metrics.AboveBaseline, metrics.BelowBaseline, metrics.Leading, ink, step }.All(double.IsFinite) ||
            metrics.AboveBaseline <= 0 || metrics.BelowBaseline < 0 || metrics.Leading < 0 ||
            ink > area.Height + Epsilon)
            return Fail("文字計測結果が不正です。");

        var source = new PrintableSource(text);
        var printable = source.Text;
        // Group expanded tab spaces with the same source offset. This avoids
        // splitting a single original tab across two explicit source spans.
        var starts = StringInfo.ParseCombiningCharacters(printable)
            .Where((offset, i) => i == 0 || source.SourceStart(offset) != source.SourceStart(offset - 1))
            .Append(printable.Length).ToArray();
        var tokenCount = starts.Length - 1;
        var cursor = 0;
        var finalEmpty = printable.Length > 0 && printable[^1] == '\n';
        var fragments = ImmutableArray.CreateBuilder<LinkedTextFragment>();
        bool Pending() => cursor < tokenCount || finalEmpty;
        int Offset() => source.SourceStart(starts[cursor]);

        foreach (var region in regions)
        {
            var box = region.OnPaper(paper);
            var from = Offset();
            var lines = ImmutableArray.CreateBuilder<DrawLine>();
            for (var y = box.Y; Pending() && y + ink <= box.Y + box.Height + Epsilon; y += step)
            {
                var line = TakeLine(box.Width);
                if (line.Error is not null) return Fail(line.Error);
                if (line.Text is null) break; // this region is too narrow for the next grapheme
                lines.Add(Draw(line, box.X, y, box.Width));
            }
            fragments.Add(new(region.Id, region.PageIndex, box, from, Offset(), lines.ToImmutable()));
        }

        // A final overflowing source continues at subsequent physical pages.
        // These are not persisted as frames. Use the usual six-point obstacle
        // clearance and widest usable line interval, then resume full width.
        for (var page = lastPage + 1; Pending() && page < pageLimit; page++)
        {
            var from = Offset();
            var lines = ImmutableArray.CreateBuilder<DrawLine>();
            var y = area.Y;
            while (Pending() && y + ink <= area.Y + area.Height + Epsilon)
            {
                var spans = obstacles.Spans(page, y, ink)
                    .OrderByDescending(s => s.Width).ThenBy(s => s.X);
                var emitted = false;
                foreach (var span in spans)
                {
                    var line = TakeLine(span.Width);
                    if (line.Error is not null) return Fail(line.Error);
                    if (line.Text is null) continue;
                    lines.Add(Draw(line, span.X, y, span.Width));
                    emitted = true;
                    break;
                }
                if (emitted) { y += step; continue; }
                if (obstacles.NextOpenY(page, y, ink) is double next && next > y + Epsilon)
                {
                    y = next;
                    continue;
                }
                // On a completely clear line, an unfit grapheme cannot fit
                // any later full-width page either.
                if (!obstacles.HasPage(page) || obstacles.IsClear(page, new(area.X, y, area.Width, ink)))
                    return Fail("紙面幅に収まらない文字があります。");
                break;
            }
            if (lines.Count > 0)
                fragments.Add(new(null, page, area, from, Offset(), lines.ToImmutable()));
        }
        return Pending() ? Fail("連結本文がページ数の上限に収まりません。") :
            new(fragments.ToImmutable(), null);

        // On success advance only through whole graphemes (and a consumed
        // paragraph delimiter); on no-fit/error leave the cursor unchanged.
        (string? Text, int Start, double Left, string? Error) TakeLine(double width)
        {
            var start = starts[cursor];
            if (cursor == tokenCount)
            {
                if (!Extent("", out _, out var emptyLeft)) return (null, start, 0, "文字計測結果が不正です。");
                finalEmpty = false;
                return ("", start, emptyLeft, null);
            }
            var end = start;
            var next = cursor;
            var left = 0d;
            while (next < tokenCount)
            {
                var token = printable[starts[next]..starts[next + 1]];
                if (token == "\n")
                {
                    if (end == start && !Extent("", out _, out left))
                        return (null, start, 0, "文字計測結果が不正です。");
                    cursor = next + 1;
                    return (printable[start..end], start, left, null);
                }
                var candidateEnd = starts[next + 1];
                if (!Extent(printable[start..candidateEnd], out var measured, out var candidateLeft))
                    return (null, start, 0, "文字計測結果が不正です。");
                if (measured > width + Epsilon)
                {
                    if (end == start) return (null, start, 0, null);
                    break;
                }
                end = candidateEnd;
                left = candidateLeft;
                next++;
            }
            cursor = next;
            return (printable[start..end], start, left, null);
        }

        bool Extent(string line, out double width, out double left)
        {
            var extent = measurer.Measure(line, style);
            left = Math.Min(0, extent.Left);
            width = Math.Max(extent.Advance, extent.Right) - left;
            return double.IsFinite(width) && double.IsFinite(left) &&
                double.IsFinite(extent.Advance) && extent.Advance >= 0 &&
                double.IsFinite(extent.Right) && extent.Right >= extent.Left && width >= 0;
        }

        DrawLine Draw((string? Text, int Start, double Left, string? Error) line, double x, double y, double width) =>
            new(partId, line.Text!, style, x - line.Left, y + metrics.AboveBaseline,
                new TextSource(null, source.SourceStart(line.Start), source.CaretOffsets(line.Start, line.Text!.Length)), width);
    }

    private static bool Inside(PaperRect a, PaperRect b) =>
        b.X >= a.X - Epsilon && b.Y >= a.Y - Epsilon &&
        b.X + b.Width <= a.X + a.Width + Epsilon && b.Y + b.Height <= a.Y + a.Height + Epsilon;

    private static bool Overlap(PaperRect a, PaperRect b) =>
        a.X < b.X + b.Width - Epsilon && a.X + a.Width > b.X + Epsilon &&
        a.Y < b.Y + b.Height - Epsilon && a.Y + a.Height > b.Y + Epsilon;
}
