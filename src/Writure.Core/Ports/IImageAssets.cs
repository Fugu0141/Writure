namespace Writure.Core.Ports;

// Content-addressed, immutable project assets. Paths never enter the document model.
public static class ImageAssetId
{
    public static bool IsValid(string? id) => id is { Length: 64 } &&
        id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static string FromBytes(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
}

public interface IImageAssets
{
    byte[] ReadImage(string id);
    string StoreImage(byte[] png);
}
