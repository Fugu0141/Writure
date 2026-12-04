using Writure.Core.Model;

namespace Writure.Core.Ports;

public sealed record RecoveryDraft(ProjectSnapshot Snapshot, DateTimeOffset WrittenAt, bool MatchesSavedGeneration);
public sealed record SavedGeneration(string Id, long Revision, DateTimeOffset WrittenAt);

// Optional capability: an editor can still save through IProjectLease if
// recovery is unavailable. Never implicitly restore or delete a draft.
public interface IProjectRecovery
{
    bool HasDraft { get; }
    RecoveryDraft? ReadDraft();
    void WriteDraft(ProjectSnapshot snapshot);
    void DiscardDraft();
    IReadOnlyList<SavedGeneration> ListGenerations();
    ProjectSnapshot ReadGeneration(string id);
}
