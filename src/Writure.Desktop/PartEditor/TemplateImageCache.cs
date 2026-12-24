using Avalonia.Media.Imaging;
using Writure.Core.Ports;

namespace Writure.Desktop.PartEditor;

// Keep bitmaps alive across canvas rebuilds and IL reparenting, then dispose with the window.
internal sealed class TemplateImageCache(Func<string, byte[]> read) : IDisposable
{
    private readonly Dictionary<string, Bitmap> _cache = new();
    public Bitmap? Get(string id)
    {
        if (_cache.TryGetValue(id, out var bitmap)) return bitmap;
        try
        {
            if (_cache.Count >= 64) return null;
            var bytes = read(id);
            if (ImageAssetId.FromBytes(bytes) != id) return null;
            // Check actual decoded dimensions using the bounded infrastructure decoder.
            using var checkedBitmap = Writure.Infrastructure.Graphics.ImageCodec.DecodePng(bytes);
            if (_cache.Values.Sum(b => (long)b.PixelSize.Width * b.PixelSize.Height) +
                (long)checkedBitmap.Width * checkedBitmap.Height > 32_000_000) return null;
            using var source = new MemoryStream(bytes);
            bitmap = new Bitmap(source);
            _cache.Add(id, bitmap);
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { return null; }
    }
    public void Dispose()
    {
        foreach (var bitmap in _cache.Values) bitmap.Dispose();
        _cache.Clear();
    }
}
