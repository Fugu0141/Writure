using Writure.Core.Model;
using Writure.Core.Ports;

namespace Writure.Infrastructure.Storage;

public sealed partial class JsonProjectStore : IProjectStore, IProjectRescue
{
    public const string Extension = ".writure";
    private const int FormatVersion = 13;

    // Write the lowest current format that represents all features.
    private static int FormatFor(ProjectSnapshot snapshot) =>
        snapshot.Parts.Any(p => p.HasLinkedRegions) ? FormatVersion :
        snapshot.Parts.Any(p => p.Placement?.Assisted == true) ? 12 : 11;

    private sealed record Manifest(int FormatVersion, Guid ProjectId, string Generation);
    private sealed record RecoveryEnvelope(int FormatVersion, string BaseGeneration, DateTimeOffset WrittenAt,
        ProjectSnapshot Snapshot);
    private sealed record LegacyDocument(Guid ProjectId, string Name, long Revision, string Text);

    public IProjectLease Create(string parentDirectory, string name) =>
        CreateFromSnapshot(parentDirectory, ProjectSnapshot.Create(name));

    private IProjectLease CreateFromSnapshot(string parentDirectory, ProjectSnapshot snapshot,
        Action<string>? prepare = null)
    {
        snapshot.Validate();
        var name = snapshot.Name;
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
            var entry = Path.Combine(staging, name + Extension);
            prepare?.Invoke(entry);
            WriteGeneration(entry, snapshot, overwrite: false);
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
        if (manifest.FormatVersion is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12 or FormatVersion) || manifest.ProjectId == Guid.Empty ||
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
        if (manifest.FormatVersion < 10 && snapshot.SpatialFlow)
            throw new InvalidDataException("旧形式に二次元組版設定が含まれています。");
        if (manifest.FormatVersion < 11 && snapshot.Parts.Any(p => p.Size is not null))
            throw new InvalidDataException("旧形式に個別寸法設定が含まれています。");
        if (manifest.FormatVersion < 12 && snapshot.Parts.Any(p => p.Placement?.Assisted == true))
            throw new InvalidDataException("旧形式に補助配置設定が含まれています。");
        if (manifest.FormatVersion < 13 && snapshot.Parts.Any(p => p.HasLinkedRegions))
            throw new InvalidDataException("旧形式に連結本文設定が含まれています。");
        if (snapshot.ProjectId != manifest.ProjectId)
            throw new InvalidDataException("Project ID mismatch.");
        return snapshot;
    }

    private static string GenerationMarker(string entryPath, string generation) =>
        Path.Combine(Path.GetDirectoryName(entryPath)!, "snapshots", generation, "generation.json");

    private static void RememberGeneration(string entryPath, Manifest manifest)
    {
        var marker = GenerationMarker(entryPath, manifest.Generation);
        AtomicJson.RejectLinks(marker);
        if (!File.Exists(marker)) AtomicJson.Write(marker, manifest, false);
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
        var manifest = new Manifest(FormatFor(snapshot), snapshot.ProjectId, generation);
        AtomicJson.Write(Path.Combine(documents, "document.json"), snapshot, false);
        // Verify the complete generation before changing the entry pointer.
        if (!ReadSnapshot(entryPath, manifest).ContentEquals(snapshot))
            throw new InvalidDataException("Snapshot verification failed.");
        RememberGeneration(entryPath, manifest);
        AtomicJson.Write(entryPath, manifest, overwrite);
        // Old generations are intentionally retained. Cleanup/recovery UI is later work.
        return manifest;
    }

    private sealed class Lease(string entryPath, Manifest manifest, ProjectSnapshot snapshot,
        FileStream fileLock) : IProjectLease, IProjectRecovery, IImageAssetRepair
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

