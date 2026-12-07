using System.Windows;
using System.Windows.Controls;

namespace DictaMeeting.App.Controls;

/// <summary>
/// Panel que coloca a cada hijo según una fracción (0..1) del ancho disponible.
/// <see cref="StartProperty"/> es la posición; <see cref="SpanProperty"/> es el ancho como fracción.
/// Con Span = 0 el hijo conserva su ancho natural y se centra en la posición (marcas puntuales).
/// Se usa en la línea de tiempo del reproductor: marcas de capturas y franja de voces.
/// </summary>
public sealed class FractionalPanel : Panel
{
    public static readonly DependencyProperty StartProperty = DependencyProperty.RegisterAttached(
        "Start", typeof(double), typeof(FractionalPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(double), typeof(FractionalPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static double GetStart(DependencyObject element) => (double)element.GetValue(StartProperty);
    public static void SetStart(DependencyObject element, double value) => element.SetValue(StartProperty, value);
    public static double GetSpan(DependencyObject element) => (double)element.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject element, double value) => element.SetValue(SpanProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0;
        double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;

        foreach (UIElement child in InternalChildren)
        {
            var span = GetSpan(child);
            var childWidth = span > 0 ? Math.Max(1, span * width) : double.PositiveInfinity;
            child.Measure(new Size(childWidth, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width, double.IsInfinity(availableSize.Height) ? height : Math.Min(height, availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (UIElement child in InternalChildren)
        {
            var start = Math.Clamp(GetStart(child), 0, 1);
            var span = GetSpan(child);

            double x, w;
            if (span > 0)
            {
                x = start * finalSize.Width;
                w = Math.Max(1, Math.Min(span * finalSize.Width, finalSize.Width - x));
            }
            else
            {
                w = child.DesiredSize.Width;
                x = start * finalSize.Width - w / 2;
            }

            child.Arrange(new Rect(x, 0, w, finalSize.Height));
        }

        return finalSize;
    }
}
