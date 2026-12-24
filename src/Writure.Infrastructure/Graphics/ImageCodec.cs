using SkiaSharp;

namespace Writure.Infrastructure.Graphics;

public static class ImageCodec
{
    public const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxDimension = 8192;
    private const long MaxPixels = 8_000_000;

    public static byte[] ReadSource(string path) => Normalize(ReadSourceBytes(path));

    public static byte[] ReadSourceBytes(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length <= 0 || stream.Length > MaxBytes)
            throw new InvalidDataException("画像ファイルのサイズが上限を超えています。");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("画像ファイルが読み込み中に変更されました。");
        return bytes;
    }

    // Decode into a bounded bitmap before accepting the asset. Re-encode into PNG
    // to avoid depending on the source extension or metadata.
    public static byte[] Normalize(byte[] source)
    {
        using var bitmap = Decode(source, false);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("PNGへの変換に失敗しました。");
        if (encoded.Size > MaxBytes) throw new InvalidDataException("変換後の画像が大きすぎます。");
        return encoded.ToArray();
    }

    public static SKBitmap DecodePng(byte[] bytes) => Decode(bytes, true);

    private static SKBitmap Decode(byte[] bytes, bool pngOnly)
    {
        if (bytes.Length == 0 || bytes.Length > MaxBytes)
            throw new InvalidDataException("画像ファイルのサイズが不正です。");
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("画像を読み込めません。");
        if (codec.EncodedFormat != SKEncodedImageFormat.Png &&
            (pngOnly || codec.EncodedFormat != SKEncodedImageFormat.Jpeg))
            throw new InvalidDataException("PNGまたはJPEG画像を選択してください。");
        // Do not silently misorient EXIF-rotated JPEGs or discard animation.
        if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft || codec.FrameCount > 1)
            throw new InvalidDataException("回転情報付き画像またはアニメーション画像には未対応です。");
        var width = codec.Info.Width;
        var height = codec.Info.Height;
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension ||
            (long)width * height > MaxPixels)
            throw new InvalidDataException("画像のピクセル数が上限を超えています。");
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        try
        {
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("画像データが不完全です。");
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }
}
