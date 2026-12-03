using Writure.Core.Model;

namespace Writure.Core.Ports;

public sealed record RescueCandidate(string Id, Guid ProjectId, string Name, long Revision,
    DateTimeOffset WrittenAt, bool IsDraft);
public sealed record RescueScan(IReadOnlyList<RescueCandidate> Candidates, IReadOnlyList<string> Diagnostics);
public sealed record RescueResult(IProjectLease Lease, IReadOnlyList<string> MissingAssets);

// Independent from normal opening and saving. The source is never repaired in place.
public interface IProjectRescue
{
    RescueScan Scan(string sourceEntryPath);
    RescueResult RescueCopy(string sourceEntryPath, RescueCandidate candidate, string destinationParent, string name);
}
