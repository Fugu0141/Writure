using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Writure.Core.Templates;
using Writure.Core.Layout;
using Writure.Infrastructure.Graphics;

namespace Writure.Desktop.PartEditor;

internal static class TemplateCanvas
{
    public const double Scale = 96.0 / 72;
    public static IBrush Brush(uint color) => new SolidColorBrush(Color.FromUInt32(color));

    // Update controls in place: changing the field's dimensions must not destroy its
    // native caret, selection or input composition.
    public static string? ApplySizing(Canvas canvas, TemplateDefinition definition,
        Func<TemplateElement, string> text, double width, double height)
    {
        if (!definition.Elements.Any(e => e.Sizing != TextSizing.Manual)) return null;
        try
        {
            var measured = TemplateMeasurement.Resolve(definition, text, width, height);
            canvas.Width = measured.Width * Scale;
            canvas.Height = measured.Height * Scale;
            for (var i = 0; i < measured.Elements.Length; i++)
            {
                var item = measured.Elements[i];
                var control = canvas.Children[i];
                control.Width = item.Width * Scale;
                control.Height = item.Height * Scale;
                if (control is TextBox box) box.FontSize = item.Style.Size * Scale;
                else if (control is TextBlock label) label.FontSize = item.Style.Size * Scale;
            }
            return null;
        }
        catch (Exception ex)
        {
            // Keep the last successful geometry and native editable contents.
            return ex.Message;
        }
    }

    public static Canvas Create(TemplateDefinition definition, Func<TemplateElement, string> text,
        Func<TemplateElement, TextBox>? input = null, Func<string, Bitmap?>? image = null)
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
            else if (element.Kind == ElementKind.Image)
            {
                var bitmap = image?.Invoke(element.ImageId!);
                control = bitmap is not null
                    ? new Image { Source = bitmap, Stretch = Stretch.Uniform, IsHitTestVisible = false }
                    : new Border
                    {
                        Background = Brushes.MistyRose, BorderBrush = Brushes.IndianRed,
                        BorderThickness = new Thickness(1), IsHitTestVisible = false,
                        Child = new TextBlock { Text = "画像を表示できません", Foreground = Brushes.DarkRed,
                            TextWrapping = TextWrapping.Wrap }
                    };
            }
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
