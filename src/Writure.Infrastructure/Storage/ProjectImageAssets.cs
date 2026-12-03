using Writure.Core.Ports;
using Writure.Infrastructure.Graphics;

namespace Writure.Infrastructure.Storage;

internal sealed class ProjectImageAssets(string entryPath) : IImageAssets, IImageAssetRepair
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

    public ImageAssetHealth InspectImage(string id)
    {
        if (!ImageAssetId.IsValid(id)) throw new InvalidDataException("Invalid asset ID.");
        try
        {
            using var bitmap = ImageCodec.DecodePng(ReadImage(id));
            return new(id, ImageAssetState.Healthy);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return new(id, ImageAssetState.Missing, ex.Message); }
        catch (InvalidDataException ex)
        { return new(id, ImageAssetState.Corrupt, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new(id, ImageAssetState.Unavailable, ex.Message); }
    }

    public bool RepairImage(string id, byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (!ImageAssetId.IsValid(id)) throw new InvalidDataException("Invalid asset ID.");
        if (png.Length > ImageCodec.MaxBytes) throw new InvalidDataException("画像サイズが上限を超えています。");
        png = (byte[])png.Clone();
        if (ImageAssetId.FromBytes(png) != id)
            throw new InvalidDataException("元の画像と識別子が一致しません。異なる画像には新版の定義を使用してください。");
        using var bitmap = ImageCodec.DecodePng(png);
        var path = Resolve(id);
        var state = InspectImage(id).State;
        if (state == ImageAssetState.Healthy) return false;
        if (state == ImageAssetState.Unavailable)
            throw new IOException("素材に安全にアクセスできません。");
        if (state == ImageAssetState.Missing)
        {
            StoreImage(png);
            return true;
        }

        // Preserve the damaged file before atomically replacing it with the
        // verified original bytes. A failed copy leaves the source untouched.
        var quarantine = Path.Combine(_directory, "quarantine");
        AtomicJson.RejectLinks(quarantine);
        Directory.CreateDirectory(quarantine);
        var backup = Path.Combine(quarantine, id + "." + Guid.NewGuid().ToString("N") + ".damaged");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(png);
                stream.Flush(flushToDisk: true);
            }
            AtomicJson.RejectLinks(path);
            AtomicJson.RejectLinks(backup);
            File.Copy(path, backup, overwrite: false);
            File.Move(temp, path, overwrite: true);
            ReadImage(id);
            return true;
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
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
