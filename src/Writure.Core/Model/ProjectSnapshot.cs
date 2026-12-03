using System.Collections.Immutable;

namespace Writure.Core.Model;

public enum PartKind { Body = 0, Heading = 1 }

// Fixed coordinates are points relative to the printable area's upper-left corner.
public sealed record FixedPlacement(double X, double Y, double Width)
{
    public void Validate()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) ||
            X < 0 || Y < 0 || Width <= 0 || X > 10000 || Y > 10000 || Width > 10000)
            throw new InvalidDataException("Invalid fixed placement.");
    }
}

public sealed record DocumentPart(Guid Id, PartKind Kind, string Text, FixedPlacement? Placement = null)
{
    public static DocumentPart Create(PartKind kind = PartKind.Body, string text = "") =>
        new(Guid.NewGuid(), kind, text);
}

public sealed record ProjectSnapshot(Guid ProjectId, string Name, long Revision,
    ImmutableArray<DocumentPart> Parts)
{
    public static ProjectSnapshot Create(string name)
    {
        ProjectName.Validate(name);
        return new(Guid.NewGuid(), name, 0, [DocumentPart.Create()]);
    }

    // Version 1 text remains literal, including Markdown-like prefixes and line endings.
    public static ProjectSnapshot FromLegacy(Guid id, string name, long revision, string text) =>
        new(id, name, revision, [new DocumentPart(id, PartKind.Body, text)]);

    public void Validate()
    {
        ProjectName.Validate(Name);
        if (ProjectId == Guid.Empty || Revision < 0 || Parts.IsDefaultOrEmpty)
            throw new InvalidDataException("Invalid project snapshot.");
        var ids = new HashSet<Guid>();
        foreach (var part in Parts)
        {
            if (part is null || part.Id == Guid.Empty || !ids.Add(part.Id) ||
                !Enum.IsDefined(part.Kind) || part.Text is null)
                throw new InvalidDataException("Invalid or duplicate document part.");
            part.Placement?.Validate();
        }
    }

    public bool ContentEquals(ProjectSnapshot other) =>
        ProjectId == other.ProjectId && Name == other.Name &&
        Revision == other.Revision && Parts.SequenceEqual(other.Parts);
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
