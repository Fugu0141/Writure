using System.Collections.Immutable;

namespace Writure.Core.Layout;

public sealed record PageFragmentTarget(int PageIndex, PageTextTarget Text);

// Navigation uses original UTF-16 boundaries, never rendered string lengths.
// Only the same logical input is eligible, even across blank or unrelated pages.
public static class PageFragmentNavigation
{
    private sealed record Fragment(int Page, int Start, int End);

    private static IEnumerable<Fragment> Fragments(ImmutableArray<PageLayout> pages, Guid partId, Guid? fieldId)
    {
        for (var i = 0; i < pages.Length; i++)
        {
            var sources = pages[i].Lines.Where(l => l.PartId == partId && l.InputWidth is > 0 &&
                l.Source is { } s && s.FieldId == fieldId && !s.CaretOffsets.IsDefaultOrEmpty)
                .Select(l => l.Source!).ToArray();
            if (sources.Length != 0)
                yield return new(i, sources.Min(s => s.Start), sources.Max(s => s.CaretOffsets[^1]));
        }
    }

    public static PageFragmentTarget? Adjacent(ImmutableArray<PageLayout> pages, Guid partId, Guid? fieldId,
        int currentPage, bool reverse)
    {
        var fragments = Fragments(pages, partId, fieldId);
        var next = reverse ? fragments.LastOrDefault(f => f.Page < currentPage)
            : fragments.FirstOrDefault(f => f.Page > currentPage);
        return next is null ? null : new(next.Page, new(partId, fieldId, reverse ? next.End : next.Start, ""));
    }

    public static PageFragmentTarget? Endpoint(ImmutableArray<PageLayout> pages, Guid partId, Guid? fieldId,
        bool end)
    {
        var fragments = Fragments(pages, partId, fieldId);
        var fragment = end ? fragments.LastOrDefault() : fragments.FirstOrDefault();
        return fragment is null ? null : new(fragment.Page,
            new(partId, fieldId, end ? fragment.End : fragment.Start, ""));
    }

    public static PageFragmentTarget? AtCaret(ImmutableArray<PageLayout> pages, Guid partId, Guid? fieldId,
        int caret, int preferredPage)
    {
        if (caret < 0) return null;
        var fragments = Fragments(pages, partId, fieldId).ToArray();
        // At a wrap boundary both pages can own the same caret. Prefer the
        // current page, then the closest physical page, without moving text.
        var exact = fragments.Where(f => f.Start <= caret && caret <= f.End)
            .OrderBy(f => Math.Abs((long)f.Page - preferredPage)).FirstOrDefault();
        if (exact is not null) return new(exact.Page, new(partId, fieldId, caret, ""));
        // A newline between fragments is not drawn. Preserve the exact caret
        // by opening the whole field rather than inventing a new source offset.
        var previous = fragments.LastOrDefault(f => f.End < caret);
        var next = fragments.FirstOrDefault(f => f.Start > caret);
        if (previous is null || next is null) return null;
        var closest = caret - previous.End <= next.Start - caret ? previous : next;
        return new(closest.Page, new(partId, fieldId, caret, ""));
    }
}
