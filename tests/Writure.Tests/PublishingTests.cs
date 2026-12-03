using Writure.Core.Model;
using Writure.Infrastructure.Publishing;
using Xunit;

namespace Writure.Tests;

public sealed class PublishingTests
{
    [Fact]
    public void SamePreparedPageProducesPngAndPdf()
    {
        var snapshot = ProjectSnapshot.Create("Book") with
        {
            Parts = [DocumentPart.Create(PartKind.Heading, "Title"), DocumentPart.Create(text: "Hello Writure")]
        };
        using var publication = PreparedPublication.Create(snapshot);
        Assert.Equal(snapshot.Revision, publication.Revision);
        Assert.Equal(new[] { "Title", "Hello Writure" }, publication.Page.Lines.Select(l => l.Text));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, publication.RenderPreview().Take(8).ToArray());
        var dir = RealTemp();
        try
        {
            var path = Path.Combine(dir, "output.pdf");
            File.WriteAllText(path, "previous");
            publication.ExportPdf(path);
            var pdf = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
            Assert.StartsWith("%PDF-", pdf);
            Assert.EndsWith("%%EOF", pdf.TrimEnd());
            Assert.Contains("/MediaBox", pdf);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MultiplePreparedPagesRenderAndExportAsOnePdf()
    {
        var part = DocumentPart.Create(text: string.Join("\n", Enumerable.Repeat("Hello Writure", 150)));
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [part] };
        using var publication = PreparedPublication.Create(snapshot);
        Assert.True(publication.Pages.Length > 1);
        Assert.Equal(150, publication.Pages.Sum(p => p.Lines.Length));
        Assert.All(publication.Pages.SelectMany(p => p.Lines), l => Assert.Equal(part.Id, l.PartId));
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, publication.RenderPreview(1).Take(8).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => publication.RenderPreview(publication.Pages.Length));
        var dir = RealTemp();
        try
        {
            var path = Path.Combine(dir, "multipage.pdf");
            publication.ExportPdf(path);
            var pdf = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(path));
            Assert.Equal(publication.Pages.Length,
                System.Text.RegularExpressions.Regex.Matches(pdf, @"/Type\s*/Page\b").Count);
            Assert.EndsWith("%%EOF", pdf.TrimEnd());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FailedDestinationLeavesExistingFileIntact()
    {
        using var publication = PreparedPublication.Create(ProjectSnapshot.Create("Book"));
        var dir = RealTemp();
        try
        {
            var path = Path.Combine(dir, "not-a-pdf.txt");
            File.WriteAllText(path, "keep");
            Assert.Throws<ArgumentException>(() => publication.ExportPdf(path));
            Assert.Equal("keep", File.ReadAllText(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void UnsupportedComplexTextIsRejectedBeforeOutput()
    {
        var snapshot = ProjectSnapshot.Create("Book") with { Parts = [DocumentPart.Create(text: "abc🙂")] };
        Assert.Throws<NotSupportedException>(() => PreparedPublication.Create(snapshot));
    }

    private static string RealTemp()
    {
        var path = Directory.CreateTempSubdirectory("writure-pdf-test-").FullName;
        return OperatingSystem.IsMacOS() &&
            (path.StartsWith("/var/", StringComparison.Ordinal) || path.StartsWith("/tmp/", StringComparison.Ordinal))
            ? "/private" + path : path;
    }
}
