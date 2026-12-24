using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Input;

public sealed record InputCandidate(string Label, string Replacement, bool Expand);

public static class InputCompletion
{
    // Completion never touches template instances, fixed placements or arbitrary prose.
    public static ImmutableArray<InputCandidate> Suggest(DocumentPart part, ProjectSnapshot snapshot)
    {
        if (part.Kind != PartKind.Body || part.Template is not null || part.Placement is not null || part.HasLinkedRegions ||
            string.IsNullOrEmpty(part.Text)) return [];
        var text = part.Text;
        var templates = snapshot.Definitions.GroupBy(d => d.Id)
            .Select(g => g.MaxBy(d => d.Version)!).ToArray();
        if (text.StartsWith('@'))
        {
            var lineStart = text.LastIndexOf('\n');
            if (lineStart >= 0)
            {
                var first = text[..text.IndexOf('\n')].TrimEnd('\r');
                var definition = templates.FirstOrDefault(d => string.Equals("@" + d.Name, first,
                    StringComparison.OrdinalIgnoreCase));
                if (definition is null) return [];
                var prefix = text[(lineStart + 1)..];
                if (prefix.Any(char.IsWhiteSpace) || prefix.Contains('<')) return [];
                var used = text[..lineStart].Split('\n').Skip(1)
                    .Where(l => l.Contains("<<", StringComparison.Ordinal))
                    .Select(l => l[..l.IndexOf("<<", StringComparison.Ordinal)].Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                return definition.Elements.Where(e => e.IsField &&
                    !used.Contains(e.FieldName!) &&
                    e.FieldName!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Select(e => new InputCandidate(e.FieldName!, text[..(lineStart + 1)] + e.FieldName + " << ", false))
                    .Take(12).ToImmutableArray();
            }
            if (text.Any(char.IsWhiteSpace)) return [];
            return templates.Where(d => ("@" + d.Name).StartsWith(text, StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new InputCandidate("@" + d.Name, "@" + d.Name, true))
                .Take(12).ToImmutableArray();
        }
        if (text.Any(char.IsWhiteSpace)) return [];
        return InputRules.Effective(snapshot).Where(r => r.Token.StartsWith(text, StringComparison.Ordinal))
            .OrderBy(r => r.Token, StringComparer.Ordinal)
            .Select(r => new InputCandidate(r.Token, r.Token, true))
            .Take(12).ToImmutableArray();
    }

    // Explicit keyboard completion must not replace a prefix while a user
    // is editing its middle or has an active selection.
    public static ImmutableArray<InputCandidate> SuggestAtCaret(DocumentPart part, ProjectSnapshot snapshot,
        int caret, int selectionStart, int selectionEnd) =>
        caret == part.Text.Length && selectionStart == selectionEnd ? Suggest(part, snapshot) : [];

    public static DocumentPart Apply(DocumentPart part, InputCandidate candidate, ProjectSnapshot snapshot)
    {
        if (!Suggest(part, snapshot).Contains(candidate))
            throw new InvalidOperationException("入力候補が変更されました。");
        if (!candidate.Expand) return part with { Text = candidate.Replacement };
        return candidate.Replacement.StartsWith('@')
            ? NamedInput.Convert(part, candidate.Replacement, snapshot)
            : StandardInput.Apply(part with { Text = candidate.Replacement }, candidate.Replacement + " ", snapshot);
    }
}
