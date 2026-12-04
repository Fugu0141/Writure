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
            session.ReplacePartText(session.Snapshot.Parts[0].Id, "日本語\n第二段落");
            Assert.True(session.IsDirty);
            project.Save(session.Snapshot);
            session.MarkSaved(session.Snapshot.Revision);
            Assert.False(session.IsDirty);
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(_temp, "Unity入門", "snapshots")).Length);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal("日本語\n第二段落", reopened.Snapshot.Parts[0].Text);
        Assert.Equal(1L, reopened.Snapshot.Revision);
    }


    [Fact]
    public void SpatialFlowSettingIsUndoableAndRoundTrips()
    {
        string entry;
        using (var project = _store.Create(_temp, "Spatial"))
        {
            entry = project.EntryPath;
            var s = new DocumentSession(project.Snapshot);
            Assert.False(s.Snapshot.SpatialFlow);
            s.SetSpatialFlow(true);
            Assert.True(s.IsDirty);
            Assert.True(s.Undo());
            Assert.False(s.Snapshot.SpatialFlow);
            Assert.True(s.Redo());
            project.Save(s.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.True(reopened.Snapshot.SpatialFlow);
        Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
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
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(original)!.AsObject();
        manifest["formatVersion"] = 99;
        var changed = manifest.ToJsonString();
        File.WriteAllText(project.EntryPath, changed);
        Assert.Throws<InvalidDataException>(() => project.Save(project.Snapshot with { Parts = [project.Snapshot.Parts[0] with { Text = "new" }], Revision = 1 }));
        Assert.Equal(changed, File.ReadAllText(project.EntryPath));
        Assert.Equal("", project.Snapshot.Parts[0].Text);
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
        project.Save(project.Snapshot with { Parts = [project.Snapshot.Parts[0] with { Text = "ok" }], Revision = 1 });
        Assert.Equal("ok", project.Snapshot.Parts[0].Text);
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

    [Fact]
    public void LegacyTextMigratesWithoutReinterpretation()
    {
        var id = Guid.NewGuid();
        var generation = Guid.NewGuid().ToString("N");
        var root = Path.Combine(_temp, "Legacy");
        var documents = Path.Combine(root, "snapshots", generation, "documents");
        Directory.CreateDirectory(documents);
        var entry = Path.Combine(root, "Legacy.writure");
        var oldText = "# 見出しではない\r\n本文";
        File.WriteAllText(entry, System.Text.Json.JsonSerializer.Serialize(new
        { formatVersion = 1, projectId = id, generation }));
        var oldDocument = Path.Combine(documents, "document.json");
        File.WriteAllText(oldDocument, System.Text.Json.JsonSerializer.Serialize(new
        { projectId = id, name = "Legacy", revision = 3, text = oldText }));
        var oldBytes = File.ReadAllText(oldDocument);
        using (var project = _store.Open(entry))
        {
            Assert.Equal(PartKind.Body, project.Snapshot.Parts[0].Kind);
            Assert.Equal(oldText, project.Snapshot.Parts[0].Text);
            Assert.Contains("\"formatVersion\":1", File.ReadAllText(entry));
            project.Save(project.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(oldText, reopened.Snapshot.Parts[0].Text);
        Assert.Equal(id, reopened.Snapshot.Parts[0].Id);
        Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
        Assert.Equal(oldBytes, File.ReadAllText(oldDocument));
    }

    [Fact]
    public void MultiplePartsRoundTripWithIdentityAndOrder()
    {
        string entry;
        ProjectSnapshot expected;
        using (var project = _store.Create(_temp, "Parts"))
        {
            entry = project.EntryPath;
            var session = new DocumentSession(project.Snapshot);
            var first = session.Snapshot.Parts[0].Id;
            session.ReplacePartText(first, "本文");
            var heading = session.InsertAfter(first, PartKind.Heading);
            session.ReplacePartText(heading, "見出し");
            expected = session.Snapshot;
            project.Save(expected);
        }
        using var reopened = _store.Open(entry);
        Assert.True(expected.ContentEquals(reopened.Snapshot));
    }

    [Fact]
    public void FixedPlacementSurvivesSaveAndReopen()
    {
        string entry;
        using (var project = _store.Create(_temp, "Free"))
        {
            entry = project.EntryPath;
            var session = new DocumentSession(project.Snapshot);
            var id = session.Snapshot.Parts[0].Id;
            session.SetPlacement(session.Snapshot.Revision, id, new FixedPlacement(10, 20, 180, 2));
            project.Save(session.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(new FixedPlacement(10, 20, 180, 2), reopened.Snapshot.Parts[0].Placement);
    }

    [Fact]
    public void VersionTwoPartsOpenWithoutChangingTextOrIds()
    {
        var id = Guid.NewGuid();
        var partId = Guid.NewGuid();
        var generation = Guid.NewGuid().ToString("N");
        var root = Path.Combine(_temp, "V2");
        var documents = Path.Combine(root, "snapshots", generation, "documents");
        Directory.CreateDirectory(documents);
        var entry = Path.Combine(root, "V2.writure");
        File.WriteAllText(entry, System.Text.Json.JsonSerializer.Serialize(new
        { formatVersion = 2, projectId = id, generation }));
        File.WriteAllText(Path.Combine(documents, "document.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            { projectId = id, name = "V2", revision = 5,
              parts = new[] { new { id = partId, kind = 1, text = "旧見出し" } } }));
        using var project = _store.Open(entry);
        Assert.Equal(new DocumentPart(partId, PartKind.Heading, "旧見出し"), project.Snapshot.Parts[0]);
        project.Save(project.Snapshot);
        Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
        Assert.True(File.Exists(Path.Combine(documents, "document.json")));
    }

    [Fact]
    public void InputRulesRoundTripWithTemplateTarget()
    {
        string entry;
        using (var project = _store.Create(_temp, "Rules"))
        {
            entry = project.EntryPath;
            var session = new DocumentSession(project.Snapshot);
            var template = new Writure.Core.Templates.TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 60,
                [new(Guid.NewGuid(), Writure.Core.Templates.ElementKind.Text, 0, 0, 100, 60, 0xff000000, "", "body")]);
            session.RegisterTemplate(template);
            session.SetInputRule(new Writure.Core.Input.InputRule("#", template.Id), true);
            session.SetInputRule(new Writure.Core.Input.InputRule("!heading", null));
            project.Save(session.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(2, reopened.Snapshot.RuleOverrides.Length);
        var s = new DocumentSession(reopened.Snapshot);
        var id = s.Snapshot.Parts[0].Id;
        s.ReplacePartText(id, "!heading", true);
        Assert.Equal(PartKind.Heading, s.ReplacePartText(id, "!heading ", true).Kind);
        var next = s.InsertAfter(id, PartKind.Body);
        s.ReplacePartText(next, "#", true);
        Assert.Equal(reopened.Snapshot.Definitions.Single().Reference, s.ReplacePartText(next, "# ", true).Template);
    }

    [Fact]
    public void VersionSixOpensWithDefaultRuleAndMigratesWithoutOverwritingGeneration()
    {
        var id = Guid.NewGuid();
        var partId = Guid.NewGuid();
        var generation = Guid.NewGuid().ToString("N");
        var root = Path.Combine(_temp, "V6");
        var documents = Path.Combine(root, "snapshots", generation, "documents");
        Directory.CreateDirectory(documents);
        var entry = Path.Combine(root, "V6.writure");
        File.WriteAllText(entry, System.Text.Json.JsonSerializer.Serialize(new
        { formatVersion = 6, projectId = id, generation }));
        var original = Path.Combine(documents, "document.json");
        File.WriteAllText(original, System.Text.Json.JsonSerializer.Serialize(new
        {
            projectId = id, name = "V6", revision = 5,
            parts = new[] { new { id = partId, kind = 0, text = "# literal" } }
        }));
        var bytes = File.ReadAllText(original);
        using (var project = _store.Open(entry))
        {
            Assert.Empty(project.Snapshot.RuleOverrides);
            Assert.Equal("# literal", project.Snapshot.Parts[0].Text);
            Assert.Equal("#", Writure.Core.Input.InputRules.Effective(project.Snapshot).Single().Token);
            project.Save(project.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(partId, reopened.Snapshot.Parts[0].Id);
        Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
        Assert.Equal(bytes, File.ReadAllText(original));
    }

    [Fact]
    public void FieldSettingsRoundTripWithoutEnteringDocumentText()
    {
        string entry;
        using (var project = _store.Create(_temp, "Fields"))
        {
            entry = project.EntryPath;
            var s = new DocumentSession(project.Snapshot);
            var element = new Writure.Core.Templates.TemplateElement(Guid.NewGuid(), Writure.Core.Templates.ElementKind.Text,
                0, 0, 100, 30, 0xff000000, "", "body", Placeholder: "入力してください", IsDefaultInput: true);
            var definition = new Writure.Core.Templates.TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 30, [element]);
            s.RegisterTemplate(definition);
            s.InsertTemplate(null, definition.Reference);
            project.Save(s.Snapshot);
        }
        using var reopened = _store.Open(entry);
        var field = reopened.Snapshot.Definitions.Single().DefaultInput()!;
        Assert.Equal("入力してください", field.Placeholder);
        Assert.True(field.IsDefaultInput);
        Assert.Equal("", reopened.Snapshot.Parts[0].FieldValues!.Value[0].Text);
    }

    [Fact]
    public void TemplateVersionsAndOldInstancesSurviveSaveAndReopen()
    {
        string entry;
        using (var project = _store.Create(_temp, "Versions"))
        {
            entry = project.EntryPath;
            var s = new DocumentSession(project.Snapshot);
            var field = new Writure.Core.Templates.TemplateElement(Guid.NewGuid(), Writure.Core.Templates.ElementKind.Text,
                0, 0, 100, 30, 0xff000000, "", "body");
            var t = new Writure.Core.Templates.TemplateDefinition(Guid.NewGuid(), 1, "Note", 100, 30, [field]);
            s.RegisterTemplate(t);
            var a = s.InsertTemplate(null, t.Reference);
            s.ReplaceFieldText(a, field.Id, "old");
            var newer = t with { Version = 2, Name = "Point" };
            s.RegisterTemplateVersion(newer);
            var b = s.InsertTemplate(a, newer.Reference);
            s.ReplaceFieldText(b, field.Id, "new");
            project.Save(s.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(2, reopened.Snapshot.Definitions.Length);
        Assert.Equal(1, reopened.Snapshot.Parts[0].Template!.Version);
        Assert.Equal(2, reopened.Snapshot.Parts[1].Template!.Version);
        Assert.Equal("old", reopened.Snapshot.Parts[0].FieldValues!.Value[0].Text);
        Assert.Equal("new", reopened.Snapshot.Parts[1].FieldValues!.Value[0].Text);
    }

    [Fact]
    public void VersionEightFixedPlacementDefaultsToPageOne()
    {
        var id = Guid.NewGuid();
        var part = Guid.NewGuid();
        var generation = Guid.NewGuid().ToString("N");
        var root = Path.Combine(_temp, "V8");
        var documents = Path.Combine(root, "snapshots", generation, "documents");
        Directory.CreateDirectory(documents);
        var entry = Path.Combine(root, "V8.writure");
        File.WriteAllText(entry, System.Text.Json.JsonSerializer.Serialize(new
        { formatVersion = 8, projectId = id, generation }));
        var original = Path.Combine(documents, "document.json");
        File.WriteAllText(original, System.Text.Json.JsonSerializer.Serialize(new
        {
            projectId = id, name = "V8", revision = 3,
            parts = new[] { new { id = part, kind = 0, text = "固定", placement = new { x = 10, y = 20, width = 180 } } }
        }));
        var bytes = File.ReadAllText(original);
        using (var project = _store.Open(entry))
        {
            Assert.Equal(new FixedPlacement(10, 20, 180), project.Snapshot.Parts[0].Placement);
            project.Save(project.Snapshot);
        }
        using var reopened = _store.Open(entry);
        Assert.Equal(0, reopened.Snapshot.Parts[0].Placement!.PageIndex);
        Assert.Equal(bytes, File.ReadAllText(original));
        Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
    }

    public void Dispose() => Directory.Delete(_temp, recursive: true);
}
