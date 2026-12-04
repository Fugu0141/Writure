using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Input;

// Null template ID means the built-in heading. Template rules follow the latest
// registered version by stable ID, never change previously created instances.
public sealed record InputRule(string Token, Guid? TemplateId)
{
    public void Validate(ProjectSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(Token) || Token.Length > 80 || Token.StartsWith('@') ||
            Token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new InvalidDataException("入力記号は空白なしの1〜80文字です。@は名前付き入力専用です。");
        if (TemplateId is Guid id && !snapshot.Definitions.Any(d => d.Id == id))
            throw new InvalidDataException("入力規則の参照先がありません。");
    }
}

public static class InputRules
{
    public static ImmutableArray<InputRule> Effective(ProjectSnapshot snapshot) =>
        snapshot.RuleOverrides.Any(r => r.Token == "#")
            ? snapshot.RuleOverrides : snapshot.RuleOverrides.Insert(0, new InputRule("#", null));

    public static void Validate(ProjectSnapshot snapshot)
    {
        if (snapshot.InputRuleOverrides is { IsDefault: true } || snapshot.RuleOverrides.Length > 256)
            throw new InvalidDataException("入力規則の一覧が不正です。");
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in snapshot.RuleOverrides)
        {
            if (rule is null) throw new InvalidDataException("入力規則がありません。");
            rule.Validate(snapshot);
            if (!tokens.Add(rule.Token)) throw new InvalidDataException("入力記号が重複しています。");
        }
    }

    public static ImmutableArray<InputRule> Set(ProjectSnapshot snapshot, InputRule rule, bool replaceExisting)
    {
        rule.Validate(snapshot);
        var exists = Effective(snapshot).Any(r => r.Token == rule.Token);
        if (exists != replaceExisting)
            throw new InvalidOperationException(exists ? "既存の規則です。明示的に変更してください。" : "変更対象の規則がありません。");
        var overrides = snapshot.RuleOverrides;
        var existing = overrides.FirstOrDefault(r => r.Token == rule.Token);
        var index = existing is null ? -1 : overrides.IndexOf(existing);
        return index < 0 ? overrides.Add(rule) : overrides.SetItem(index, rule);
    }

    public static ImmutableArray<InputRule> Remove(ProjectSnapshot snapshot, string token)
    {
        var rule = snapshot.RuleOverrides.FirstOrDefault(r => r.Token == token)
            ?? throw new InvalidOperationException("削除・初期化できる規則がありません。");
        return snapshot.RuleOverrides.Remove(rule);
    }
}
