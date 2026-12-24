using System.Collections.Immutable;

namespace Writure.Core.Layout;

// Physical pages are transient projections of stable logical parts.
// Empty, nonprinting inputs deliberately have no page assignment.
public sealed record PageTextTarget(Guid PartId, Guid? FieldId, int Start, string Preview);

public sealed class PagePartIndex
{
    private readonly ImmutableArray<ImmutableArray<Guid>> _partsByPage;
    private readonly Dictionary<Guid, ImmutableArray<int>> _pagesByPart;
    private readonly ImmutableArray<ImmutableArray<PageTextTarget>> _targets;
    public int PageCount => _partsByPage.Length;

    public PagePartIndex(ImmutableArray<PageLayout> pages)
    {
        if (pages.IsDefaultOrEmpty) throw new ArgumentException("A complete layout is required.", nameof(pages));
        var forward = ImmutableArray.CreateBuilder<ImmutableArray<Guid>>(pages.Length);
        var reverse = new Dictionary<Guid, List<int>>();
        for (var i = 0; i < pages.Length; i++)
        {
            IEnumerable<DrawCommand> commands = pages[i].Commands.IsDefault
                ? pages[i].Lines.Cast<DrawCommand>() : pages[i].Commands;
            var parts = commands.Select(c => c switch
            {
                DrawLine line => line.PartId,
                DrawRectangle rectangle => rectangle.PartId,
                DrawImage image => image.PartId,
                _ => throw new InvalidDataException("Unknown drawing command.")
            }).Concat(pages[i].LinkedFragments.IsDefaultOrEmpty ? Enumerable.Empty<Guid>() :
                pages[i].LinkedFragments.Select(f => f.PartId)).Distinct().ToImmutableArray();
            forward.Add(parts);
            foreach (var id in parts)
            {
                if (!reverse.TryGetValue(id, out var indices)) reverse.Add(id, indices = []);
                indices.Add(i);
            }
        }
        _targets = pages.Select(p => p.Lines.Where(l => l.Source is not null)
            .Select(l => new PageTextTarget(l.PartId, l.Source!.FieldId, l.Source.Start, l.Text))
            .ToImmutableArray()).ToImmutableArray();
        _partsByPage = forward.ToImmutable();
        _pagesByPart = reverse.ToDictionary(p => p.Key, p => p.Value.ToImmutableArray());
    }

    public ImmutableArray<Guid> PartsOnPage(int pageIndex) => _partsByPage[pageIndex];

    public ImmutableArray<int> PagesForPart(Guid id) =>
        _pagesByPart.TryGetValue(id, out var pages) ? pages : [];

    public ImmutableArray<PageTextTarget> TextTargets(int pageIndex) => _targets[pageIndex];

    public int PageForSelection(Guid? id, int preferred)
    {
        if (id is Guid partId)
        {
            var pages = PagesForPart(partId);
            if (!pages.IsEmpty) return pages.Contains(preferred) ? preferred : pages[0];
        }
        return Math.Clamp(preferred, 0, PageCount - 1);
    }
}
