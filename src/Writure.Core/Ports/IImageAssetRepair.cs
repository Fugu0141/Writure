namespace Writure.Core.Ports;

public enum ImageAssetState { Healthy, Missing, Corrupt, Unavailable }
public sealed record ImageAssetHealth(string Id, ImageAssetState State, string? Diagnostic = null);

// Repair is a storage operation, not a document edit. The bytes must match the
// original content address; substituting a different image requires a new definition.
public interface IImageAssetRepair
{
    ImageAssetHealth InspectImage(string id);
    bool RepairImage(string id, byte[] png);
}
