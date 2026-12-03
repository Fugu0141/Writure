using Writure.Core.Editing;
using Writure.Core.Model;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class ProjectTests : IDisposable
{
    private readonly string _temp = CreateRealTempDirectory();
    private readonly JsonProjectStore _store = new();

    // macOS commonly exposes /var and /tmp through symbolic links.
    // The store deliberately rejects link traversal, so use a physical test path.
    private static string CreateRealTempDirectory()
    {
        var path = Directory.CreateTempSubdirectory("writure-test-").FullName;
        if (OperatingSystem.IsMacOS() &&
            (path.StartsWith("/var/", StringComparison.Ordinal) ||
             path.StartsWith("/tmp/", StringComparison.Ordinal)))
            return "/private" + path;
        return path;
    }

    [Theory]
    [InlineData("")]
    [InlineData("../escape")]
    [InlineData("CON.txt")]
    [InlineData("name.")]
    [InlineData(" name")]
    public void InvalidNamesAreRejected(string name) =>
        Assert.Throws<ArgumentException>(() => _store.Create(_temp, name));

    [Fact]
    public void JapaneseTextRoundTripsAndKeepsPreviousGeneration()
    {
        string entry;
        using (var project = _store.Create(_temp, "Unity入門"))
        {
            entry = project.EntryPath;
            Assert.Equal(Path.Combine(_temp, "Unity入門", "Unity入門.writure"), entry);
            var session = new DocumentSession(project.Snapshot);
            session.ReplaceText("日本語\n第二段落");
            Assert.True(session.IsDirty);
            project.Save(session.Snapshot);
            session.MarkSaved(session.Snapshot.Revision);
            Assert.False(session.IsDirty);
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(_temp, "Unity入門", "snapshots")).Length);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal("日本語\n第二段落", reopened.Snapshot.Text);
        Assert.Equal(1L, reopened.Snapshot.Revision);
    }

    [Fact]
    public void ExistingProjectIsNeverOverwritten()
    {
        using var project = _store.Create(_temp, "Book");
        var manifest = File.ReadAllText(project.EntryPath);
        Assert.Throws<IOException>(() => _store.Create(_temp, "Book"));
        Assert.Equal(manifest, File.ReadAllText(project.EntryPath));
    }

    [Fact]
    public void SecondWriterIsRejected()
    {
        using var project = _store.Create(_temp, "Book");
        Assert.ThrowsAny<IOException>(() => _store.Open(project.EntryPath));
    }

    [Fact]
    public void ChangedManifestPreventsSave()
    {
        using var project = _store.Create(_temp, "Book");
        var original = File.ReadAllText(project.EntryPath);
        File.WriteAllText(project.EntryPath, original.Replace("\"formatVersion\": 1", "\"formatVersion\": 99"));
        Assert.Throws<InvalidDataException>(() => project.Save(project.Snapshot with { Text = "new", Revision = 1 }));
        Assert.Contains("99", File.ReadAllText(project.EntryPath));
        Assert.Equal("", project.Snapshot.Text);
    }

    [Fact]
    public void IndexDeduplicatesAndRemovalDoesNotDeleteProject()
    {
        using var project = _store.Create(_temp, "Book");
        var indexPath = Path.Combine(_temp, "index.json");
        var recent = new RecentProjects(indexPath);
        recent.Register("Book", project.EntryPath);
        recent.Register("Book", project.EntryPath);
        var reload = new RecentProjects(indexPath);
        reload.Load();
        Assert.Single(reload.Items);
        reload.Remove(project.EntryPath);
        Assert.Empty(reload.Items);
        Assert.True(File.Exists(project.EntryPath));
    }

    [Fact]
    public void BadIndexDoesNotAffectProject()
    {
        using var project = _store.Create(_temp, "Book");
        var index = Path.Combine(_temp, "index.json");
        File.WriteAllText(index, "invalid");
        Assert.Throws<System.Text.Json.JsonException>(() => new RecentProjects(index).Load());
        project.Save(project.Snapshot with { Text = "ok", Revision = 1 });
        Assert.Equal("ok", project.Snapshot.Text);
    }

    [Fact]
    public void MissingManifestFieldsAreRejected()
    {
        string entry;
        using (var project = _store.Create(_temp, "Book"))
            entry = project.EntryPath;
        File.WriteAllText(entry, "{}");
        Assert.Throws<System.Text.Json.JsonException>(() => _store.Open(entry));
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);
}
