using Writure.Core.Model;

namespace Writure.Core.Ports;

public interface IProjectStore
{
    IProjectLease Create(string parentDirectory, string name);
    IProjectLease Open(string entryPath);
}

// One exclusive writer lease for the lifetime of an editor.
public interface IProjectLease : IDisposable, IImageAssets
{
    string EntryPath { get; }
    ProjectSnapshot Snapshot { get; }
    void Save(ProjectSnapshot snapshot);
}
