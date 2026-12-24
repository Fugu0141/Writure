namespace Writure.Core.Layout;

// Deterministic variable-size shelf; positions are physical points.
// A shelf never changes the measured dimensions of a root.
internal sealed class ShelfRow(double width)
{
    public const double Gap = 6;
    private double _used;
    public Guid? LastId { get; private set; }
    public double Height { get; private set; }
    public double NextX => _used + (LastId is null ? 0 : Gap);

    public bool CanFit(double itemWidth) => itemWidth > 0 &&
        _used + (LastId is null ? 0 : Gap) + itemWidth <= width + 0.00001;

    public double Add(Guid id, double itemWidth, double itemHeight)
    {
        if (!CanFit(itemWidth) || !double.IsFinite(itemHeight) || itemHeight <= 0)
            throw new InvalidOperationException("Invalid shelf geometry.");
        var x = _used + (LastId is null ? 0 : Gap);
        _used = x + itemWidth; Height = Math.Max(Height, itemHeight); LastId = id;
        return x;
    }

    public void Clear() { _used = 0; Height = 0; LastId = null; }
}
