namespace Writure.Core.Model;

public sealed record ProjectSnapshot(Guid ProjectId, string Name, long Revision, string Text)
{
    public static ProjectSnapshot Create(string name)
    {
        ProjectName.Validate(name);
        return new(Guid.NewGuid(), name, 0, string.Empty);
    }

    public void Validate()
    {
        ProjectName.Validate(Name);
        if (ProjectId == Guid.Empty || Revision < 0 || Text is null)
            throw new InvalidDataException("Invalid project snapshot.");
    }
}

public static class ProjectName
{
    // A portable subset of filenames; never silently alter a user's name.
    public static void Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
            name != name.Trim() || name.EndsWith('.') ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)))
            throw new ArgumentException("プロジェクト名に使用できない文字または長さです。");
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
             "123456789¹²³".Contains(stem[3])))
            throw new ArgumentException("予約されたプロジェクト名です。");
    }
}
