using Writure.Core.Layout;

namespace Writure.Core.Model;

// An explicitly ordered region of one logical body. Coordinates are in
// physical points relative to the printable top-left corner, like FixedPlacement.
// The source span is a measured result, never persisted on the region.
public sealed record LinkedTextRegion(Guid Id, int PageIndex, double X, double Y, double Width, double Height)
{
    public const int MaxRegions = 256;

    public void Validate()
    {
        if (Id == Guid.Empty || PageIndex < 0 || PageIndex >= FixedPlacement.MaxPageCount ||
            !new[] { X, Y, Width, Height, X + Width, Y + Height }.All(double.IsFinite) ||
            X < 0 || Y < 0 || Width <= 0 || Height <= 0 ||
            X + Width > 10000 || Y + Height > 10000)
            throw new InvalidDataException("連結本文領域の座標または寸法が不正です。");
    }

    public PaperRect OnPaper(PaperSize paper) =>
        new(paper.Margin + X, paper.Margin + Y, Width, Height);
}
