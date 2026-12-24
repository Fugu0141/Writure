using Writure.Core.Model;
using Writure.Core.Ports;

namespace Writure.Infrastructure.Storage;

public sealed partial class JsonProjectStore
{
    private const string DraftCandidateId = "draft";

    private static string RescueSource(string path)
    {
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("救出元の入口ファイル名を指定してください。");
        AtomicJson.RejectLinks(path);
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException("救出元フォルダがありません。");
        return path;
    }

    private static FileStream LockRescueSource(string path)
    {
        AtomicJson.RejectLinks(path + ".lock");
        return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static Manifest? KnownManifest(string path)
    {
        if (!File.Exists(path)) return null;
        // Do not bypass an explicit future format. Malformed JSON may be rescued
        // from independently versioned candidates.
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                json.RootElement.TryGetProperty("formatVersion", out var version) &&
                version.ValueKind == System.Text.Json.JsonValueKind.Number && version.TryGetInt32(out var number) && number > FormatVersion)
                throw new NotSupportedException("新しい形式のプロジェクトです。対応するWritureで開いてください。");
            return ReadManifest(path);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or FormatException)
        { return null; }
    }

    private static (ProjectSnapshot Snapshot, RescueCandidate Candidate) ReadRescueCandidate(
        string path, string id, Manifest? known)
    {
        ProjectSnapshot snapshot;
        DateTimeOffset written;
        if (id == DraftCandidateId)
        {
            var file = path + ".recovery.json";
            AtomicJson.RejectLinks(file);
            var draft = AtomicJson.Read<RecoveryEnvelope>(file);
            if (draft.FormatVersion is not (9 or 10 or 11 or 12 or FormatVersion) || draft.Snapshot is null ||
                (draft.FormatVersion == 9 && draft.Snapshot.SpatialFlow) ||
                (draft.FormatVersion < 11 && draft.Snapshot.Parts.Any(p => p.Size is not null)) ||
                (draft.FormatVersion < 12 && draft.Snapshot.Parts.Any(p => p.Placement?.Assisted == true)) ||
                (draft.FormatVersion < 13 && draft.Snapshot.Parts.Any(p => p.HasLinkedRegions)) || !Guid.TryParseExact(draft.BaseGeneration, "N", out _))
                throw new InvalidDataException("未対応の回復データです。");
            snapshot = draft.Snapshot ?? throw new InvalidDataException("回復データに文書がありません。");
            snapshot.Validate();
            written = draft.WrittenAt;
        }
        else
        {
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("世代IDが不正です。");
            var marker = GenerationMarker(path, id);
            Manifest manifest;
            if (File.Exists(marker))
                manifest = ReadManifest(marker);
            else if (known?.Generation == id)
                manifest = known;
            else throw new InvalidDataException("世代の形式情報がありません。");
            if (manifest.Generation != id) throw new InvalidDataException("世代IDが一致しません。");
            snapshot = ReadSnapshot(path, manifest);
            var timestampPath = File.Exists(marker) ? marker :
                Path.Combine(Path.GetDirectoryName(path)!, "snapshots", id, "documents", "document.json");
            written = File.GetLastWriteTimeUtc(timestampPath);
        }
        if (known is not null && snapshot.ProjectId != known.ProjectId)
            throw new InvalidDataException("入口ファイルとプロジェクトIDが一致しません。");
        return (snapshot, new(id, snapshot.ProjectId, snapshot.Name, snapshot.Revision, written, id == DraftCandidateId));
    }

    private static bool IsCandidateFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or System.Text.Json.JsonException or ArgumentException or NotSupportedException;

    public RescueScan Scan(string sourceEntryPath)
    {
        var path = RescueSource(sourceEntryPath);
        using var locked = LockRescueSource(path);
        var known = KnownManifest(path);
        var root = Path.Combine(Path.GetDirectoryName(path)!, "snapshots");
        AtomicJson.RejectLinks(root);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(root))
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var id = Path.GetFileName(directory);
                if (Guid.TryParseExact(id, "N", out _)) ids.Add(id);
            }
        if (known is not null) ids.Add(known.Generation);
        if (File.Exists(path + ".recovery.json")) ids.Add(DraftCandidateId);
        var candidates = new List<RescueCandidate>();
        var diagnostics = new List<string>();
        foreach (var id in ids)
        {
            try { candidates.Add(ReadRescueCandidate(path, id, known).Candidate); }
            catch (Exception ex) when (IsCandidateFailure(ex)) { diagnostics.Add($"{id}: {ex.Message}"); }
        }
        if (known is null) diagnostics.Add("入口情報がないため、候補のプロジェクト名とIDを確認してください。");
        return new(candidates.OrderByDescending(c => c.Revision).ThenByDescending(c => c.WrittenAt).ToArray(), diagnostics);
    }

    public RescueResult RescueCopy(string sourceEntryPath, RescueCandidate candidate, string destinationParent, string name)
    {
        var path = RescueSource(sourceEntryPath);
        ProjectName.Validate(name);
        var parent = Path.GetFullPath(destinationParent);
        var sourceRoot = Path.GetDirectoryName(path)!;
        var relative = Path.GetRelativePath(sourceRoot, parent);
        if (!Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("救出先は元のプロジェクトフォルダの外を選択してください。");
        using var locked = LockRescueSource(path);
        var (snapshot, current) = ReadRescueCandidate(path, candidate.Id, KnownManifest(path));
        if (current != candidate) throw new IOException("救出候補が変更されました。再検索してください。");
        var copy = snapshot with { ProjectId = Guid.NewGuid(), Name = name, Revision = 0 };
        var sourceAssets = new ProjectImageAssets(path);
        var missing = new List<string>();
        var lease = CreateFromSnapshot(parent, copy, destination =>
        {
            var targetAssets = new ProjectImageAssets(destination);
            foreach (var id in snapshot.Definitions.SelectMany(d => d.Elements).Select(e => e.ImageId)
                .OfType<string>().Distinct())
            {
                byte[] data;
                try
                {
                    data = sourceAssets.ReadImage(id);
                    using var checkedImage = Writure.Infrastructure.Graphics.ImageCodec.DecodePng(data);
                }
                catch (Exception ex) when (IsCandidateFailure(ex))
                { missing.Add(id); continue; }
                // Destination failures abort the entire staged copy.
                if (targetAssets.StoreImage(data) != id) throw new InvalidDataException("素材の識別子が一致しません。");
            }
        });
        return new(lease, missing);
    }
}
