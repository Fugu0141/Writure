using SkiaSharp;
using Writure.Core.Editing;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Ports;
using Writure.Core.Templates;
using Writure.Infrastructure.Graphics;
using Writure.Infrastructure.Publishing;
using Writure.Infrastructure.Storage;
using Xunit;

namespace Writure.Tests;

public sealed class ImageAssetTests : IDisposable
{
    private readonly string _root = RealTemp();
    private static string RealTemp()
    {
        var path = Directory.CreateTempSubdirectory("writure-image-").FullName;
        return OperatingSystem.IsMacOS() && (path.StartsWith("/var/") || path.StartsWith("/tmp/"))
            ? "/private" + path : path;
    }

    private static byte[] Png()
    {
        using var bitmap = new SKBitmap(12, 8);
        bitmap.Erase(SKColors.Blue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return ImageCodec.Normalize(data.ToArray());
    }

    private static TemplateDefinition Template(string id) => new(Guid.NewGuid(), 1, "Picture", 80, 50,
        [new(Guid.NewGuid(), ElementKind.Image, 0, 0, 80, 50, 0xff000000, "", null, ImageId: id)]);

    [Fact]
    public void DeduplicatedAssetRoundTripsAndPublishes()
    {
        var store = new JsonProjectStore();
        string entry, id;
        using (var lease = store.Create(_root, "Book"))
        {
            entry = lease.EntryPath;
            var png = Png();
            id = lease.StoreImage(png);
            Assert.Equal(ImageAssetId.FromBytes(png), id);
            Assert.Equal(id, lease.StoreImage(png));
            Assert.Single(Directory.GetFiles(Path.Combine(_root, "Book", "assets")));
            var session = new DocumentSession(lease.Snapshot);
            var template = Template(id);
            session.RegisterTemplate(template);
            session.InsertTemplate(null, template.Reference);
            lease.Save(session.Snapshot);
        }
        using var reopened = store.Open(entry);
        Assert.Equal(id, reopened.Snapshot.Definitions[0].Elements[0].ImageId);
        using var publication = PreparedPublication.Create(reopened.Snapshot, reopened);
        Assert.IsType<DrawImage>(publication.Page.Commands[0]);
        Assert.NotEmpty(publication.RenderPreview());
        var path = Path.Combine(_root, "image.pdf");
        publication.ExportPdf(path);
        Assert.Contains("/Image", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path)));
    }

    [Fact]
    public void MissingOrCorruptAssetBlocksPublicationButNotExistingDocumentEdits()
    {
        using var lease = new JsonProjectStore().Create(_root, "Book");
        var id = lease.StoreImage(Png());
        var session = new DocumentSession(lease.Snapshot);
        var template = Template(id);
        session.RegisterTemplate(template); session.InsertTemplate(null, template.Reference);
        lease.Save(session.Snapshot);
        var path = Path.Combine(_root, "Book", "assets", id + ".png");
        File.WriteAllText(path, "corrupt");
        Assert.Throws<InvalidDataException>(() => lease.ReadImage(id));
        Assert.Throws<InvalidDataException>(() => PreparedPublication.Create(session.Snapshot, lease));
        session.ReplacePartText(session.Snapshot.Parts[^1].Id, "Still editable");
        lease.Save(session.Snapshot);
        Assert.Equal("Still editable", lease.Snapshot.Parts[^1].Text);
    }

    [Fact]
    public void InvalidIdsAndNewMissingAssetsAreRejected()
    {
        using var lease = new JsonProjectStore().Create(_root, "Book");
        Assert.Throws<InvalidDataException>(() => lease.ReadImage("../outside"));
        Assert.Throws<InvalidDataException>(() => lease.StoreImage([1, 2, 3]));
        var session = new DocumentSession(lease.Snapshot);
        session.RegisterTemplate(Template(new string('a', 64)));
        Assert.Throws<FileNotFoundException>(() => lease.Save(session.Snapshot));
        Assert.Empty(lease.Snapshot.Definitions);
    }

    [Fact]
    public void RescueCopiesValidImagesAndReportsMissingOnesWithoutChangingReferences()
    {
        var store = new JsonProjectStore();
        string entry, id;
        var png = Png();
        using (var lease = store.Create(_root, "Book"))
        {
            entry = lease.EntryPath;
            id = lease.StoreImage(png);
            var s = new DocumentSession(lease.Snapshot);
            var t = Template(id);
            s.RegisterTemplate(t); s.InsertTemplate(null, t.Reference);
            lease.Save(s.Snapshot);
        }
        File.WriteAllText(entry, "broken");
        var candidate = store.Scan(entry).Candidates.First();
        var result = store.RescueCopy(entry, candidate, _root, "ValidCopy");
        using (var copy = result.Lease)
        {
            Assert.Empty(result.MissingAssets);
            Assert.Equal(png, copy.ReadImage(id));
            using var publication = PreparedPublication.Create(copy.Snapshot, copy);
            Assert.IsType<DrawImage>(publication.Page.Commands[0]);
        }
        File.Delete(Path.Combine(_root, "Book", "assets", id + ".png"));
        var missing = store.RescueCopy(entry, candidate, _root, "MissingCopy");
        using var missingLease = missing.Lease;
        Assert.Equal(id, Assert.Single(missing.MissingAssets));
        Assert.Equal(id, missingLease.Snapshot.Definitions[0].Elements[0].ImageId);
        var edited = new DocumentSession(missingLease.Snapshot);
        edited.ReplacePartText(edited.Snapshot.Parts[^1].Id, "Still editable");
        missingLease.Save(edited.Snapshot);
        Assert.Equal("broken", File.ReadAllText(entry));
    }

    [Fact]
    public void ExactRepairRestoresMissingAndCorruptImagesWithoutEditingDocument()
    {
        using var lease = new JsonProjectStore().Create(_root, "Repair");
        var png = Png();
        var id = lease.StoreImage(png);
        var s = new DocumentSession(lease.Snapshot);
        var t = Template(id);
        s.RegisterTemplate(t); s.InsertTemplate(null, t.Reference);
        lease.Save(s.Snapshot);
        var snapshot = lease.Snapshot;
        var repair = Assert.IsAssignableFrom<IImageAssetRepair>(lease);
        var path = Path.Combine(_root, "Repair", "assets", id + ".png");
        Assert.Equal(ImageAssetState.Healthy, repair.InspectImage(id).State);
        Assert.False(repair.RepairImage(id, png));
        File.Delete(path);
        Assert.Equal(ImageAssetState.Missing, repair.InspectImage(id).State);
        Assert.Throws<InvalidDataException>(() => repair.RepairImage(id, [1, 2, 3]));
        Assert.False(File.Exists(path));
        Assert.True(repair.RepairImage(id, png));
        File.WriteAllText(path, "damaged");
        Assert.Equal(ImageAssetState.Corrupt, repair.InspectImage(id).State);
        Assert.Throws<InvalidDataException>(() => repair.RepairImage(id, [1, 2, 3]));
        Assert.Equal("damaged", File.ReadAllText(path));
        Assert.True(repair.RepairImage(id, png));
        Assert.Equal("damaged", File.ReadAllText(Assert.Single(Directory.GetFiles(
            Path.Combine(_root, "Repair", "assets", "quarantine")))));
        Assert.Equal(ImageAssetState.Healthy, repair.InspectImage(id).State);
        Assert.Same(snapshot, lease.Snapshot);
        using var publication = PreparedPublication.Create(snapshot, lease);
        Assert.IsType<DrawImage>(publication.Page.Commands[0]);
    }

    public void Dispose() => Directory.Delete(_root, true);
}
