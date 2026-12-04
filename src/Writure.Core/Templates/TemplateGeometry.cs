namespace Writure.Core.Templates;

public static class TemplateGeometry
{
    // Draft manipulation only. Callers commit the resulting element on release.
    public static TemplateElement Adjust(TemplateElement element, double rootWidth, double rootHeight,
        double dx, double dy, bool resize)
    {
        element.Validate(rootWidth, rootHeight);
        if (!double.IsFinite(dx) || !double.IsFinite(dy))
            throw new ArgumentException("Invalid pointer displacement.");
        var maxWidth = Math.Min(rootWidth - element.X, element.MaximumWidth ?? double.MaxValue);
        var next = resize
            ? element with {
                Width = Math.Clamp(element.Width + dx, Math.Min(1, maxWidth), maxWidth),
                Height = Math.Clamp(element.Height + dy, Math.Min(1, rootHeight - element.Y), rootHeight - element.Y) }
            : element with {
                X = Math.Clamp(element.X + dx, 0, Math.Max(0, rootWidth - element.Width)),
                Y = Math.Clamp(element.Y + dy, 0, Math.Max(0, rootHeight - element.Height)) };
        next.Validate(rootWidth, rootHeight);
        return next;
    }
}
