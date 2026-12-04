using Writure.Core.Editing;
using Writure.Core.Ports;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class ProjectRescueTests : IDisposable
{
    private readonly string _temp = RealTemp();
    private static string RealTemp()
    {
        var path = Directory.CreateTempSubdirectory("writure-rescue-").FullName;
        return OperatingSystem.IsMacOS() && (path.StartsWith("/var/") || path.StartsWith("/tmp/"))
            ? "/private" + path : path;
    }

    [Fact]
    public void BrokenEntryRescuesDraftToNewIdentityWithoutChangingSource()
    {
        var store = new JsonProjectStore();
        string entry; Guid originalId;
        using (var lease = store.Create(_temp, "Book"))
        {
            entry = lease.EntryPath; originalId = lease.Snapshot.ProjectId;
            var s = new DocumentSession(lease.Snapshot);
            s.ReplacePartText(s.Snapshot.Parts[0].Id, "saved");
            lease.Save(s.Snapshot);
            s.ReplacePartText(s.Snapshot.Parts[0].Id, "unsaved");
            ((IProjectRecovery)lease).WriteDraft(s.Snapshot);
        }
        File.WriteAllText(entry, "broken");
        var sidecar = File.ReadAllText(entry + ".recovery.json");
        var candidates = store.Scan(entry).Candidates;
        var draft = Assert.Single(candidates.Where(c => c.IsDraft));
        var result = store.RescueCopy(entry, draft, _temp, "Recovered");
        using var copy = result.Lease;
        Assert.NotEqual(originalId, copy.Snapshot.ProjectId);
        Assert.Equal("unsaved", copy.Snapshot.Parts[0].Text);
        Assert.Equal(0, copy.Snapshot.Revision);
        Assert.Empty(result.MissingAssets);
        Assert.Equal("broken", File.ReadAllText(entry));
        Assert.Equal(sidecar, File.ReadAllText(entry + ".recovery.json"));
        Assert.Throws<IOException>(() => store.RescueCopy(entry, draft, _temp, "Recovered"));
    }

    [Fact]
    public void MissingEntryAndCorruptGenerationDoNotHideValidGeneration()
    {
        var store = new JsonProjectStore();
        string entry; string damaged;
        using (var lease = store.Create(_temp, "Book"))
        {
            entry = lease.EntryPath;
            var s = new DocumentSession(lease.Snapshot);
            s.ReplacePartText(s.Snapshot.Parts[0].Id, "saved");
            lease.Save(s.Snapshot);
            damaged = ((IProjectRecovery)lease).ListGenerations().Single().Id;
        }
        File.Delete(entry);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(entry)!, "snapshots", damaged, "generation.json"), "bad");
        var scan = store.Scan(entry);
        Assert.NotEmpty(scan.Diagnostics);
        var candidate = Assert.Single(scan.Candidates);
        var result = store.RescueCopy(entry, candidate, _temp, "Rescued");
        using var copy = result.Lease;
        Assert.Equal("saved", copy.Snapshot.Parts[0].Text);
        Assert.False(File.Exists(entry));
    }

    [Fact]
    public void FutureFormatAndOpenWriterAreNotBypassed()
    {
        var store = new JsonProjectStore();
        string entry;
        using (var lease = store.Create(_temp, "Book"))
        {
            entry = lease.EntryPath;
            Assert.ThrowsAny<IOException>(() => store.Scan(entry));
        }
        File.WriteAllText(entry, "{\"formatVersion\":999}");
        Assert.Throws<NotSupportedException>(() => store.Scan(entry));
    }

    public void Dispose() => Directory.Delete(_temp, true);
}
