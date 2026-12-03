using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Writure.Core.Model;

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

public readonly record struct TextStyle(PartKind Kind, double Size)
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

public sealed record DrawLine(Guid PartId, string Text, TextStyle Style, double X, double Baseline);
public sealed record PageLayout(PaperSize Paper, ImmutableArray<DrawLine> Lines);
public sealed record LayoutResult(Guid ProjectId, long Revision, PageLayout? Page, string? Diagnostic)
{
    public bool IsSuccess => Page is not null && Diagnostic is null;
}

public sealed class SinglePageLayout(ITextMeasurer measurer)
{
    public LayoutResult Arrange(ProjectSnapshot snapshot, PaperSize paper)
    {
        snapshot.Validate();
        paper.Validate();
        var lines = ImmutableArray.CreateBuilder<DrawLine>();
        var y = paper.Margin;
        var printableWidth = paper.Width - 2 * paper.Margin;
        LayoutResult Fail(string message) => new(snapshot.ProjectId, snapshot.Revision, null, message);

        // Flow first, fixed overlay second. Fixed parts do not consume flow space.
        foreach (var part in snapshot.Parts.Where(p => p.Placement is null)
                     .Concat(snapshot.Parts.Where(p => p.Placement is not null)))
        {
            if (part.Text.Length == 0) continue; // Empty input placeholders are not printable.
            var fixedPosition = part.Placement;
            var startX = paper.Margin + (fixedPosition?.X ?? 0);
            var availableWidth = fixedPosition?.Width ?? printableWidth;
            var flowY = y;
            if (fixedPosition is not null)
            {
                if (fixedPosition.X + fixedPosition.Width > printableWidth + 0.00001 ||
                    fixedPosition.Y >= paper.Height - 2 * paper.Margin)
                    return Fail("自由配置パーツが印刷可能範囲外にあります。");
                y = paper.Margin + fixedPosition.Y;
            }
            var style = TextStyle.For(part.Kind);
            var metrics = measurer.GetMetrics(style);
            if (!double.IsFinite(metrics.AboveBaseline) || !double.IsFinite(metrics.BelowBaseline) ||
                !double.IsFinite(metrics.Leading) || metrics.AboveBaseline <= 0 ||
                metrics.BelowBaseline < 0 || metrics.Leading < 0)
                return Fail("文字計測結果が不正です。");
            var step = metrics.AboveBaseline + metrics.BelowBaseline + metrics.Leading;
            if (!double.IsFinite(step) || step <= 0) return Fail("文字計測結果が不正です。");

            foreach (var paragraph in PrintableText(part.Text).Split('\n'))
            {
                var line = new StringBuilder();
                var enumerator = StringInfo.GetTextElementEnumerator(paragraph);
                while (enumerator.MoveNext())
                {
                    var element = enumerator.GetTextElement();
                    var candidate = line.ToString() + element;
                    if (!TryExtent(candidate, style, out var width, out _))
                        return Fail("文字計測結果が不正です。");
                    if (width > availableWidth && line.Length != 0)
                    {
                        if (!Emit(line.ToString())) return Fail("1ページに収まりません。自動ページ分割は未実装です。");
                        line.Clear();
                        if (!TryExtent(element, style, out width, out _))
                            return Fail("文字計測結果が不正です。");
                    }
                    if (width > availableWidth) return Fail("紙面幅に収まらない文字があります。");
                    line.Append(element);
                }
                if (!Emit(line.ToString())) return Fail("1ページに収まりません。自動ページ分割は未実装です。");
            }
            y = fixedPosition is null ? y + 6 : flowY; // Overlay does not advance flow.

            bool Emit(string text)
            {
                if (y + metrics.AboveBaseline + metrics.BelowBaseline > paper.Height - paper.Margin)
                    return false;
                if (!TryExtent(text, style, out _, out var left)) return false;
                lines.Add(new DrawLine(part.Id, text, style, startX - left, y + metrics.AboveBaseline));
                y += step;
                return true;
            }
        }
        return new(snapshot.ProjectId, snapshot.Revision, new PageLayout(paper, lines.ToImmutable()), null);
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
