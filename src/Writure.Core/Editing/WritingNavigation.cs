using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Editing;

// For gaps, PartId is the preceding flowing part (null means document start).
public readonly record struct WritingTarget(Guid? PartId, Guid? FieldId = null, bool IsGap = false);

public static class WritingNavigation
{
    public static ImmutableArray<WritingTarget> Flow(ProjectSnapshot snapshot)
    {
        var items = ImmutableArray.CreateBuilder<WritingTarget>();
        items.Add(new(null, IsGap: true));
        foreach (var part in snapshot.Parts.Where(p => p.Placement is null))
        {
            items.AddRange(Fields(snapshot, part.Id));
            items.Add(new(part.Id, IsGap: true));
        }
        return items.ToImmutable();
    }

    public static ImmutableArray<WritingTarget> Fields(ProjectSnapshot snapshot, Guid id)
    {
        var part = snapshot.Parts.First(p => p.Id == id);
        if (part.Template is not { } reference) return [new(id)];
        return snapshot.GetTemplate(reference).Elements.Where(e => e.IsField)
            .Select(e => new WritingTarget(id, e.Id)).ToImmutableArray();
    }

    // Within one logical part, never skip a nonprinting field or cross a gap.
    public static WritingTarget? AdjacentField(ProjectSnapshot snapshot, WritingTarget current, bool reverse)
    {
        if (current.IsGap || current.PartId is not Guid id || !snapshot.Parts.Any(p => p.Id == id))
            return null;
        var order = Fields(snapshot, id);
        var index = order.IndexOf(current);
        if (index < 0) return null;
        var next = index + (reverse ? -1 : 1);
        return next >= 0 && next < order.Length ? order[next] : null;
    }

    public static WritingTarget? Adjacent(ProjectSnapshot snapshot, WritingTarget current, bool reverse)
    {
        var fixedPart = !current.IsGap && current.PartId is Guid id &&
            snapshot.Parts.Any(p => p.Id == id && p.Placement is not null);
        var order = fixedPart ? Fields(snapshot, current.PartId!.Value) : Flow(snapshot);
        var index = order.IndexOf(current);
        if (index < 0) return null;
        var next = index + (reverse ? -1 : 1);
        return next >= 0 && next < order.Length ? order[next] : null;
    }
}
