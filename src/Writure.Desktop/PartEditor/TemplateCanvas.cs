using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Writure.Core.Templates;

namespace Writure.Desktop.PartEditor;

internal static class TemplateCanvas
{
    public const double Scale = 96.0 / 72;
    public static IBrush Brush(uint color) => new SolidColorBrush(Color.FromUInt32(color));

    public static Canvas Create(TemplateDefinition definition, Func<TemplateElement, string> text,
        Func<TemplateElement, TextBox>? input = null)
    {
        var canvas = new Canvas
        {
            Width = definition.Width * Scale, Height = definition.Height * Scale,
            HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, ClipToBounds = true
        };
        foreach (var element in definition.Elements)
        {
            Control control;
            if (element.Kind == ElementKind.Rectangle)
                control = new Border { Background = Brush(element.Color), IsHitTestVisible = false };
            else if (element.IsField && input is not null)
                control = input(element);
            else
                control = new TextBlock
                {
                    Text = text(element), Foreground = Brush(element.Color),
                    FontSize = element.FontSize * Scale, FontWeight = element.Bold ? FontWeight.Bold : FontWeight.Normal,
                    TextWrapping = TextWrapping.Wrap, IsHitTestVisible = false
                };
            control.Width = element.Width * Scale;
            control.Height = element.Height * Scale;
            control.ClipToBounds = true;
            Canvas.SetLeft(control, element.X * Scale);
            Canvas.SetTop(control, element.Y * Scale);
            canvas.Children.Add(control);
        }
        return canvas;
    }
}
