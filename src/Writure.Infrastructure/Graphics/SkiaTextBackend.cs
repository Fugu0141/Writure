using System.Text;
using SkiaSharp;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Core.Templates;

namespace Writure.Infrastructure.Graphics;

// The prepared publication owns one font face per style. Measurement and both
// rendering targets use those exact faces and sizes; no renderer wraps text again.
internal sealed class SkiaTextBackend : ITextMeasurer, IDisposable
{
    private readonly Dictionary<PartKind, SKTypeface> _faces = new();
    private readonly Dictionary<string, SKBitmap> _images = new();

    public SkiaTextBackend(ProjectSnapshot snapshot, IImageAssets? assets = null, bool loadImages = true)
    {
        try
        {
            if (loadImages)
            foreach (var id in snapshot.Parts.Where(p => p.Template is not null)
                .SelectMany(p => snapshot.GetTemplate(p.Template!).Elements)
                .Select(e => e.ImageId).OfType<string>().Distinct())
            {
                if (assets is null) throw new InvalidOperationException("画像素材の読み込み先がありません。");
                if (_images.Count >= 32) throw new InvalidOperationException("現在の出版処理では異なる画像素材は32点までです。");
                var bytes = assets.ReadImage(id);
                if (ImageAssetId.FromBytes(bytes) != id) throw new InvalidDataException("画像素材が破損しています。");
                var bitmap = ImageCodec.DecodePng(bytes);
                if (_images.Values.Sum(b => (long)b.Width * b.Height) + (long)bitmap.Width * bitmap.Height > 32_000_000)
                {
                    bitmap.Dispose();
                    throw new InvalidOperationException("出版用画像の合計ピクセル数が上限を超えています。");
                }
                _images.Add(id, bitmap);
            }
            foreach (var kind in Enum.GetValues<PartKind>())
            {
                var content = new List<string>();
                foreach (var part in snapshot.Parts)
                {
                    if (part.Template is { } reference)
                    {
                        var definition = snapshot.GetTemplate(reference);
                        content.AddRange(definition.Elements.Where(e => e.Kind == ElementKind.Text &&
                            (e.Bold ? PartKind.Heading : PartKind.Body) == kind)
                            .Select(e => definition.ResolveText(e, part)));
                    }
                    else if (part.Kind == kind) content.Add(part.Text);
                }
                var text = string.Concat(content.Select(t => SinglePageLayout.PrintableText(t).Replace("\n", "")));
                // Direct Skia text drawing is not a shaping engine. Fail closed for
                // unsupported controls, bidi scripts, marks and supplementary characters.
                foreach (var rune in text.EnumerateRunes())
                {
                    var v = rune.Value;
                    var allowed = v is >= 0x20 and <= 0x7e or >= 0x3000 and <= 0x30ff
                        or >= 0x3400 and <= 0x4dbf or >= 0x4e00 and <= 0x9fff
                        or >= 0xff01 and <= 0xff60 or >= 0xff61 and <= 0xff9f
                        or 0x2013 or 0x2014 or 0x2018 or 0x2019 or 0x201c or 0x201d
                        or 0x2026 or 0x00b7 or 0x00a5;
                    if (!allowed || v is 0x3099 or 0x309a or 0xff9e or 0xff9f)
                        throw new NotSupportedException($"現在の出版処理では U+{v:X4} の組版に対応していません。原文は保持されています。");
                }
                _faces.Add(kind, Resolve(kind, text));
            }
        }
        catch { Dispose(); throw; }
    }

    private static SKTypeface Resolve(PartKind kind, string text)
    {
        var style = kind == PartKind.Heading ? SKFontStyle.Bold : SKFontStyle.Normal;
        // Use installed fonts only. Do not distribute system font files.
        string?[] families = ["Yu Gothic", "Meiryo", "Noto Sans CJK JP", "Noto Sans JP",
            "Hiragino Sans", "Arial", "DejaVu Sans", null];
        foreach (var family in families)
        {
            var face = SKTypeface.FromFamilyName(family, style);
            if (face is null) continue;
            using var font = new SKFont(face, 12);
            if (text.Length == 0 || font.ContainsGlyphs(text)) return face;
            face.Dispose();
        }
        throw new InvalidOperationException("全文字を表示できるフォントがありません。日本語対応フォントをインストールしてください。");
    }

    private SKPaint CreatePaint(TextStyle style) => new()
    {
        Typeface = _faces[style.Kind], TextSize = (float)style.Size,
        IsAntialias = true, Color = new SKColor(style.Color),
        SubpixelText = true
    };

    public LineMetrics GetMetrics(TextStyle style)
    {
        using var paint = CreatePaint(style);
        var m = paint.FontMetrics;
        return new(Math.Max(-m.Top, -m.Ascent), Math.Max(m.Bottom, m.Descent), Math.Max(2, m.Leading));
    }

    public TextExtent Measure(string text, TextStyle style)
    {
        using var paint = CreatePaint(style);
        var bounds = new SKRect();
        var width = paint.MeasureText(text, ref bounds);
        return new(width, bounds.Left, bounds.Right);
    }

    public void Draw(SKCanvas canvas, PageLayout page)
    {
        IEnumerable<DrawCommand> commands = page.Commands.IsDefault ? page.Lines.Cast<DrawCommand>() : page.Commands;
        foreach (var command in commands)
        {
            if (command is DrawImage image)
            {
                var bitmap = _images[image.ImageId];
                var scale = Math.Min(image.Width / bitmap.Width, image.Height / bitmap.Height);
                var width = bitmap.Width * scale; var height = bitmap.Height * scale;
                var x = image.X + (image.Width - width) / 2;
                var y = image.Y + (image.Height - height) / 2;
                using var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
                canvas.DrawBitmap(bitmap, new SKRect((float)x, (float)y, (float)(x + width), (float)(y + height)), paint);
            }
            else if (command is DrawRectangle rectangle)
            {
                using var fill = new SKPaint { Color = new SKColor(rectangle.Color), IsAntialias = true };
                canvas.DrawRect((float)rectangle.X, (float)rectangle.Y, (float)rectangle.Width, (float)rectangle.Height, fill);
            }
            else if (command is DrawLine line && line.Text.Length != 0)
            {
                using var paint = CreatePaint(line.Style);
                canvas.DrawText(line.Text, (float)line.X, (float)line.Baseline, paint);
            }
        }
    }

    public string FontFamily(PartKind kind) => _faces[kind].FamilyName;

    public string FontDescription =>
        string.Join(" / ", _faces.Select(x => $"{x.Key}: {x.Value.FamilyName}"));

    public void Dispose()
    {
        foreach (var face in _faces.Values) face.Dispose();
        _faces.Clear();
        foreach (var bitmap in _images.Values) bitmap.Dispose();
        _images.Clear();
    }
}
