using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Core.Layout;

public sealed record MeasuredTemplateLine(string Text, double X, double Baseline, int SourceStart = 0,
    ImmutableArray<int> CaretOffsets = default);
public sealed record MeasuredTemplateElement(TemplateElement Source, double Width, double Height,
    TextStyle Style, ImmutableArray<MeasuredTemplateLine> Lines);
public sealed record MeasuredTemplate(double Width, double Height, ImmutableArray<MeasuredTemplateElement> Elements);

// Resolves instance dimensions and text positions without changing the definition.
// Fixed coordinates remain fixed. Root backgrounds follow expansion; other newly
// intersecting elements cause a diagnostic instead of silently moving or clipping.
public sealed class TemplateSizing(ITextMeasurer measurer)
{
    private const double Epsilon = 0.00001;

    public MeasuredTemplate Resolve(TemplateDefinition definition, Func<TemplateElement, string> text,
        double availableWidth, double availableHeight)
    {
        definition.Validate();
        if (!double.IsFinite(availableWidth) || !double.IsFinite(availableHeight) ||
            availableWidth + Epsilon < definition.Width || availableHeight + Epsilon < definition.Height)
            throw new InvalidDataException("パーツのルート領域が紙面に収まりません。");
        var items = ImmutableArray.CreateBuilder<MeasuredTemplateElement>();
        var rootWidth = definition.Width;
        var rootHeight = definition.Height;
        foreach (var element in definition.Elements)
        {
            var style = new TextStyle(element.Bold ? PartKind.Heading : PartKind.Body, element.FontSize, element.Color);
            if (element.Kind != ElementKind.Text)
            {
                items.Add(new(element, element.Width, element.Height, style, []));
                continue;
            }

            var printable = new PrintableSource(text(element));
            var content = printable.Text;
            if (content.Length > 100_000) throw new InvalidDataException("入力欄の文字数が上限を超えています。");
            var width = element.Width;
            var height = element.Height;
            if (element.Sizing == TextSizing.FreeWidth)
            {
                var limit = Math.Min(element.MaximumWidth!.Value, availableWidth - element.X);
                if (limit + Epsilon < width) throw new InvalidDataException("自由幅が紙面に収まりません。");
                var natural = content.Split('\n').Select(p => Extent(p, style).Width).DefaultIfEmpty(0).Max();
                width = Math.Max(width, Math.Min(limit, natural));
            }

            var measured = Measure(printable, width, style, availableHeight - element.Y);
            if (element.Sizing == TextSizing.ShrinkToFit &&
                (measured is null || measured.Value.Height > height + Epsilon))
            {
                // Deterministic 0.25 pt steps, preserving the configured minimum.
                var size = style.Size;
                while (size > element.MinimumFontSize)
                {
                    size = Math.Max(element.MinimumFontSize, size - 0.25);
                    style = style with { Size = size };
                    measured = Measure(printable, width, style, availableHeight - element.Y);
                    if (measured is not null && measured.Value.Height <= height + Epsilon) break;
                }
            }
            if (measured is null) throw new InvalidDataException("文字が入力領域の幅または紙面の高さに収まりません。");
            if (element.Sizing is TextSizing.WrapGrow or TextSizing.FreeWidth)
                height = Math.Max(height, measured.Value.Height);
            else if (measured.Value.Height > height + Epsilon)
                throw new InvalidDataException("文字が入力領域の高さに収まりません。");

            rootWidth = Math.Max(rootWidth, element.X + width);
            rootHeight = Math.Max(rootHeight, element.Y + height);
            if (rootWidth > availableWidth + Epsilon || rootHeight > availableHeight + Epsilon)
                throw new InvalidDataException("自動拡張したパーツが紙面に収まりません。");
            items.Add(new(element, width, height, style, measured.Value.Lines));
        }
        for (var i = 0; i < items.Count; i++)
        {
            var a = items[i];
            if (IsBackground(a.Source, definition))
            {
                items[i] = a with { Width = rootWidth, Height = rootHeight };
                continue;
            }
            for (var j = 0; j < i; j++)
            {
                var b = items[j];
                if (IsBackground(b.Source, definition)) continue;
                if (!Overlaps(a.Source, a.Source.Width, a.Source.Height, b.Source, b.Source.Width, b.Source.Height) &&
                    Overlaps(a.Source, a.Width, a.Height, b.Source, b.Width, b.Height))
                    throw new InvalidDataException("自動拡張により要素同士が重なります。配置を変更してください。");
            }
        }
        return new(rootWidth, rootHeight, items.ToImmutable());
    }

    private static bool IsBackground(TemplateElement e, TemplateDefinition d) =>
        e.Kind == ElementKind.Rectangle && e.X == 0 && e.Y == 0 && e.Width == d.Width && e.Height == d.Height;

    private static bool Overlaps(TemplateElement a, double aw, double ah, TemplateElement b, double bw, double bh) =>
        a.X < b.X + bw - Epsilon && b.X < a.X + aw - Epsilon &&
        a.Y < b.Y + bh - Epsilon && b.Y < a.Y + ah - Epsilon;

    private (double Height, ImmutableArray<MeasuredTemplateLine> Lines)? Measure(
        PrintableSource printable, double width, TextStyle style, double maxHeight)
    {
        var content = printable.Text;
        if (content.Length == 0) return (0, []);
        var m = measurer.GetMetrics(style);
        var step = m.AboveBaseline + m.BelowBaseline + m.Leading;
        if (!double.IsFinite(step) || m.AboveBaseline <= 0 || m.BelowBaseline < 0 || m.Leading < 0)
            throw new InvalidDataException("文字計測結果が不正です。");
        var lines = ImmutableArray.CreateBuilder<MeasuredTemplateLine>();
        var y = 0d;
        var height = 0d;
        var paragraphStart = 0;
        foreach (var paragraph in content.Split('\n'))
        {
            var line = new StringBuilder();
            var lineStart = paragraphStart;
            var enumerator = StringInfo.GetTextElementEnumerator(paragraph);
            while (enumerator.MoveNext())
            {
                var grapheme = enumerator.GetTextElement();
                var extent = Extent(line.ToString() + grapheme, style);
                if (extent.Width > width + Epsilon && line.Length != 0)
                {
                    if (!Emit(line.ToString(), lineStart)) return null;
                    line.Clear();
                    lineStart = paragraphStart + enumerator.ElementIndex;
                    extent = Extent(grapheme, style);
                }
                if (extent.Width > width + Epsilon) return null;
                line.Append(grapheme);
            }
            if (!Emit(line.ToString(), lineStart)) return null;
            paragraphStart += paragraph.Length + 1;
        }
        return (height, lines.ToImmutable());

        bool Emit(string value, int printableStart)
        {
            height = y + m.AboveBaseline + m.BelowBaseline;
            if (height > maxHeight + Epsilon) return false;
            lines.Add(new(value, -Extent(value, style).Left, y + m.AboveBaseline, printable.SourceStart(printableStart),
                printable.CaretOffsets(printableStart, value.Length)));
            y += step;
            return true;
        }
    }

    private (double Width, double Left) Extent(string text, TextStyle style)
    {
        var e = measurer.Measure(text, style);
        var left = Math.Min(0, e.Left);
        var width = Math.Max(e.Advance, e.Right) - left;
        if (!double.IsFinite(width) || !double.IsFinite(left) || !double.IsFinite(e.Advance) ||
            !double.IsFinite(e.Right) || e.Advance < 0 || e.Right < e.Left || width < 0)
            throw new InvalidDataException("文字計測結果が不正です。");
        return (width, left);
    }
}
