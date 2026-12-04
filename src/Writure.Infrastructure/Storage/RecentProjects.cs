namespace Writure.Infrastructure.Storage;

public sealed record RecentProject(string Name, string EntryPath)
{
    public override string ToString() => Name + Environment.NewLine + EntryPath;
}

// This index is only a convenience; no project data depends on it.
public sealed class RecentProjects(string indexPath)
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string _indexPath = Path.GetFullPath(indexPath);
    private readonly List<RecentProject> _items = [];
    public IReadOnlyList<RecentProject> Items => _items.AsReadOnly();

    public void Load()
    {
        _items.Clear();
        if (!File.Exists(_indexPath)) return;
        var items = AtomicJson.Read<RecentProject[]>(_indexPath);
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name) ||
                string.IsNullOrWhiteSpace(item.EntryPath) || !Path.IsPathFullyQualified(item.EntryPath))
                continue;
            var path = Path.GetFullPath(item.EntryPath);
            if (!_items.Any(x => PathComparer.Equals(x.EntryPath, path)))
                _items.Add(item with { EntryPath = path });
        }
    }

    public void Register(string name, string entryPath)
    {
        var path = Path.GetFullPath(entryPath);
        _items.RemoveAll(x => PathComparer.Equals(x.EntryPath, path));
        _items.Insert(0, new(name, path));
        Persist();
    }

    public void Remove(string entryPath)
    {
        _items.RemoveAll(x => PathComparer.Equals(x.EntryPath, entryPath));
        Persist();
    }

    private void Persist()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_indexPath)!);
        AtomicJson.Write(_indexPath, _items, overwrite: true);
    }
}
