using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Writure.Core.Templates;
using Writure.Core.Input;

namespace Writure.Core.Model;

public enum PartKind { Body = 0, Heading = 1 }

// Fixed coordinates are relative to a physical page's printable upper-left corner.
// The zero-based page index defaults to page one for legacy projects.
public sealed record FixedPlacement(double X, double Y, double Width, int PageIndex = 0, bool Assisted = false)
{
    public const int MaxPageCount = 2000;
    public void Validate()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) ||
            X < 0 || Y < 0 || Width <= 0 || X > 10000 || Y > 10000 || Width > 10000 || PageIndex < 0 || PageIndex >= MaxPageCount)
            throw new InvalidDataException("Invalid fixed placement.");
    }
}

public sealed record InstanceSize(double Width, double Height)
{
    public void Validate()
    {
        if (!double.IsFinite(Width) || !double.IsFinite(Height) || Width <= 0 || Height <= 0 || Width > 600 || Height > 840)
            throw new InvalidDataException("インスタンスの寸法が不正です。");
    }
}

public sealed record DocumentPart(Guid Id, PartKind Kind, string Text, FixedPlacement? Placement = null, TemplateReference? Template = null,
    ImmutableArray<FieldValue>? FieldValues = null, InstanceSize? Size = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<LinkedTextRegion>? LinkedRegions = null)
{
    [JsonIgnore]
    public bool HasLinkedRegions => LinkedRegions is not null;

    public static DocumentPart Create(PartKind kind = PartKind.Body, string text = "") =>
        new(Guid.NewGuid(), kind, text);

    public bool ContentEquals(DocumentPart other) => Id == other.Id && Kind == other.Kind &&
        Text == other.Text && Placement == other.Placement && Template == other.Template && Size == other.Size &&
        (LinkedRegions is { } regions ? other.LinkedRegions is { } rhsRegions && regions.SequenceEqual(rhsRegions)
            : other.LinkedRegions is null) &&
        (FieldValues is { } values ? other.FieldValues is { } rhs && values.SequenceEqual(rhs)
            : other.FieldValues is null);
}

public sealed record ProjectSnapshot(Guid ProjectId, string Name, long Revision,
    ImmutableArray<DocumentPart> Parts, ImmutableArray<TemplateDefinition>? TemplateDefinitions = null,
    ImmutableArray<InputRule>? InputRuleOverrides = null, bool SpatialFlow = false)
{
    [JsonIgnore]
    public ImmutableArray<TemplateDefinition> Definitions => TemplateDefinitions ?? [];

    [JsonIgnore]
    public ImmutableArray<InputRule> RuleOverrides => InputRuleOverrides ?? [];

    public TemplateDefinition GetTemplate(TemplateReference reference) =>
        Definitions.FirstOrDefault(t => t.Id == reference.Id && t.Version == reference.Version)
        ?? throw new InvalidDataException("参照先のパーツ定義がありません。");

    public TemplateDefinition GetInstanceTemplate(DocumentPart part) =>
        InstanceGeometry.Resolve(GetTemplate(part.Template ?? throw new ArgumentException("Not a template instance.")), part.Size);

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
        if (TemplateDefinitions is { IsDefault: true })
            throw new InvalidDataException("Invalid template collection.");
        var references = new HashSet<TemplateReference>();
        var names = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in Definitions)
        {
            if (definition is null) throw new InvalidDataException("Missing template.");
            definition.Validate();
            if (!references.Add(definition.Reference) ||
                (names.TryGetValue(definition.Name, out var existing) && existing != definition.Id))
                throw new InvalidDataException("パーツ定義名または版が重複しています。");
            names[definition.Name] = definition.Id;
        }
        InputRules.Validate(this);
        var ids = new HashSet<Guid>();
        var regionIds = new HashSet<Guid>();
        var regionPages = new Dictionary<int, List<LinkedTextRegion>>();
        foreach (var part in Parts)
        {
            if (part is null || part.Id == Guid.Empty || !ids.Add(part.Id) ||
                !Enum.IsDefined(part.Kind) || part.Text is null)
                throw new InvalidDataException("Invalid or duplicate document part.");
            part.Placement?.Validate();
            if (part.LinkedRegions is { } regions)
            {
                if (part.Kind != PartKind.Body || part.Template is not null || part.Placement is not null ||
                    part.Size is not null || regions.IsDefaultOrEmpty || regions.Length > LinkedTextRegion.MaxRegions)
                    throw new InvalidDataException("連結領域は個別寸法・固定配置のない本文にのみ設定できます。");
                var lastPage = -1;
                foreach (var region in regions)
                {
                    if (region is null) throw new InvalidDataException("連結本文領域がありません。");
                    region.Validate();
                    if (!regionIds.Add(region.Id) || region.PageIndex < lastPage)
                        throw new InvalidDataException("連結本文領域IDまたはページ順が不正です。");
                    lastPage = region.PageIndex;
                    if (!regionPages.TryGetValue(region.PageIndex, out var previous))
                        regionPages.Add(region.PageIndex, previous = []);
                    if (previous.Any(r => r.X < region.X + region.Width - 0.00001 &&
                        r.X + r.Width > region.X + 0.00001 &&
                        r.Y < region.Y + region.Height - 0.00001 && r.Y + r.Height > region.Y + 0.00001))
                        throw new InvalidDataException("連結本文領域が重なっています。");
                    previous.Add(region);
                }
            }
            if (part.Template is { } reference) GetTemplate(reference).ValidateInstance(part);
            else
            {
                if (part.FieldValues is not null) throw new InvalidDataException("Unexpected template instance data.");
                part.Size?.Validate();
                if (part.Size is { } size && part.Placement is { } placement &&
                    Math.Abs(size.Width - placement.Width) > 0.00001)
                    throw new InvalidDataException("本文の自由配置幅と個別幅が一致しません。");
            }
        }
    }

    public bool ContentEquals(ProjectSnapshot other) =>
        ProjectId == other.ProjectId && Name == other.Name &&
        Revision == other.Revision && DocumentEquals(other);

    public bool DocumentEquals(ProjectSnapshot other) =>
        SpatialFlow == other.SpatialFlow && Parts.Length == other.Parts.Length && Parts.Zip(other.Parts).All(p => p.First.ContentEquals(p.Second)) &&
        Definitions.Length == other.Definitions.Length &&
        Definitions.Zip(other.Definitions).All(p => p.First.ContentEquals(p.Second)) &&
        RuleOverrides.SequenceEqual(other.RuleOverrides);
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
