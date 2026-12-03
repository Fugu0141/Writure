using Writure.Core.Model;
using Writure.Core.Ports;

namespace Writure.Infrastructure.Storage;

public sealed class JsonProjectStore : IProjectStore
{
    public const string Extension = ".writure";
    private const int FormatVersion = 9;

    private sealed record Manifest(int FormatVersion, Guid ProjectId, string Generation);
    private sealed record LegacyDocument(Guid ProjectId, string Name, long Revision, string Text);

    public IProjectLease Create(string parentDirectory, string name)
    {
        var snapshot = ProjectSnapshot.Create(name);
        var parent = Path.GetFullPath(parentDirectory);
        AtomicJson.RejectLinks(parent);
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException(parent);
        var root = Path.Combine(parent, name);
        if (Directory.Exists(root) || File.Exists(root))
            throw new IOException("同名のファイルまたはフォルダが存在します。");
        var staging = Path.Combine(parent, ".writure-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, "assets"));
            Directory.CreateDirectory(Path.Combine(staging, "fonts"));
            WriteGeneration(Path.Combine(staging, name + Extension), snapshot, overwrite: false);
            // A complete project becomes visible only after successful creation.
            Directory.Move(staging, root);
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return Open(Path.Combine(root, name + Extension));
    }

    public IProjectLease Open(string entryPath)
    {
        var path = Path.GetFullPath(entryPath);
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Writure プロジェクトファイルを選択してください。");
        AtomicJson.RejectLinks(path);
        if (!File.Exists(path)) throw new FileNotFoundException("プロジェクトが見つかりません。", path);
        var lockPath = path + ".lock";
        AtomicJson.RejectLinks(lockPath);
        var fileLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            var manifest = ReadManifest(path);
            var snapshot = ReadSnapshot(path, manifest);
            return new Lease(path, manifest, snapshot, fileLock);
        }
        catch
        {
            fileLock.Dispose();
            throw;
        }
    }

    private static Manifest ReadManifest(string path)
    {
        AtomicJson.RejectLinks(path);
        var manifest = AtomicJson.Read<Manifest>(path);
        if (manifest.FormatVersion is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or FormatVersion) || manifest.ProjectId == Guid.Empty ||
            !Guid.TryParseExact(manifest.Generation, "N", out var generation) ||
            generation == Guid.Empty)
            throw new InvalidDataException("未対応の形式または破損したプロジェクトです。");
        return manifest;
    }

    private static ProjectSnapshot ReadSnapshot(string entryPath, Manifest manifest)
    {
        var path = Path.Combine(Path.GetDirectoryName(entryPath)!, "snapshots", manifest.Generation,
            "documents", "document.json");
        AtomicJson.RejectLinks(path);
        ProjectSnapshot snapshot;
        if (manifest.FormatVersion == 1)
        {
            var document = AtomicJson.Read<LegacyDocument>(path);
            snapshot = ProjectSnapshot.FromLegacy(document.ProjectId, document.Name, document.Revision, document.Text);
        }
        else snapshot = AtomicJson.Read<ProjectSnapshot>(path);
        if (manifest.FormatVersion < 7 && snapshot.InputRuleOverrides is not null)
            throw new InvalidDataException("旧形式に新しい入力規則が含まれています。");
        snapshot.Validate();
        if (manifest.FormatVersion < 8 && snapshot.Definitions.SelectMany(d => d.Elements)
                .Any(e => e.Placeholder is not null || e.IsDefaultInput))
            throw new InvalidDataException("旧形式に新しい入力欄設定が含まれています。");
        if (manifest.FormatVersion < 9 && snapshot.Parts.Any(p => p.Placement is { PageIndex: not 0 }))
            throw new InvalidDataException("旧形式に新しいページ配置が含まれています。");
        if (snapshot.ProjectId != manifest.ProjectId)
            throw new InvalidDataException("Project ID mismatch.");
        return snapshot;
    }

    private static Manifest WriteGeneration(string entryPath, ProjectSnapshot snapshot, bool overwrite)
    {
        snapshot.Validate();
        AtomicJson.RejectLinks(entryPath);
        var generation = Guid.NewGuid().ToString("N");
        var root = Path.Combine(Path.GetDirectoryName(entryPath)!, "snapshots", generation);
        var documents = Path.Combine(root, "documents");
        AtomicJson.RejectLinks(documents);
        Directory.CreateDirectory(documents);
        var manifest = new Manifest(FormatVersion, snapshot.ProjectId, generation);
        AtomicJson.Write(Path.Combine(documents, "document.json"), snapshot, false);
        // Verify the complete generation before changing the entry pointer.
        if (!ReadSnapshot(entryPath, manifest).ContentEquals(snapshot))
            throw new InvalidDataException("Snapshot verification failed.");
        AtomicJson.Write(entryPath, manifest, overwrite);
        // Old generations are intentionally retained. Cleanup/recovery UI is later work.
        return manifest;
    }

    private sealed class Lease(string entryPath, Manifest manifest, ProjectSnapshot snapshot,
        FileStream fileLock) : IProjectLease
    {
        private bool _disposed;
        private readonly ProjectImageAssets _assets = new(entryPath);
        private Manifest _manifest = manifest;
        public string EntryPath { get; } = entryPath;
        public ProjectSnapshot Snapshot { get; private set; } = snapshot;

        public byte[] ReadImage(string id)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _assets.ReadImage(id);
        }

        public string StoreImage(byte[] png)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _assets.StoreImage(png);
        }

        public void Save(ProjectSnapshot next)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            next.Validate();
            if (next.ProjectId != Snapshot.ProjectId || next.Name != Snapshot.Name ||
                next.Revision < Snapshot.Revision ||
                (next.Revision == Snapshot.Revision && !next.ContentEquals(Snapshot)))
                throw new InvalidDataException("Invalid revision or project identity.");
            if (ReadManifest(EntryPath) != _manifest)
                throw new IOException("プロジェクトが外部から変更されました。");
            if (next.ContentEquals(Snapshot) && _manifest.FormatVersion == FormatVersion) return;
            // Missing existing assets must not block saving unrelated text edits.
            // Newly referenced images must already be safely stored.
            var previousAssets = Snapshot.Definitions.SelectMany(d => d.Elements)
                .Select(e => e.ImageId).OfType<string>().ToHashSet();
            foreach (var id in next.Definitions.SelectMany(d => d.Elements)
                         .Select(e => e.ImageId).OfType<string>().Distinct())
                if (!previousAssets.Contains(id)) _assets.ReadImage(id);
            _manifest = WriteGeneration(EntryPath, next, overwrite: true);
            Snapshot = next;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            fileLock.Dispose();
        }
    }
}
