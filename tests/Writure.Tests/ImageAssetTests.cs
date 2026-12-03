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

    public void Dispose() => Directory.Delete(_root, true);
}
