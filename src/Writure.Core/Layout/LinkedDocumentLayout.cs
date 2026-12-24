using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Layout;

// A parent identity remains available even for empty explicit regions.
public sealed record LinkedPageFragment(Guid PartId, LinkedTextFragment Fragment);
internal sealed record LinkedDocumentResult(
    ImmutableArray<LinkedPageFragment> Fragments, IReadOnlyDictionary<int, PaperRect[]> Reserved, string? Diagnostic);

// Reserve all explicit capacities and prior chains' measured overflow intervals.
internal static class LinkedDocumentLayout
{
    public static LinkedDocumentResult Arrange(ProjectSnapshot snapshot, PaperSize paper, int pageLimit,
        ITextMeasurer measurer, IReadOnlyDictionary<int, PaperRect[]> assisted)
    {
        var parts = snapshot.Parts.Where(p => p.HasLinkedRegions).ToArray();
        var allFrames = parts.SelectMany(p => p.LinkedRegions!.Value.Select(r =>
            (Owner: p.Id, Page: r.PageIndex, Bounds: r.OnPaper(paper)))).ToArray();
        var overflow = new Dictionary<int, List<PaperRect>>();
        var fragments = ImmutableArray.CreateBuilder<LinkedPageFragment>();
        LinkedDocumentResult Fail(string why) => new([], assisted, why);

        Dictionary<int, PaperRect[]> Reservations(Guid? except)
        {
            var map = assisted.ToDictionary(p => p.Key, p => p.Value.ToList());
            void Add(int page, PaperRect bounds)
            {
                if (!map.TryGetValue(page, out var list)) map.Add(page, list = []);
                list.Add(bounds);
            }
            foreach (var frame in allFrames)
                if (frame.Owner != except) Add(frame.Page, frame.Bounds);
            foreach (var (page, boxes) in overflow)
                foreach (var box in boxes) Add(page, box);
            return map.ToDictionary(p => p.Key, p => p.Value.ToArray());
        }

        var engine = new LinkedTextLayout(measurer);
        foreach (var part in parts)
        {
            var result = engine.Arrange(part.Id, part.Text, paper, part.LinkedRegions!.Value,
                Reservations(part.Id), pageLimit);
            if (!result.IsSuccess) return Fail(result.Diagnostic ?? "連結本文を組版できません。");
            foreach (var fragment in result.Fragments)
            {
                fragments.Add(new(part.Id, fragment));
                if (fragment.RegionId is not null) continue;
                if (!overflow.TryGetValue(fragment.PageIndex, out var boxes))
                    overflow.Add(fragment.PageIndex, boxes = []);
                foreach (var line in fragment.Lines)
                {
                    var extent = measurer.Measure(line.Text, line.Style);
                    var metrics = measurer.GetMetrics(line.Style);
                    boxes.Add(new(line.X + Math.Min(0, extent.Left), line.Baseline - metrics.AboveBaseline,
                        line.InputWidth!.Value, metrics.AboveBaseline + metrics.BelowBaseline));
                }
            }
        }
        return new(fragments.ToImmutable(), Reservations(null), null);
    }
}
