using System.Windows;
using System.Windows.Controls;

namespace DictaMeeting.App.Controls;

/// <summary>
/// Panel para dos grupos (barras de herramientas, cabeceras): comparten fila mientras caben y, si no,
/// el segundo baja a una fila propia. Evita que se solapen cuando el panel lateral es estrecho.
/// </summary>
public sealed class SplitWrapPanel : Panel
{
    public static readonly DependencyProperty AlignSecondRightProperty = DependencyProperty.Register(
        nameof(AlignSecondRight), typeof(bool), typeof(SplitWrapPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(SplitWrapPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private const double RowSpacing = 6;

    /// <summary>Separación entre los grupos cuando comparten fila (no sangra el segundo cuando baja).</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>Con ambos grupos en la misma fila, pega el segundo al borde derecho.</summary>
    public bool AlignSecondRight
    {
        get => (bool)GetValue(AlignSecondRightProperty);
        set => SetValue(AlignSecondRightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var childConstraint = new Size(availableSize.Width, double.PositiveInfinity);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(childConstraint);
        }

        var (first, second) = GetSizes();
        if (Fits(first, second, availableSize.Width))
        {
            return new Size(first.Width + Gap(second) + second.Width, Math.Max(first.Height, second.Height));
        }

        return new Size(Math.Max(first.Width, second.Width), first.Height + RowSpacing + second.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count == 0) return finalSize;

        var (first, second) = GetSizes();
        var sameRow = Fits(first, second, finalSize.Width);
        var rowHeight = sameRow ? Math.Max(first.Height, second.Height) : first.Height;

        InternalChildren[0].Arrange(new Rect(0, (rowHeight - first.Height) / 2, first.Width, first.Height));

        if (InternalChildren.Count > 1)
        {
            var x = sameRow ? (AlignSecondRight ? finalSize.Width - second.Width : first.Width + ColumnSpacing) : 0;
            var y = sameRow ? (rowHeight - second.Height) / 2 : first.Height + RowSpacing;
            InternalChildren[1].Arrange(new Rect(x, y, second.Width, second.Height));
        }

        return finalSize;
    }

    private (Size First, Size Second) GetSizes() => (
        InternalChildren.Count > 0 ? InternalChildren[0].DesiredSize : default,
        InternalChildren.Count > 1 ? InternalChildren[1].DesiredSize : default);

    // Un segundo grupo oculto mide 0 y no debe forzar una fila vacía
    private bool Fits(Size first, Size second, double width) =>
        second.Width <= 0 || first.Width + ColumnSpacing + second.Width <= width + 0.5;

    private double Gap(Size second) => second.Width > 0 ? ColumnSpacing : 0;
}
