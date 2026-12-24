using System.Collections.Immutable;
using Writure.Core.Editing;
using Writure.Core.Input;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Infrastructure.Publishing;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class LinkedDocumentTests
{
    private sealed class Measurer : ITextMeasurer
    {
        public LineMetrics GetMetrics(TextStyle style) => new(8, 2, 2);
        public TextExtent Measure(string text, TextStyle style) => new(text.Length * 10, 0, text.Length * 10);
    }
    private static readonly PaperSize Paper = new(110, 100, 5);
    private static LinkedTextRegion Region(double x, double y, double w, double h, int page = 0) =>
        new(Guid.NewGuid(), page, x, y, w, h);
    private static DocumentPart Chain(string text, params LinkedTextRegion[] regions) =>
        DocumentPart.Create(text: text) with { LinkedRegions = [.. regions] };
    private static ProjectSnapshot Book(params DocumentPart[] parts) =>
        ProjectSnapshot.Create("Book") with { Parts = [.. parts] };
    private static PaginatedLayoutResult Arrange(ProjectSnapshot snapshot, int limit = 2000) =>
        new PaginatedLayout(new Measurer()).Arrange(snapshot, Paper, limit);

    [Fact]
    public void FramesAndOverflowReserveSpaceButLegacyFreePaintsLast()
    {
        var chain = Chain("ABCDEFGHIJKLM", Region(0, 0, 40, 22), Region(0, 30, 40, 10));
        var ordinary = DocumentPart.Create(text: new string('N', 80));
        var free = DocumentPart.Create(text: "F") with { Placement = new(0, 0, 40) };
        var result = Arrange(Book(chain, ordinary, free));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(2, result.Pages.Length);
        var fragments = result.Pages.SelectMany(p => p.LinkedFragments).ToArray();
        Assert.Equal(3, fragments.Length);
        Assert.Equal(chain.Text, string.Concat(result.Pages.SelectMany(p => p.Lines)
            .Where(l => l.PartId == chain.Id).Select(l => l.Text)));
        Assert.Equal(ordinary.Text, string.Concat(result.Pages.SelectMany(p => p.Lines)
            .Where(l => l.PartId == ordinary.Id).Select(l => l.Text)));
        var first = result.Pages[0];
        Assert.Equal(51, first.Lines.First(l => l.PartId == ordinary.Id).X);
        Assert.Equal(free.Id, Assert.IsType<DrawLine>(first.Commands[^1]).PartId);
        Assert.DoesNotContain(first.Roots, r => r.PartId == chain.Id);
        Assert.Null(PageInputRegion.Find(first, new Measurer(), chain.Id, null));
        Assert.Null(fragments[^1].Fragment.RegionId);
        Assert.Equal(1, fragments[^1].Fragment.PageIndex);
        var index = new PagePartIndex(result.Pages);
        Assert.Equal(new[] { 0, 1 }, index.PagesForPart(chain.Id));
        Assert.Contains(index.TextTargets(1), t => t.PartId == chain.Id && t.Start == 12);
        var remaining = result.Pages[1].Lines.Where(l => l.PartId == ordinary.Id).ToArray();
        Assert.NotEmpty(remaining);
        Assert.All(remaining, l => Assert.True(l.Baseline - 8 >= 21 - 0.00001));
    }

    [Fact]
    public void LaterEmptyFrameDoesNotAdvanceOrdinaryFlow()
    {
        var empty = Chain("", Region(0, 0, 50, 20, 3));
        var ordinary = DocumentPart.Create(text: "Normal");
        var result = Arrange(Book(empty, ordinary));
        Assert.True(result.IsSuccess, result.Diagnostic);
        Assert.Equal(4, result.Pages.Length);
        Assert.Equal(ordinary.Id, Assert.Single(result.Pages[0].Lines).PartId);
        Assert.Empty(result.Pages[3].Commands);
        Assert.Equal(empty.Id, Assert.Single(result.Pages[3].LinkedFragments).PartId);
        Assert.Equal(new[] { 3 }, new PagePartIndex(result.Pages).PagesForPart(empty.Id));
    }

    [Fact]
    public void MultipleChainsAndAssistedRootCoexist()
    {
        var a = Chain("ABCDEFGHIJKLMNOPQRSTUVWXYZ", Region(0, 0, 40, 10));
        var b = Chain("B", Region(60, 0, 40, 10, 1));
        var figure = DocumentPart.Create(text: "F") with { Placement = new(70, 30, 30, 0, true) };
        var result = Arrange(Book(a, b, figure));
        Assert.True(result.IsSuccess, result.Diagnostic);
        var overflow = result.Pages[1].LinkedFragments.Single(f => f.PartId == a.Id).Fragment;
        Assert.Null(overflow.RegionId);
        Assert.Equal(5, overflow.Lines[0].X);
        Assert.Equal(54, overflow.Lines[0].InputWidth);
        Assert.Equal(65, result.Pages[1].Lines.Single(l => l.PartId == b.Id).X);
        Assert.Equal(a.Text, string.Concat(result.Pages.SelectMany(p => p.Lines)
            .Where(l => l.PartId == a.Id).Select(l => l.Text)));
        Assert.Equal(figure.Id, Assert.Single(result.Pages[0].Roots).PartId);
    }

    [Fact]
    public void InvalidGeometryOrCapacityFailsWithoutPartialPages()
    {
        var chain = Chain("ABCDEFGHI", Region(0, 0, 40, 10));
        var figure = DocumentPart.Create(text: "F") with { Placement = new(10, 0, 30, 0, true) };
        Assert.Empty(Arrange(Book(chain, figure)).Pages);
        Assert.Empty(Arrange(Book(chain), 1).Pages);
        Assert.Empty(Arrange(Book(chain with { LinkedRegions = [Region(90, 0, 40, 10)] })).Pages);
        Assert.Throws<InvalidDataException>(() => Book(chain, Chain("B", Region(10, 0, 30, 10))).Validate());
        Assert.Throws<InvalidDataException>(() => Book(chain with { Size = new(40, 10) }).Validate());
        Assert.Throws<InvalidDataException>(() => Book(chain with { LinkedRegions = [] }).Validate());
    }

    [Fact]
    public void RegionEditAndTextEditAreIndependentUndoEntries()
    {
        var body = DocumentPart.Create(text: "ABC");
        var session = new DocumentSession(Book(body));
        var before = session.Snapshot;
        ImmutableArray<LinkedTextRegion> regions = [Region(0, 0, 60, 10), Region(0, 20, 30, 10)];
        session.SetLinkedRegions(before, body.Id, regions);
        var linked = session.Snapshot;
        Assert.Equal(body.Text, linked.Parts[0].Text);
        session.ReplacePartText(body.Id, "# ", interpretTrigger: true);
        Assert.Equal(PartKind.Body, session.Snapshot.Parts[0].Kind);
        Assert.Equal("# ", session.Snapshot.Parts[0].Text);
        Assert.Empty(InputCompletion.Suggest(session.Snapshot.Parts[0], session.Snapshot));
        Assert.Throws<ArgumentException>(() => session.SplitBody(session.Snapshot, body.Id, 1));
        Assert.Throws<InvalidOperationException>(() => session.SetLinkedRegions(before, body.Id, null));
        Assert.True(session.Undo());
        Assert.True(linked.DocumentEquals(session.Snapshot));
        Assert.True(session.Undo());
        Assert.True(before.DocumentEquals(session.Snapshot));
        Assert.True(session.Redo());
        Assert.True(session.Snapshot.Parts[0].LinkedRegions!.Value.SequenceEqual(regions));
    }

    [Fact]
    public void StorageRecoveryRescueAndDowngradePreserveRegions()
    {
        var dir = RealTemp();
        try
        {
            var store = new JsonProjectStore();
            string entry;
            ProjectSnapshot linked;
            ImmutableArray<LinkedTextRegion> frames = [Region(0, 0, 100, 30), Region(0, 40, 50, 20)];
            using (var lease = store.Create(dir, "Saved"))
            {
                entry = lease.EntryPath;
                var session = new DocumentSession(lease.Snapshot);
                var id = session.Snapshot.Parts[0].Id;
                session.ReplacePartText(id, "One source");
                session.SetLinkedRegions(session.Snapshot, id, frames);
                linked = session.Snapshot;
                var recovery = (IProjectRecovery)lease;
                recovery.WriteDraft(linked);
                Assert.Contains("\"formatVersion\": 13", File.ReadAllText(entry + ".recovery.json"));
                Assert.True(linked.ContentEquals(recovery.ReadDraft()!.Snapshot));
                var draft = File.ReadAllText(entry + ".recovery.json");
                File.WriteAllText(entry + ".recovery.json", draft.Replace("\"formatVersion\": 13", "\"formatVersion\": 12"));
                Assert.Throws<InvalidDataException>(() => recovery.ReadDraft());
                File.WriteAllText(entry + ".recovery.json", draft);
                lease.Save(linked);
                Assert.Contains("\"formatVersion\": 13", File.ReadAllText(entry));
            }
            var candidate = Assert.Single(store.Scan(entry).Candidates.Where(c => c.IsDraft));
            using (var copy = store.RescueCopy(entry, candidate, dir, "Copy").Lease)
                Assert.True(copy.Snapshot.Parts[0].LinkedRegions!.Value.SequenceEqual(frames));
            using (var lease = store.Open(entry))
            {
                Assert.True(linked.ContentEquals(lease.Snapshot));
                var session = new DocumentSession(lease.Snapshot);
                session.SetLinkedRegions(session.Snapshot, session.Snapshot.Parts[0].Id, null);
                lease.Save(session.Snapshot);
                Assert.Contains("\"formatVersion\": 11", File.ReadAllText(entry));
                Assert.Null(lease.Snapshot.Parts[0].LinkedRegions);
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PreparedPreviewAndPdfUseIntegratedLinkedLines()
    {
        var chain = Chain(new string('A', 150), Region(0, 0, 100, 30), Region(0, 40, 50, 30));
        using var publication = PreparedPublication.Create(Book(chain));
        Assert.True(publication.Pages.Length > 1);
        Assert.Equal(chain.Text, string.Concat(publication.Pages.SelectMany(p => p.Lines).Select(l => l.Text)));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, publication.RenderPreview(0).Take(8).ToArray());
        var dir = RealTemp();
        try
        {
            var path = Path.Combine(dir, "linked.pdf");
            publication.ExportPdf(path);
            var pdf = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
            Assert.Equal(publication.Pages.Length, System.Text.RegularExpressions.Regex.Matches(pdf, @"/Type\s*/Page\b").Count);
            Assert.EndsWith("%%EOF", pdf.TrimEnd());
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string RealTemp()
    {
        var path = Directory.CreateTempSubdirectory("writure-linked-").FullName;
        return OperatingSystem.IsMacOS() && (path.StartsWith("/var/") || path.StartsWith("/tmp/"))
            ? "/private" + path : path;
    }
}
