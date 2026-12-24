using System.Collections.Immutable;
using SkiaSharp;
using Writure.Core.Layout;
using Writure.Core.Editing;
using Writure.Core.IL;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Graphics;
using Writure.Infrastructure.Storage;

namespace Writure.Infrastructure.Publishing;

// Holds a frozen layout and its font resources for preview and export.
public sealed class PreparedPublication : IDisposable
{
    private readonly SkiaTextBackend _backend;
    private readonly ProjectSnapshot _snapshot;
    private bool _disposed;
    public ImmutableArray<PageLayout> Pages { get; }
    public PageLayout Page => Pages[0];
    public const double PreviewPixelsPerPoint = 96.0 / 72;
    public long Revision { get; }
    public Guid ProjectId { get; }
    public string FontDescription => _backend.FontDescription;

    private PreparedPublication(ProjectSnapshot snapshot, ImmutableArray<PageLayout> pages, SkiaTextBackend backend)
    {
        Pages = pages; Revision = snapshot.Revision; ProjectId = snapshot.ProjectId; _backend = backend; _snapshot = snapshot;
    }

    public static PreparedPublication Create(ProjectSnapshot snapshot, IImageAssets? assets = null)
    {
        snapshot.Validate();
        var backend = new SkiaTextBackend(snapshot, assets);
        try
        {
            var result = new PaginatedLayout(backend).Arrange(snapshot, PaperSize.A4);
            if (!result.IsSuccess) throw new InvalidOperationException(result.Diagnostic);
            return new(snapshot, result.Pages, backend);
        }
        catch { backend.Dispose(); throw; }
    }

    public byte[] RenderPreview(int pageIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageIndex < 0 || pageIndex >= Pages.Length) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return RenderLayout(Pages[pageIndex]);
    }

    // Only a permutation of the original snapshot is allowed. Reuse its exact
    // measured fonts/images; no document or published page is mutated.
    public PageLayout? ArrangeFlowPreview(ImmutableArray<Guid> order, int pageIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var candidate = FlowPermutation.Apply(_snapshot, order);
        var result = new PaginatedLayout(_backend).Arrange(candidate, PaperSize.A4);
        return result.IsSuccess && pageIndex >= 0 && pageIndex < result.Pages.Length
            ? result.Pages[pageIndex] : null;
    }

    // Reuse the frozen measurement backend to prepare a transient, fully
    // remeasured geometry candidate without mutating the source snapshot.
    public PaginatedLayoutResult ArrangeGeometryPreview(Guid partId, InstanceSize size, FixedPlacement? placement)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var candidate = DocumentSession.ProposeInstanceGeometry(_snapshot, partId, size, placement);
        return new PaginatedLayout(_backend).Arrange(candidate, PaperSize.A4);
    }

    public PageResizePlan ArrangeAssistedResize(PageResizeDrag drag, PaperRect desired, bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(drag.Snapshot, _snapshot))
            throw new InvalidOperationException("文書が変更されました。");
        return PageResizeAssist.Propose(drag, desired, Pages[drag.PageIndex], enabled,
            snapshot => new PaginatedLayout(_backend).Arrange(snapshot, PaperSize.A4));
    }

    public PageAssistedPlan ArrangeAssistedConversion(Guid id)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var matches = Pages.Select((page, index) => (page, index))
            .Where(p => p.page.Roots.Any(r => r.PartId == id)).ToArray();
        if (matches.Length != 1) return PageAssistedPlan.Fail("単一ページに収まるパーツを選択してください。");
        return PageAssistedPlacement.Convert(_snapshot, matches[0].index, matches[0].page, id,
            snapshot => new PaginatedLayout(_backend).Arrange(snapshot, PaperSize.A4));
    }

    public PageAssistedPlan ArrangeAssistedMove(PageAssistedDrag drag, PaperRect desired)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!ReferenceEquals(drag.Snapshot, _snapshot))
            throw new InvalidOperationException("文書が変更されました。");
        return PageAssistedPlacement.Move(drag, desired, Pages[drag.PageIndex],
            snapshot => new PaginatedLayout(_backend).Arrange(snapshot, PaperSize.A4));
    }

    public byte[] RenderLayout(PageLayout page)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        const double scale = PreviewPixelsPerPoint;
        using var bitmap = new SKBitmap((int)Math.Ceiling(page.Paper.Width * scale),
            (int)Math.Ceiling(page.Paper.Height * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale((float)scale);
        _backend.Draw(canvas, page);
        canvas.Flush();
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException("プレビュー画像を生成できません。");
        return data.ToArray();
    }

    public PageTextTarget? HitTestText(int pageIndex, PaperPoint point)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageIndex < 0 || pageIndex >= Pages.Length) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return PageHitTesting.Find(Pages[pageIndex], _backend, point);
    }

    public PageInputRegion? InputRegion(int pageIndex, Guid partId, Guid? fieldId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pageIndex < 0 || pageIndex >= Pages.Length) throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return PageInputRegion.Find(Pages[pageIndex], _backend, partId, fieldId);
    }

    public string InputFontFamily(TextStyle style)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _backend.FontFamily(style.Kind);
    }

    public void ExportPdf(string outputPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var path = Path.GetFullPath(outputPath);
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("PDFの拡張子を指定してください。");
        AtomicJson.RejectLinks(path);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var document = SKDocument.CreatePdf(stream) ??
                    throw new IOException("PDFバックエンドを開始できません。"))
                {
                    foreach (var page in Pages)
                    {
                        var canvas = document.BeginPage((float)page.Paper.Width, (float)page.Paper.Height)
                            ?? throw new IOException("PDFページを作成できません。");
                        _backend.Draw(canvas, page);
                        document.EndPage();
                    }
                    document.Close();
                }
                stream.Flush(flushToDisk: true);
            }
            // Structural sanity check, not full PDF compliance or text extraction.
            using (var check = File.OpenRead(temp))
            {
                Span<byte> prefix = stackalloc byte[5];
                if (check.Length < 16) throw new InvalidDataException("PDFが不完全です。");
                check.ReadExactly(prefix);
                if (!prefix.SequenceEqual("%PDF-"u8)) throw new InvalidDataException("PDFヘッダーが不正です。");
                var tail = new byte[(int)Math.Min(1024, check.Length)];
                check.Position = check.Length - tail.Length;
                check.ReadExactly(tail);
                if (!System.Text.Encoding.ASCII.GetString(tail).TrimEnd().EndsWith("%%EOF", StringComparison.Ordinal))
                    throw new InvalidDataException("PDF終端が不正です。");
            }
            AtomicJson.RejectLinks(path);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend.Dispose();
    }
}
