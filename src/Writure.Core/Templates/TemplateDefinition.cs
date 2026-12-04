using System.Collections.Immutable;
using Writure.Core.Model;
using Writure.Core.Ports;

namespace Writure.Core.Templates;

public enum ElementKind { Text, Rectangle, Image }
public enum TextSizing { Manual, ShrinkToFit, WrapGrow, FreeWidth }

public sealed record TemplateReference(Guid Id, int Version);
public sealed record FieldValue(Guid ElementId, string Text);

// All dimensions are in points, relative to the root. Array order is z-order.
public sealed record TemplateElement(Guid Id, ElementKind Kind, double X, double Y,
    double Width, double Height, uint Color, string Text, string? FieldName,
    double FontSize = 12, bool Bold = false, string? ImageId = null,
    TextSizing Sizing = TextSizing.Manual, double MinimumFontSize = 6, double? MaximumWidth = null,
    string? Placeholder = null, bool IsDefaultInput = false)
{
    public bool IsField => Kind == ElementKind.Text && FieldName is not null;

    public void Validate(double rootWidth, double rootHeight)
    {
        if (Id == Guid.Empty || !Enum.IsDefined(Kind) || Text is null ||
            !double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Width) ||
            !double.IsFinite(Height) || X < 0 || Y < 0 || Width <= 0 || Height <= 0 ||
            X + Width > rootWidth || Y + Height > rootHeight ||
            !double.IsFinite(FontSize) || FontSize < 6 || FontSize > 72 ||
            (Color >> 24) != 255)
            throw new InvalidDataException("要素の寸法・色・文字サイズが不正、またはルート領域外です。");
        if (!Enum.IsDefined(Sizing) || !double.IsFinite(MinimumFontSize) ||
            MinimumFontSize < 6 || MinimumFontSize > FontSize ||
            (Kind != ElementKind.Text && Sizing != TextSizing.Manual) ||
            (Sizing == TextSizing.FreeWidth
                ? MaximumWidth is not { } max || !double.IsFinite(max) || max < Width || max > 480
                : MaximumWidth is not null))
            throw new InvalidDataException("文字の自動サイズ設定が不正です。");
        if (FieldName is not null && (Kind != ElementKind.Text || !ValidName(FieldName)))
            throw new InvalidDataException("入力欄名が不正です。");
        if ((!IsField && (Placeholder is not null || IsDefaultInput)) ||
            (Placeholder is { } hint && (hint.Length > 200 || hint.Any(char.IsControl))))
            throw new InvalidDataException("プレースホルダーまたは既定入力欄の設定が不正です。");
        if (Kind != ElementKind.Text && Text.Length != 0)
            throw new InvalidDataException("文字以外の要素に文字は設定できません。");
        if (Kind == ElementKind.Image ? !ImageAssetId.IsValid(ImageId) : ImageId is not null)
            throw new InvalidDataException("画像素材の参照が不正です。");
    }

    internal static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 80 && name == name.Trim() &&
        !name.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '@' or '<' or '>');
}

public sealed record TemplateDefinition(Guid Id, int Version, string Name,
    double Width, double Height, ImmutableArray<TemplateElement> Elements)
{
    public TemplateReference Reference => new(Id, Version);

    public void Validate()
    {
        if (Id == Guid.Empty || Version < 1 || !TemplateElement.ValidName(Name) ||
            !double.IsFinite(Width) || !double.IsFinite(Height) ||
            Width <= 0 || Height <= 0 || Width > 480 || Height > 720 ||
            Elements.IsDefaultOrEmpty || Elements.Length > 128)
            throw new InvalidDataException("パーツ定義の名前・ルート寸法・要素数が不正です。");
        var ids = new HashSet<Guid>();
        var defaults = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in Elements)
        {
            if (element is null || !ids.Add(element.Id))
                throw new InvalidDataException("要素IDが重複しています。");
            element.Validate(Width, Height);
            if (element.IsDefaultInput && ++defaults > 1)
                throw new InvalidDataException("既定入力欄は1つまでです。");
            if (element.IsField && !names.Add(element.FieldName!))
                throw new InvalidDataException("入力欄名が重複しています。");
        }
    }

    public bool ContentEquals(TemplateDefinition other) =>
        Id == other.Id && Version == other.Version && Name == other.Name &&
        Width == other.Width && Height == other.Height && Elements.SequenceEqual(other.Elements);

    // A single field remains an implicit default for old definitions.
    public TemplateElement? DefaultInput()
    {
        var fields = Elements.Where(e => e.IsField).ToArray();
        return fields.FirstOrDefault(e => e.IsDefaultInput) ??
            (fields.Length == 1 ? fields[0] : null);
    }

    public ImmutableArray<FieldValue> DefaultFields() => Elements.Where(e => e.IsField)
        .Select(e => new FieldValue(e.Id, e.Text)).ToImmutableArray();

    public string ResolveText(TemplateElement element, DocumentPart part) =>
        element.IsField ? part.FieldValues!.Value.First(f => f.ElementId == element.Id).Text : element.Text;

    public void ValidateInstance(DocumentPart part)
    {
        if (part.Kind != PartKind.Body || part.Text != "" || part.FieldValues is not { } fields ||
            fields.IsDefault || fields.Any(f => f is null || f.Text is null) ||
            fields.Select(f => f.ElementId).Distinct().Count() != fields.Length ||
            !fields.Select(f => f.ElementId).ToHashSet().SetEquals(Elements.Where(e => e.IsField).Select(e => e.Id)))
            throw new InvalidDataException("自作パーツの入力欄データが不正です。");
        var effective = InstanceGeometry.Resolve(this, part.Size);
        if (part.Placement is { } p && p.Width + 0.00001 < effective.Width)
            throw new InvalidDataException("自作パーツの自由配置幅がルート幅より小さいです。");
    }
}