        public ImageAssetHealth InspectImage(string id)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _assets.InspectImage(id);
        }

        public bool RepairImage(string id, byte[] png)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ReadManifest(EntryPath) != _manifest)
                throw new IOException("プロジェクトが外部から変更されました。");
            return _assets.RepairImage(id, png);
        }

        private string DraftPath => EntryPath + ".recovery.json";

        public bool HasDraft
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                AtomicJson.RejectLinks(DraftPath);
                return File.Exists(DraftPath);
            }
        }

        public RecoveryDraft? ReadDraft()
        {
            if (!HasDraft) return null;
            var envelope = AtomicJson.Read<RecoveryEnvelope>(DraftPath);
            if (envelope.FormatVersion is not (9 or 10 or 11 or 12 or FormatVersion) || envelope.Snapshot is null ||
                (envelope.FormatVersion == 9 && envelope.Snapshot.SpatialFlow) ||
                (envelope.FormatVersion < 11 && envelope.Snapshot.Parts.Any(p => p.Size is not null)) ||
                (envelope.FormatVersion < 12 && envelope.Snapshot.Parts.Any(p => p.Placement?.Assisted == true)) ||
                (envelope.FormatVersion < 13 && envelope.Snapshot.Parts.Any(p => p.HasLinkedRegions)) ||
                !Guid.TryParseExact(envelope.BaseGeneration, "N", out _))
                throw new InvalidDataException("未対応または破損した回復データです。");
            CheckIdentity(envelope.Snapshot);
            return new(envelope.Snapshot, envelope.WrittenAt, envelope.BaseGeneration == _manifest.Generation);
        }

        private void CheckIdentity(ProjectSnapshot value)
        {
            value.Validate();
            if (value.ProjectId != Snapshot.ProjectId || value.Name != Snapshot.Name)
                throw new InvalidDataException("回復データのプロジェクトが一致しません。");
        }

        public void WriteDraft(ProjectSnapshot next)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CheckIdentity(next);
            if (ReadManifest(EntryPath) != _manifest)
                throw new IOException("プロジェクトが外部から変更されました。");
            if (next.Revision < Snapshot.Revision || next.DocumentEquals(Snapshot))
                throw new InvalidOperationException("未保存の変更がありません。");
            AtomicJson.RejectLinks(DraftPath);
            AtomicJson.Write(DraftPath, new RecoveryEnvelope(FormatFor(next), _manifest.Generation,
                DateTimeOffset.UtcNow, next), true);
        }

        public void DiscardDraft()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            AtomicJson.RejectLinks(DraftPath);
            File.Delete(DraftPath);
        }

        public IReadOnlyList<SavedGeneration> ListGenerations()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var root = Path.Combine(Path.GetDirectoryName(EntryPath)!, "snapshots");
            AtomicJson.RejectLinks(root);
            var result = new List<SavedGeneration>();
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var id = Path.GetFileName(directory);
                if (id == _manifest.Generation || !Guid.TryParseExact(id, "N", out _)) continue;
                try
                {
                    var candidate = ReadGeneration(id);
                    result.Add(new(id, candidate.Revision, File.GetLastWriteTimeUtc(GenerationMarker(EntryPath, id))));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                    System.Text.Json.JsonException or ArgumentException or InvalidDataException)
                { /* Invalid or unversioned generations are left untouched. */ }
            }
            return result.OrderByDescending(g => g.Revision).ThenByDescending(g => g.WrittenAt).ToArray();
        }

        public ProjectSnapshot ReadGeneration(string id)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Guid.TryParseExact(id, "N", out _) || id == _manifest.Generation)
                throw new InvalidDataException("復元する世代が不正です。");
            var marker = GenerationMarker(EntryPath, id);
            var previous = ReadManifest(marker);
            if (previous.Generation != id || previous.ProjectId != Snapshot.ProjectId)
                throw new InvalidDataException("世代の識別情報が一致しません。");
            var candidate = ReadSnapshot(EntryPath, previous);
            CheckIdentity(candidate);
            return candidate;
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
            if (next.ContentEquals(Snapshot) && _manifest.FormatVersion == FormatFor(next)) return;
            // Missing existing assets must not block saving unrelated text edits.
            // Newly referenced images must already be safely stored.
            var previousAssets = Snapshot.Definitions.SelectMany(d => d.Elements)
                .Select(e => e.ImageId).OfType<string>().ToHashSet();
            foreach (var id in next.Definitions.SelectMany(d => d.Elements)
                         .Select(e => e.ImageId).OfType<string>().Distinct())
                if (!previousAssets.Contains(id)) _assets.ReadImage(id);
            // Record metadata for the currently committed generation before
            // replacing its pointer. A missing historical marker is not fatal.
            try { RememberGeneration(EntryPath, _manifest); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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
