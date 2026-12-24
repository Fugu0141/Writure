using Writure.Core.Templates;
using Xunit;

namespace Writure.Tests;

public sealed class TemplateGeometryTests
{
    private static TemplateElement Element() =>
        new(Guid.NewGuid(), ElementKind.Rectangle, 10, 10, 40, 20, 0xff123456, "", null);

    [Fact]
    public void MoveClampsWithoutChangingSizeOrIdentity()
    {
        var original = Element();
        var moved = TemplateGeometry.Adjust(original, 100, 80, 200, -30, false);
        Assert.Equal(60, moved.X);
        Assert.Equal(0, moved.Y);
        Assert.Equal(original.Width, moved.Width);
        Assert.Equal(original.Id, moved.Id);
        Assert.Equal(10, original.X);
    }

    [Fact]
    public void ResizeClampsInsideRoot()
    {
        var changed = TemplateGeometry.Adjust(Element(), 100, 80, 1000, -1000, true);
        Assert.Equal(90, changed.Width);
        Assert.Equal(1, changed.Height);
        Assert.Equal(10, changed.X);
        Assert.Equal(10, changed.Y);
    }
}
