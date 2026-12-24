using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Core.Layout;

// Publication coordinates are points (72 pt/inch). No GUI or rendering dependencies.
public readonly record struct PaperSize(double Width, double Height, double Margin)
{
    public static PaperSize A4 => new(210 * 72 / 25.4, 297 * 72 / 25.4, 20 * 72 / 25.4);

    public void Validate()
    {
        if (!double.IsFinite(Width) || !double.IsFinite(Height) || !double.IsFinite(Margin) ||
            Width <= 0 || Height <= 0 || Margin < 0 || Margin * 2 >= Width || Margin * 2 >= Height)
            throw new ArgumentException("Invalid paper dimensions.");
    }
}

public readonly record struct TextStyle(PartKind Kind, double Size, uint Color = 0xff000000)
{
    public static TextStyle For(PartKind kind) =>
        kind == PartKind.Heading ? new(kind, 20) : new(kind, 12);
}

public readonly record struct LineMetrics(double AboveBaseline, double BelowBaseline, double Leading);
public readonly record struct TextExtent(double Advance, double Left, double Right);

public interface ITextMeasurer
{
    LineMetrics GetMetrics(TextStyle style);
    TextExtent Measure(string text, TextStyle style);
}

public abstract record DrawCommand;
// A null source means a fixed label or a drawing command with no editable text.
public sealed record TextSource(Guid? FieldId, int Start, ImmutableArray<int> CaretOffsets = default)
{
    public bool Equals(TextSource? other) => other is not null && FieldId == other.FieldId &&
        Start == other.Start && CaretOffsets.IsDefault == other.CaretOffsets.IsDefault &&
        (CaretOffsets.IsDefault || CaretOffsets.AsSpan().SequenceEqual(other.CaretOffsets.AsSpan()));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(FieldId); hash.Add(Start); hash.Add(CaretOffsets.IsDefault);
        if (!CaretOffsets.IsDefault) foreach (var offset in CaretOffsets) hash.Add(offset);
        return hash.ToHashCode();
    }
}
public sealed record DrawLine(Guid PartId, string Text, TextStyle Style, double X, double Baseline,
    TextSource? Source = null, double? InputWidth = null) : DrawCommand;
public sealed record DrawImage(Guid PartId, string ImageId, double X, double Y, double Width, double Height) : DrawCommand;
public sealed record DrawRectangle(Guid PartId, double X, double Y, double Width, double Height, uint Color) : DrawCommand;
// Editing metadata only; never passed to the drawing backend.
public sealed record FlowGap(Guid? After, double Y);
// Full, single-page logical roots only; editing metadata, not drawing commands.
public sealed record PageRoot(Guid PartId, PaperRect Bounds);
public sealed record PageLayout(PaperSize Paper, ImmutableArray<DrawLine> Lines,
    ImmutableArray<DrawCommand> Commands = default, ImmutableArray<FlowGap> FlowGaps = default,
    ImmutableArray<PageRoot> Roots = default,
    ImmutableArray<LinkedPageFragment> LinkedFragments = default);
public sealed record LayoutResult(Guid ProjectId, long Revision, PageLayout? Page, string? Diagnostic)
{
    public bool IsSuccess => Page is not null && Diagnostic is null;
}

public sealed record PaginatedLayoutResult(Guid ProjectId, long Revision,
    ImmutableArray<PageLayout> Pages, string? Diagnostic)
{
    public bool IsSuccess => !Pages.IsDefaultOrEmpty && Diagnostic is null;
}

// Compatibility entry point for callers that explicitly require one page.
public sealed class SinglePageLayout(ITextMeasurer measurer)
{
    public LayoutResult Arrange(ProjectSnapshot snapshot, PaperSize paper)
    {
        var result = new PaginatedLayout(measurer).Arrange(snapshot, paper, 1);
        return new(result.ProjectId, result.Revision, result.IsSuccess ? result.Pages[0] : null, result.Diagnostic);
    }

