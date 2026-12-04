using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.IL;

public static class FlowPermutation
{
    public static ProjectSnapshot Apply(ProjectSnapshot snapshot, ImmutableArray<Guid> order)
    {
        var flow = snapshot.Parts.Where(p => p.Placement is null).ToDictionary(p => p.Id);
        if (order.IsDefault || order.Length != flow.Count ||
            order.Distinct().Count() != order.Length || order.Any(id => !flow.ContainsKey(id)))
            throw new ArgumentException("Invalid flow permutation.", nameof(order));
        var next = 0;
        return snapshot with { Parts = snapshot.Parts.Select(p =>
            p.Placement is null ? flow[order[next++]] : p).ToImmutableArray() };
    }
}
