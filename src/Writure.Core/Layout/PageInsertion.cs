using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Layout;

public sealed record PageInsertionTarget(Guid? After, string Label);

// Physical page membership determines which logical gaps may be offered.
// A continuation of a single part is never itself a new logical gap.
public static class PageInsertion
{
    public static ImmutableArray<PageInsertionTarget> Gaps(ProjectSnapshot snapshot, PagePartIndex index, int page)
    {
        if (page < 0 || page >= index.PageCount) throw new ArgumentOutOfRangeException(nameof(page));
        var flow = snapshot.Parts.Where(p => p.Placement is null).ToArray();
        var result = ImmutableArray.CreateBuilder<PageInsertionTarget>();
        var seen = new HashSet<Guid?>();
        void Add(Guid? after, string label)
        {
            if (seen.Add(after)) result.Add(new(after, label));
        }
        if (page == 0) Add(null, "文書の先頭");
        for (var i = 0; i < flow.Length; i++)
        {
            var p = flow[i];
            var pages = index.PagesForPart(p.Id);
            if (pages.IsEmpty) continue;
            var name = p.Template is { } t ? snapshot.GetTemplate(t).Name :
                p.Kind == PartKind.Heading ? "見出し" : "本文";
            var summary = (p.FieldValues is { } fields ? string.Join(" ", fields.Select(f => f.Text)) : p.Text)
                .Replace('\r', ' ').Replace('\n', ' ');
            if (summary.Length > 24) summary = summary[..24] + "…";
            var label = $"{i + 1}. {name}: {summary}";
            if (pages[0] == page) Add(i == 0 ? null : flow[i - 1].Id, label + " の前");
            if (pages[^1] == page) Add(p.Id, label + " の後");
        }
        if (page == index.PageCount - 1) Add(flow.LastOrDefault()?.Id, "文書の末尾");
        return result.ToImmutable();
    }
}
