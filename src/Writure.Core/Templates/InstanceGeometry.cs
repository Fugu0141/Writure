using System.Collections.Immutable;
using Writure.Core.Model;

namespace Writure.Core.Templates;

// A projection only: never modifies the stored definition or child IDs.
public static class InstanceGeometry
{
    public static TemplateDefinition Resolve(TemplateDefinition definition, InstanceSize? size)
    {
        if (size is null) return definition;
        size.Validate();
        bool Background(TemplateElement e) => e.Kind == ElementKind.Rectangle &&
            e.X == 0 && e.Y == 0 && e.Width == definition.Width && e.Height == definition.Height;
        var content = definition.Elements.Where(e => !Background(e)).ToArray();
        var projected = definition with { Width = size.Width, Height = size.Height,
            Elements = definition.Elements.Select(e =>
            {
                if (Background(e)) return e with { Width = size.Width, Height = size.Height };
                if (content.Length != 1 || e.Kind is not (ElementKind.Text or ElementKind.Image)) return e;
                var w = size.Width - (definition.Width - e.Width);
                var h = size.Height - (definition.Height - e.Height);
                if (w <= 0 || h <= 0) throw new InvalidDataException("余白を維持するとパーツが収まりません。");
                if (e.Kind == ElementKind.Image)
                {
                    var scale = Math.Min(w / e.Width, h / e.Height);
                    return e with { Width = Math.Min(w, e.Width * scale), Height = Math.Min(h, e.Height * scale) };
                }
                var max = e.Sizing == TextSizing.FreeWidth ? Math.Min(e.MaximumWidth!.Value, w) : (double?)null;
                return e with { Width = max is double limit ? Math.Min(w, limit) : w, Height = h, MaximumWidth = max };
            }).ToImmutableArray()
        };
        projected.Validate();
        return projected;
    }
}
