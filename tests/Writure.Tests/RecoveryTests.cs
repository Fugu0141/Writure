using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class RecoveryTests : IDisposable
{
    private readonly string _temp = RealTemp();
    private static string RealTemp()
    {
        var path = Directory.CreateTempSubdirectory("writure-recovery-").FullName;
        return OperatingSystem.IsMacOS() && (path.StartsWith("/var/") || path.StartsWith("/tmp/"))
            ? "/private" + path : path;
    }

    [Fact]
    public void DraftSurvivesLeaseCloseWithoutChangingSavedGeneration()
    {
        var store = new JsonProjectStore();
        string entry;
        using (var lease = store.Create(_temp, "Book"))
        {
            entry = lease.EntryPath;
            var original = File.ReadAllText(entry);
            var s = new DocumentSession(lease.Snapshot);
            s.ReplacePartText(s.Snapshot.Parts[0].Id, "未保存");
            var recovery = Assert.IsAssignableFrom<IProjectRecovery>(lease);
            recovery.WriteDraft(s.Snapshot);
            Assert.Equal(original, File.ReadAllText(entry));
        }
        using var reopened = store.Open(entry);
        var r = Assert.IsAssignableFrom<IProjectRecovery>(reopened);
        Assert.Equal("", reopened.Snapshot.Parts[0].Text);
        var draft = Assert.IsType<RecoveryDraft>(r.ReadDraft());
        Assert.True(draft.MatchesSavedGeneration);
        var session = new DocumentSession(reopened.Snapshot);
        session.RestoreContent(draft.Snapshot);
        Assert.True(session.IsDirty);
        Assert.Equal("未保存", session.Snapshot.Parts[0].Text);
        Assert.True(session.Undo());
        Assert.Equal("", session.Snapshot.Parts[0].Text);
        Assert.True(session.Redo());
        reopened.Save(session.Snapshot);
        r.DiscardDraft();
        Assert.False(r.HasDraft);
    }

    [Fact]
    public void RestoreOldGenerationCreatesNewRevisionAndPreservesCurrentUntilSave()
    {
        var store = new JsonProjectStore();
        using var lease = store.Create(_temp, "History");
        var s = new DocumentSession(lease.Snapshot);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "first"); lease.Save(s.Snapshot);
        s.ReplacePartText(id, "second"); lease.Save(s.Snapshot);
        var r = Assert.IsAssignableFrom<IProjectRecovery>(lease);
        var old = r.ListGenerations().Single(g => g.Revision == 1);
        s.RestoreContent(r.ReadGeneration(old.Id));
        Assert.Equal(3, s.Snapshot.Revision);
        Assert.Equal("first", s.Snapshot.Parts[0].Text);
        Assert.Equal("second", lease.Snapshot.Parts[0].Text);
        Assert.True(s.Undo());
        Assert.Equal("second", s.Snapshot.Parts[0].Text);
        Assert.Throws<InvalidDataException>(() => r.ReadGeneration("../other"));
    }

    [Fact]
    public void BrokenDraftDoesNotBlockNormalOpenOrSave()
    {
        var store = new JsonProjectStore();
        using var lease = store.Create(_temp, "Broken");
        var path = lease.EntryPath + ".recovery.json";
        File.WriteAllText(path, "invalid");
        var r = Assert.IsAssignableFrom<IProjectRecovery>(lease);
        Assert.Throws<System.Text.Json.JsonException>(() => r.ReadDraft());
        var s = new DocumentSession(lease.Snapshot);
        s.ReplacePartText(s.Snapshot.Parts[0].Id, "safe");
        lease.Save(s.Snapshot);
        Assert.Equal("invalid", File.ReadAllText(path));
        Assert.Equal("safe", lease.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void DraftFromAnotherGenerationIsNeverSilentlyApplied()
    {
        var store = new JsonProjectStore();
        using var lease = store.Create(_temp, "Stale");
        var s = new DocumentSession(lease.Snapshot);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "draft");
        var r = Assert.IsAssignableFrom<IProjectRecovery>(lease);
        r.WriteDraft(s.Snapshot);
        s.ReplacePartText(id, "saved"); lease.Save(s.Snapshot);
        Assert.False(r.ReadDraft()!.MatchesSavedGeneration);
        Assert.Equal("saved", lease.Snapshot.Parts[0].Text);
    }

    [Fact]
    public void DamagedHistoricalMarkerDoesNotHideOtherGenerations()
    {
        var store = new JsonProjectStore();
        using var lease = store.Create(_temp, "HistoryBroken");
        var s = new DocumentSession(lease.Snapshot);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "first"); lease.Save(s.Snapshot);
        s.ReplacePartText(id, "second"); lease.Save(s.Snapshot);
        var r = Assert.IsAssignableFrom<IProjectRecovery>(lease);
        var invalid = r.ListGenerations().Single(g => g.Revision == 0);
        var marker = Path.Combine(Path.GetDirectoryName(lease.EntryPath)!, "snapshots", invalid.Id, "generation.json");
        File.WriteAllText(marker, "{\"formatVersion\":999,\"projectId\":\"00000000-0000-0000-0000-000000000000\",\"generation\":\"invalid\"}");
        Assert.Equal(1, Assert.Single(r.ListGenerations()).Revision);
        Assert.Contains("999", File.ReadAllText(marker));
    }

    public void Dispose() => Directory.Delete(_temp, true);
}
