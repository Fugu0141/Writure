using System.Collections.Immutable;
using Writure.Core.Layout;
using Writure.Core.Model;
using Writure.Core.Templates;

namespace Writure.Infrastructure.Graphics;

// The native editor uses the same dimension calculation and font backend as
// publishing, while retaining native text controls for input.
public static class TemplateMeasurement
{
    public static MeasuredTemplate Resolve(TemplateDefinition definition,
        Func<TemplateElement, string> text, double availableWidth, double availableHeight)
    {
        definition.Validate();
        var instance = new DocumentPart(Guid.NewGuid(), PartKind.Body, "", null, definition.Reference,
            definition.DefaultFields().Select(f => f with
            {
                Text = text(definition.Elements.First(e => e.Id == f.ElementId))
            }).ToImmutableArray());
        // Fixed labels may use draft values; callers supply the definition's label text.
        var snapshot = new ProjectSnapshot(Guid.NewGuid(), "Measurement", 0, [instance], [definition]);
        using var backend = new SkiaTextBackend(snapshot, loadImages: false);
        return new TemplateSizing(backend).Resolve(definition, text, availableWidth, availableHeight);
    }
}