    public static string PrintableText(string text) => PaginatedLayout.PrintableText(text);
}

public sealed class PaginatedLayout(ITextMeasurer measurer)
{
    public const int DefaultPageLimit = FixedPlacement.MaxPageCount;

    public PaginatedLayoutResult Arrange(ProjectSnapshot snapshot, PaperSize paper, int pageLimit = DefaultPageLimit)
        => ArrangeCore(snapshot, paper, pageLimit, true);

    private PaginatedLayoutResult ArrangeCore(ProjectSnapshot snapshot, PaperSize paper, int pageLimit,
        bool reserveAssisted)
    {
        snapshot.Validate();
        paper.Validate();
        if (pageLimit < 1 || pageLimit > DefaultPageLimit) throw new ArgumentOutOfRangeException(nameof(pageLimit));
        var pages = new List<(ImmutableArray<DrawLine>.Builder Lines, ImmutableArray<DrawCommand>.Builder Commands)>();
        pages.Add((ImmutableArray.CreateBuilder<DrawLine>(), ImmutableArray.CreateBuilder<DrawCommand>()));
        var gaps = new Dictionary<int, List<FlowGap>> { [0] = [new(null, paper.Margin)] };
        var roots = new Dictionary<int, List<PageRoot>>();
        var (lines, commands) = pages[0];
        var y = paper.Margin;
        var printableWidth = paper.Width - 2 * paper.Margin;
        var shelf = new ShelfRow(printableWidth);
        PaginatedLayoutResult Fail(string message) => new(snapshot.ProjectId, snapshot.Revision, [], message);
        FlowObstacleMap? obstacles = null;
        ImmutableArray<LinkedPageFragment> linked = [];
        var occupied = new Dictionary<int, PaperRect[]>();
        if (reserveAssisted)
        {
            var reserved = snapshot.Parts.Where(p => p.Placement?.Assisted == true).ToImmutableArray();
            if (!reserved.IsEmpty)
            {
                // Measure actual template growth and text wrapping using the same
                // backend. This inner pass has no obstacle recursion.
                var measured = ArrangeCore(snapshot with { Parts = reserved }, paper, pageLimit, false);
                if (!measured.IsSuccess) return Fail(measured.Diagnostic ?? "補助配置を計測できません。");
                occupied = measured.Pages.Select((p, index) => (p, index))
                    .Where(item => !item.p.Roots.IsDefaultOrEmpty)
                    .ToDictionary(item => item.index, item => item.p.Roots.Select(r => r.Bounds).ToArray());
            }
            if (snapshot.Parts.Any(p => p.HasLinkedRegions))
            {
                var result = LinkedDocumentLayout.Arrange(snapshot, paper, pageLimit, measurer, occupied);
                if (result.Diagnostic is not null) return Fail(result.Diagnostic);
                linked = result.Fragments;
                occupied = result.Reserved.ToDictionary(p => p.Key, p => p.Value);
            }
            if (occupied.Count > 0) obstacles = new(paper, occupied);
        }

        bool NextPage()
        {
            if (pages.Count >= pageLimit) return false;
            lines = ImmutableArray.CreateBuilder<DrawLine>();
            commands = ImmutableArray.CreateBuilder<DrawCommand>();
            pages.Add((lines, commands));
            y = paper.Margin;
            return true;
        }
        const double epsilon = 0.00001;
        var printableHeight = paper.Height - 2 * paper.Margin;
        var bottom = paper.Height - paper.Margin;

        void AddRoot(int page, Guid id, PaperRect bounds)
        {
            if (!roots.TryGetValue(page, out var list)) roots.Add(page, list = []);
            list.Add(new(id, bounds));
        }

        void AddGap(Guid id)
        {
            var page = pages.Count - 1;
            if (!gaps.TryGetValue(page, out var list)) gaps.Add(page, list = []);
            list.Add(new(id, Math.Clamp(y - 3, paper.Margin, bottom)));
        }

        void FlushShelf()
        {
            if (shelf.LastId is not Guid last) return;
            y += shelf.Height + ShelfRow.Gap;
            shelf.Clear();
            AddGap(last);
        }

        bool NextClearPage()
        {
            do { if (!NextPage()) return false; }
            while (obstacles?.HasPage(pages.Count - 1) == true);
            return true;
        }

        // Search monotonically down the current page, then later pages.
        // A line chooses the widest usable interval (leftmost tie), while
        // a rigid root keeps its width and uses the first fitting interval.
        bool FindSlot(double requiredWidth, double height, bool widest, out FlowSpan slot)
        {
            slot = default;
            if (requiredWidth > printableWidth + epsilon || height > printableHeight + epsilon) return false;
            while (true)
            {
                if (y + height <= bottom + epsilon)
                {
                    var spans = obstacles?.Spans(pages.Count - 1, y, height)
                        ?? [new FlowSpan(paper.Margin, printableWidth)];
                    var fits = spans.Where(span => span.Width >= requiredWidth - epsilon && span.Width > epsilon);
                    if (widest) fits = fits.OrderByDescending(span => span.Width).ThenBy(span => span.X);
                    slot = fits.FirstOrDefault();
                    if (slot.Width > 0) return true;
                    if (obstacles?.NextOpenY(pages.Count - 1, y, height) is double next && next > y + epsilon)
                    {
                        y = next;
                        continue;
                    }
                }
                if (!NextPage()) return false;
            }
        }

        // Preserve the existing shelf when the next whole root fits. If it
        // collides, finish the row and locate a rigid, unobstructed rectangle.
        bool PlaceWhole(Guid id, double width, double height, bool allowShelf,
            out double x, out bool inShelf)
        {
            x = paper.Margin;
            inShelf = false;
            if (allowShelf)
            {
                if (shelf.CanFit(width) && y + Math.Max(shelf.Height, height) <= bottom + epsilon &&
                    obstacles!.IsClear(pages.Count - 1, new(paper.Margin + shelf.NextX, y, width, height)))
                {
                    x += shelf.Add(id, width, height);
                    inShelf = true;
                    return true;
                }
                FlushShelf();
            }
            if (!FindSlot(width, height, false, out var slot)) return false;
            x = slot.X;
            if (allowShelf && Math.Abs(x - paper.Margin) <= epsilon)
            {
                x += shelf.Add(id, width, height);
                inShelf = true;
            }
            return true;
        }

        // Flow first for paint order, fixed overlay second. Only explicitly
        // Assisted overlays reserve flow space; legacy Free overlays do not.
        foreach (var part in snapshot.Parts.Where(p => p.Placement is null && !p.HasLinkedRegions)
                     .Concat(snapshot.Parts.Where(p => p.Placement is not null)))
        {
            if (part.Placement is not null || (part.Template is null && part.Size is null)) FlushShelf();
            if (part.Template is null && part.Text.Length == 0) continue; // Empty input placeholders are not printable.
            var fixedPosition = part.Placement;
            var startX = paper.Margin + (fixedPosition?.X ?? 0);
            var availableWidth = fixedPosition?.Width ?? (part.Template is null && part.Size is { } textSize ? textSize.Width : printableWidth);
            var flowY = y;
            if (fixedPosition is not null)
            {
                // Fixed overlays are absolute page anchors, independent of flow.
                if (fixedPosition.PageIndex >= pageLimit)
                    return Fail("自由配置先がページ数の上限を超えています。");
                while (pages.Count <= fixedPosition.PageIndex)
                    pages.Add((ImmutableArray.CreateBuilder<DrawLine>(), ImmutableArray.CreateBuilder<DrawCommand>()));
                (lines, commands) = pages[fixedPosition.PageIndex];
                if (fixedPosition.X + fixedPosition.Width > printableWidth + 0.00001 ||
                    fixedPosition.Y >= paper.Height - 2 * paper.Margin)
                    return Fail("自由配置パーツが印刷可能範囲外にあります。");
                y = paper.Margin + fixedPosition.Y;
            }
            if (part.Template is { } reference)
            {
                var definition = snapshot.GetInstanceTemplate(part);
                MeasuredTemplate measured;
                try
                {
                    var splittable = fixedPosition is null &&
                        definition.Elements.Any(e => e.Sizing is TextSizing.WrapGrow or TextSizing.FreeWidth);
                    measured = new TemplateSizing(measurer).Resolve(definition,
                        element => definition.ResolveText(element, part),
                        part.Size is null ? availableWidth : Math.Min(availableWidth, definition.Width),
                        fixedPosition is not null ? bottom - y :
                        splittable ? printableHeight * pageLimit : printableHeight);
                    if (measured.Height > printableHeight + epsilon && splittable)
                    {
                        FlushShelf();
                        // A split composite cannot be wrapped around a partial obstacle.
                        // Keep its fragments on unobstructed pages without clipping.
                        if (obstacles?.HasPage(pages.Count - 1) == true && !NextClearPage())
                            return Fail("補助配置を避けるページがありません。");
                        var split = TemplatePagination.Split(part.Id, definition, measured, measurer,
                            bottom - y, printableHeight, pageLimit - pages.Count + 1);
                        if (split.FirstOnNewPage && !NextClearPage())
                            return Fail("ページ数の上限を超えています。");
                        for (var i = 0; i < split.Fragments.Length; i++)
                        {
                            if (i != 0 && !NextClearPage()) return Fail("ページ数の上限を超えています。");
                            var fragment = split.Fragments[i];
                            foreach (var command in fragment.Commands)
                            {
                                var draw = TemplatePagination.Translate(command, startX, y);
                                commands.Add(draw);
                                if (draw is DrawLine line) lines.Add(line);
                            }
                            y += fragment.Height;
                        }
                        y += 6;
                        AddGap(part.Id);
                        continue;
                    }
                }
                catch (InvalidDataException ex) { return Fail($"自作パーツ {definition.Name}: {ex.Message}"); }
                // Narrow, fully fitting templates share a deterministic row.
                var inShelf = snapshot.SpatialFlow && fixedPosition is null;
                if (obstacles is not null && fixedPosition is null)
                {
                    if (!PlaceWhole(part.Id, measured.Width, measured.Height, inShelf, out startX, out inShelf))
                        return Fail("パーツが補助配置を避けて紙面に収まりません。");
                }
                else
                {
                    if (inShelf && (!shelf.CanFit(measured.Width) || y + Math.Max(shelf.Height, measured.Height) > bottom + epsilon))
                        FlushShelf();
                    if (fixedPosition is null && y + measured.Height > bottom + epsilon && !NextPage())
                        return Fail("ページ数の上限を超えています。");
                    if (inShelf) startX += shelf.Add(part.Id, measured.Width, measured.Height);
                }
                AddRoot(fixedPosition?.PageIndex ?? pages.Count - 1, part.Id,
                    new(startX, y, fixedPosition?.Width ?? measured.Width, measured.Height));
                foreach (var item in measured.Elements)
                {
                    var element = item.Source;
                    var ex = startX + element.X;
                    var ey = y + element.Y;
                    if (element.Kind == ElementKind.Image)
                        commands.Add(new DrawImage(part.Id, element.ImageId!, ex, ey, item.Width, item.Height));
                    else if (element.Kind == ElementKind.Rectangle)
                        commands.Add(new DrawRectangle(part.Id, ex, ey, item.Width, item.Height, element.Color));
                    else
                        foreach (var line in item.Lines)
                        {
                            var draw = new DrawLine(part.Id, line.Text, item.Style, ex + line.X, ey + line.Baseline,
                                element.IsField ? new TextSource(element.Id, line.SourceStart, line.CaretOffsets) : null,
                                element.IsField ? item.Width : null);
                            lines.Add(draw); commands.Add(draw);
                        }
                }
                if (!inShelf)
                {
                    y = fixedPosition is null ? y + measured.Height + 6 : flowY;
                    if (fixedPosition is null) AddGap(part.Id);
                }
                continue;
            }
            if (availableWidth > printableWidth + epsilon || part.Size is { } requested && requested.Height > printableHeight + epsilon)
                return Fail("本文の個別寸法が印刷可能域を超えています。");
            var style = TextStyle.For(part.Kind);
            var metrics = measurer.GetMetrics(style);
            if (!double.IsFinite(metrics.AboveBaseline) || !double.IsFinite(metrics.BelowBaseline) ||
                !double.IsFinite(metrics.Leading) || metrics.AboveBaseline <= 0 ||
                metrics.BelowBaseline < 0 || metrics.Leading < 0)
                return Fail("文字計測結果が不正です。");
            var step = metrics.AboveBaseline + metrics.BelowBaseline + metrics.Leading;
            if (!double.IsFinite(step) || step <= 0) return Fail("文字計測結果が不正です。");

            var printable = new PrintableSource(part.Text);
            var paragraphStart = 0;
            int? firstPage = null;
            var firstY = 0d;
            var lastPage = -1;
            var lastBottom = 0d;
            var obstacleFragment = false;
            if (obstacles is not null && fixedPosition is null && part.Size is null)
            {
                // Keep the original logical text and source offsets. Every
                // physical line is measured against the interval available at
                // its baseline, not a guessed character count.
                var rectilinear = true;
                var firstX = 0d;
                var firstWidth = 0d;
                var previousY = 0d;
                var ink = metrics.AboveBaseline + metrics.BelowBaseline;
                foreach (var paragraph in printable.Text.Split('\n'))
                {
                    var starts = StringInfo.ParseCombiningCharacters(paragraph);
                    var index = 0;
                    do
                    {
                        var lineOffset = index < starts.Length ? starts[index] : 0;
                        var minWidth = 0d;
                        if (index < starts.Length &&
                            !TryExtent(paragraph[lineOffset..(index + 1 < starts.Length ? starts[index + 1] : paragraph.Length)],
                                style, out minWidth, out _))
                            return Fail("文字計測結果が不正です。");
                        if (!FindSlot(minWidth, ink, true, out var slot))
                            return Fail("文字が補助配置を避けて紙面に収まりません。");
                        startX = slot.X;
                        availableWidth = slot.Width;
                        var line = new StringBuilder();
                        while (index < starts.Length)
                        {
                            var grapheme = paragraph[starts[index]..(index + 1 < starts.Length ? starts[index + 1] : paragraph.Length)];
                            var candidate = line.ToString() + grapheme;
                            if (!TryExtent(candidate, style, out var width, out _))
                                return Fail("文字計測結果が不正です。");
                            if (width > availableWidth + epsilon)
                            {
                                if (line.Length == 0) return Fail("文字が利用可能な幅に収まりません。");
                                break;
                            }
                            line.Append(grapheme);
                            index++;
                        }
                        if (firstPage is null) { firstX = startX; firstWidth = availableWidth; }
                        else if (Math.Abs(firstX - startX) > epsilon || Math.Abs(firstWidth - availableWidth) > epsilon ||
                            Math.Abs(previousY + step - y) > epsilon) rectilinear = false;
                        previousY = y;
                        if (!WriteLine(line.ToString(), paragraphStart + lineOffset))
                            return Fail("本文が紙面またはページ数の上限に収まりません。");
                    } while (index < starts.Length);
                    paragraphStart += paragraph.Length + 1;
                }
                // A nonrectangular paragraph has no single movable root.
                if (rectilinear && firstPage is int singlePage && singlePage == lastPage)
                    AddRoot(singlePage, part.Id, new(firstX, firstY, firstWidth, lastBottom - firstY));
                y += 6;
                AddGap(part.Id);
                continue;
            }

            // Explicit-size text is measured before placing its root. Ordinary
            // flowing paragraphs retain the existing streaming pagination path.
            var buffer = part.Size is null ? null : new List<(string Text, int Start)>();
            foreach (var paragraph in printable.Text.Split('\n'))
            {
                var line = new StringBuilder();
                var lineStart = paragraphStart;
                var enumerator = StringInfo.GetTextElementEnumerator(paragraph);
                while (enumerator.MoveNext())
                {
                    var element = enumerator.GetTextElement();
                    var candidate = line.ToString() + element;
                    if (!TryExtent(candidate, style, out var width, out _))
                        return Fail("文字計測結果が不正です。");
                    if (width > availableWidth && line.Length != 0)
                    {
                        if (!Emit(line.ToString(), lineStart)) return Fail("文字が印刷可能な高さまたはページ数の上限に収まりません。");
                        line.Clear();
                        lineStart = paragraphStart + enumerator.ElementIndex;
                        if (!TryExtent(element, style, out width, out _))
                            return Fail("文字計測結果が不正です。");
                    }
                    if (width > availableWidth) return Fail("紙面幅に収まらない文字があります。");
                    line.Append(element);
                }
                if (!Emit(line.ToString(), lineStart)) return Fail("文字が印刷可能な高さまたはページ数の上限に収まりません。");
                paragraphStart += paragraph.Length + 1;
            }
            if (buffer is not null)
            {
                var ink = metrics.AboveBaseline + metrics.BelowBaseline;
                var measuredHeight = Math.Max(part.Size!.Height, (buffer.Count - 1) * step + ink);
                var inShelf = snapshot.SpatialFlow && fixedPosition is null && measuredHeight <= printableHeight + epsilon;
                if (obstacles is not null && fixedPosition is null && measuredHeight <= printableHeight + epsilon)
                {
                    if (!PlaceWhole(part.Id, availableWidth, measuredHeight, inShelf, out startX, out inShelf))
                        return Fail("本文ブロックが補助配置を避けて紙面に収まりません。");
                }
                else if (obstacles is not null && fixedPosition is null)
                {
                    FlushShelf();
                    obstacleFragment = true;
                }
                else if (inShelf)
                {
                    if (!shelf.CanFit(availableWidth) || y + Math.Max(shelf.Height, measuredHeight) > bottom + epsilon)
                        FlushShelf();
                    if (y + measuredHeight > bottom + epsilon && !NextPage())
                        return Fail("ページ数の上限を超えています。");
                    startX += shelf.Add(part.Id, availableWidth, measuredHeight);
                }
                else
                {
                    if (fixedPosition is null) FlushShelf();
                    if (fixedPosition is null && measuredHeight <= printableHeight + epsilon &&
                        y + measuredHeight > bottom + epsilon && !NextPage())
                        return Fail("ページ数の上限を超えています。");
                    if (fixedPosition is not null && y + measuredHeight > bottom + epsilon)
                        return Fail("自由配置の本文が紙面に収まりません。");
                }
                var rootY = y;
                foreach (var item in buffer)
                    if (!WriteLine(item.Text, item.Start)) return Fail("本文が紙面またはページ数の上限に収まりません。");
                if (firstPage is int bufferedPage && bufferedPage == lastPage)
                {
                    var height = Math.Max(part.Size.Height, lastBottom - firstY);
                    AddRoot(bufferedPage, part.Id, new(startX, firstY, availableWidth, height));
                    if (inShelf) { y = rootY; continue; }
                    y = Math.Max(y, firstY + height);
                }
            }
            else if (firstPage is int page && page == lastPage)
                AddRoot(page, part.Id, new(startX, firstY, availableWidth, lastBottom - firstY));
            y = fixedPosition is null ? y + 6 : flowY; // Overlay does not advance flow.
            if (fixedPosition is null) AddGap(part.Id);

            bool Emit(string text, int printableStart)
            {
                if (buffer is null) return WriteLine(text, printableStart);
                buffer.Add((text, printableStart));
                return true;
            }

            bool WriteLine(string text, int printableStart)
            {
                var inkHeight = metrics.AboveBaseline + metrics.BelowBaseline;
                if (inkHeight > printableHeight + epsilon) return false;
                if (obstacleFragment)
                {
                    if (!FindSlot(availableWidth, inkHeight, false, out var slot)) return false;
                    startX = slot.X;
                }
                if (y + inkHeight > bottom + epsilon)
                {
                    if (fixedPosition is not null || !NextPage()) return false;
                }
                if (!TryExtent(text, style, out _, out var left)) return false;
                lastPage = fixedPosition?.PageIndex ?? pages.Count - 1;
                if (firstPage is null) { firstPage = lastPage; firstY = y; }
                lastBottom = y + inkHeight;
                var draw = new DrawLine(part.Id, text, style, startX - left, y + metrics.AboveBaseline,
                    new TextSource(null, printable.SourceStart(printableStart), printable.CaretOffsets(printableStart, text.Length)), availableWidth);
                lines.Add(draw); commands.Add(draw);
                y += step;
                return true;
            }
        }
        FlushShelf();
        // Later explicit pages must not advance the ordinary flow cursor.
        var linkedByPage = linked.GroupBy(f => f.Fragment.PageIndex).ToDictionary(g => g.Key, g => g.ToImmutableArray());
        if (linkedByPage.Count > 0)
            while (pages.Count <= linkedByPage.Keys.Max())
                pages.Add((ImmutableArray.CreateBuilder<DrawLine>(), ImmutableArray.CreateBuilder<DrawCommand>()));
        var fixedIds = snapshot.Parts.Where(p => p.Placement is not null).Select(p => p.Id).ToHashSet();
        bool IsFixed(DrawCommand c) => c switch
        {
            DrawLine line => fixedIds.Contains(line.PartId),
            DrawRectangle rectangle => fixedIds.Contains(rectangle.PartId),
            DrawImage image => fixedIds.Contains(image.PartId),
            _ => false
        };
        return new(snapshot.ProjectId, snapshot.Revision, pages.Select((p, i) =>
        {
            var fragments = linkedByPage.GetValueOrDefault(i, ImmutableArray<LinkedPageFragment>.Empty);
            // Explicit frames remain metadata; fixed overlays still paint last.
            var drawings = fragments.IsEmpty ? p.Commands.ToImmutable() :
                p.Commands.Where(c => !IsFixed(c)).Concat(fragments.SelectMany(f => f.Fragment.Lines))
                    .Concat(p.Commands.Where(IsFixed)).ToImmutableArray();
            return new PageLayout(paper, fragments.IsEmpty ? p.Lines.ToImmutable() :
                drawings.OfType<DrawLine>().ToImmutableArray(), drawings,
                gaps.TryGetValue(i, out var list) ? list.ToImmutableArray() : [],
                roots.TryGetValue(i, out var rootList) ? rootList.ToImmutableArray() : [], fragments);
        }).ToImmutableArray(), null);
    }

    // Preserve the source; CRLF/CR and tabs are normalized only for the output.
    public static string PrintableText(string text) =>
        text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\t", "    ");

    private bool TryExtent(string text, TextStyle style, out double width, out double left)
    {
        var extent = measurer.Measure(text, style);
        left = Math.Min(0, extent.Left);
        width = Math.Max(extent.Advance, extent.Right) - left;
        return double.IsFinite(width) && double.IsFinite(left) &&
            double.IsFinite(extent.Advance) && extent.Advance >= 0 &&
            double.IsFinite(extent.Right) && extent.Right >= extent.Left && width >= 0;
    }
}
