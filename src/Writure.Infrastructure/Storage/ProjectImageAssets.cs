using Writure.Core.Ports;
using Writure.Infrastructure.Graphics;

namespace Writure.Infrastructure.Storage;

internal sealed class ProjectImageAssets(string entryPath) : IImageAssets
{
    private readonly string _directory = Path.Combine(Path.GetDirectoryName(entryPath)!, "assets");

    private string Resolve(string id)
    {
        if (!ImageAssetId.IsValid(id)) throw new InvalidDataException("Invalid asset ID.");
        var path = Path.Combine(_directory, id + ".png");
        AtomicJson.RejectLinks(path);
        return path;
    }

    public byte[] ReadImage(string id)
    {
        var path = Resolve(id);
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > ImageCodec.MaxBytes)
            throw new InvalidDataException("画像素材のサイズが不正です。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || ImageAssetId.FromBytes(bytes) != id)
            throw new InvalidDataException("画像素材のハッシュが一致しません。");
        return bytes;
    }

    public string StoreImage(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        // Copy mutable caller data before validation and writing.
        png = (byte[])png.Clone();
        using var bitmap = ImageCodec.DecodePng(png);
        var id = ImageAssetId.FromBytes(png);
        var path = Resolve(id);
        if (File.Exists(path)) { ReadImage(id); return id; }
        Directory.CreateDirectory(_directory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(png);
                stream.Flush(flushToDisk: true);
            }
            // Never overwrite immutable assets (including corrupt existing assets).
            File.Move(temp, path, overwrite: false);
            ReadImage(id);
            return id;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
