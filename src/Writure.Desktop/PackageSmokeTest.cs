using System.Text.Json;
using Writure.Core.Editing;
using Writure.Infrastructure.Publishing;
using Writure.Infrastructure.Storage;

namespace Writure.Desktop;

// Explicit diagnostic mode: never touches the launcher or its recent-project index.
internal static class PackageSmokeTest
{
    public static int Run(string directory)
    {
        string? report = null;
        try
        {
            var root = Path.GetFullPath(directory);
            if (!Directory.Exists(root)) return 2;
            report = Path.Combine(root, "smoke-report.json");
            if (File.Exists(report)) return 2;
            var store = new JsonProjectStore();
            string entry;
            var content = string.Join("\n", Enumerable.Repeat("Writure package smoke test", 150));
            using (var lease = store.Create(root, "SmokeBook-" + Guid.NewGuid().ToString("N")))
            {
                entry = lease.EntryPath;
                var session = new DocumentSession(lease.Snapshot);
                session.ReplacePartText(session.Snapshot.Parts[0].Id, content);
                lease.Save(session.Snapshot);
            }
            using var reopened = store.Open(entry);
            if (reopened.Snapshot.Parts.Single().Text != content)
                throw new InvalidDataException("Saved text differs.");
            using var publication = PreparedPublication.Create(reopened.Snapshot, reopened);
            if (publication.Pages.Length < 2 ||
                !publication.Pages.SelectMany(p => p.Lines).Select(l => l.Text).SequenceEqual(content.Split('\n')))
                throw new InvalidDataException("Unexpected pagination.");
            var preview = publication.RenderPreview(1);
            if (!preview.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("Invalid preview PNG.");
            var pdf = Path.Combine(Path.GetDirectoryName(entry)!, "smoke.pdf");
            publication.ExportPdf(pdf);
            var pdfText = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf));
            if (System.Text.RegularExpressions.Regex.Matches(pdfText, @"/Type\s*/Page\b").Count != publication.Pages.Length)
                throw new InvalidDataException("Unexpected PDF page count.");
            WriteReport(report, new
            {
                passed = true, pages = publication.Pages.Length,
                runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                font = publication.FontDescription
            });
            return 0;
        }
        catch (Exception ex)
        {
            try { if (report is not null && !File.Exists(report)) WriteReport(report, new { passed = false, error = ex.ToString() }); }
            catch { /* Exit code still signals failure. */ }
            return 1;
        }
    }

    private static void WriteReport(string path, object value)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, value, new JsonSerializerOptions { WriteIndented = true });
    }
}
