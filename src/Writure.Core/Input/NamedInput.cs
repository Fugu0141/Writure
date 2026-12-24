using System.Collections.Immutable;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Core.Input;

// Parse only an explicitly requested invocation or an exact live prefix.
// No mutations, UI dependencies or interpretation of existing template fields.
public static class NamedInput
{
    public static bool IsLivePrefix(DocumentPart previous, string text, ProjectSnapshot snapshot)
    {
        if (previous.Kind != PartKind.Body || previous.Template is not null || previous.Placement is not null || previous.HasLinkedRegions ||
            !previous.Text.StartsWith('@') || text != previous.Text + " ") return false;
        var name = previous.Text[1..];
        return snapshot.Definitions.GroupBy(d => d.Id).Select(g => g.MaxBy(d => d.Version)!)
            .Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public static DocumentPart Convert(DocumentPart source, string input, ProjectSnapshot snapshot)
    {
        if (source.Kind != PartKind.Body || source.Template is not null || source.Placement is not null || source.HasLinkedRegions)
            throw new InvalidOperationException("流し込み本文のみ名前付き入力に変換できます。");
        var lines = input.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (!lines[0].StartsWith('@')) throw new InvalidDataException("@パーツ名 を入力してください。");
        var header = lines[0][1..];
        var separator = header.IndexOf(' ');
        var name = separator < 0 ? header : header[..separator];
        var definition = snapshot.Definitions.GroupBy(d => d.Id).Select(g => g.MaxBy(d => d.Version)!)
            .FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException("指定のパーツが登録されていません。");
        var fields = definition.DefaultFields();
        var elements = definition.Elements.Where(e => e.IsField).ToArray();
        var values = new Dictionary<Guid, string>();
        var shortText = separator < 0 ? "" : header[(separator + 1)..];
        if (lines.Length > 1)
        {
            if (shortText.Length != 0) throw new InvalidDataException("短縮入力と名前付き入力は混在できません。");
            for (var i = 1; i < lines.Length; i++)
            {
                var split = lines[i].IndexOf("<<", StringComparison.Ordinal);
                if (split < 0) throw new InvalidDataException($"行 {i + 1}: 欄名 << 内容 を入力してください。");
                var fieldName = lines[i][..split].Trim();
                var element = elements.FirstOrDefault(e => string.Equals(e.FieldName, fieldName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"不明な入力欄: {fieldName}");
                var value = lines[i][(split + 2)..];
                if (value.StartsWith(' ')) value = value[1..];
                if (!values.TryAdd(element.Id, Decode(value)))
                    throw new InvalidDataException($"入力欄が重複しています: {fieldName}");
            }
        }
        else if (shortText.Length != 0)
        {
            var target = definition.DefaultInput() ??
                throw new InvalidDataException("短縮入力には既定入力欄が必要です。名前付き入力も利用できます。");
            values.Add(target.Id, Decode(shortText));
        }
        var part = source with { Text = "", Template = definition.Reference, Size = null,
            FieldValues = fields.Select(f => values.TryGetValue(f.ElementId, out var value)
                ? f with { Text = value } : f).ToImmutableArray() };
        definition.ValidateInstance(part);
        return part;
    }

    private static string Decode(string value)
    {
        var result = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
            {
                if (value[i + 1] == 'n') { result.Append('\n'); i++; continue; }
                if (value[i + 1] == '\\') { result.Append('\\'); i++; continue; }
            }
            result.Append(value[i]);
        }
        return result.ToString();
    }
}
