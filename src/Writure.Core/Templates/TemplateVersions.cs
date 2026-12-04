using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Templates;

// Immutable definitions and explicit instance migrations. A failure leaves the
// original snapshot untouched, including all input values and placement.
public static class TemplateVersions
{
    public static TemplateDefinition Latest(ProjectSnapshot snapshot, Guid id) =>
        snapshot.Definitions.Where(d => d.Id == id).MaxBy(d => d.Version)
        ?? throw new InvalidDataException("パーツ定義がありません。");

    public static ImmutableArray<TemplateDefinition> Add(ProjectSnapshot snapshot, TemplateDefinition definition)
    {
        definition.Validate();
        var previous = Latest(snapshot, definition.Id);
        if (definition.Version != checked(previous.Version + 1))
            throw new InvalidDataException("次の版番号が不正です。最新版を開き直してください。");
        if (snapshot.Definitions.Any(d => d.Id != definition.Id &&
                string.Equals(d.Name, definition.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("他のパーツの名前（旧版を含む）と重複しています。");
        return snapshot.Definitions.Add(definition);
    }

    public static ImmutableArray<DocumentPart> ApplyLatest(ProjectSnapshot snapshot, Guid templateId, Guid? partId)
    {
        var latest = Latest(snapshot, templateId);
        if (partId is Guid selected && !snapshot.Parts.Any(p => p.Id == selected && p.Template?.Id == templateId))
            throw new InvalidOperationException("選択したパーツは反映対象ではありません。");
        return snapshot.Parts.Select(p =>
            p.Template?.Id == templateId && (partId is null || p.Id == partId) &&
            p.Template != latest.Reference ? Migrate(p, latest) : p).ToImmutableArray();
    }

    private static DocumentPart Migrate(DocumentPart part, TemplateDefinition latest)
    {
        var values = part.FieldValues!.Value.ToDictionary(f => f.ElementId, f => f.Text);
        var fields = latest.DefaultFields();
        var retained = fields.Select(f => f.ElementId).ToHashSet();
        if (values.Any(v => !retained.Contains(v.Key) && v.Value.Length != 0))
            throw new InvalidOperationException("入力済みの欄が削除または固定文字に変更されています。内容を退避してから反映してください。");
        var effective = InstanceGeometry.Resolve(latest, part.Size);
        if (part.Placement is { } fixedPlacement && Math.Abs(fixedPlacement.Width - effective.Width) > 0.00001)
            throw new InvalidOperationException("自由配置パーツの幅が変わります。先に流し込みに戻してください。");
        var result = part with
        {
            Template = latest.Reference,
            FieldValues = fields.Select(f => values.TryGetValue(f.ElementId, out var value)
                ? f with { Text = value } : f).ToImmutableArray()
        };
        latest.ValidateInstance(result);
        return result;
    }
}
