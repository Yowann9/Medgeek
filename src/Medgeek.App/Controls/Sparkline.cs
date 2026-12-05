using System.Windows;
using System.Windows.Media;

namespace Medgeek.App.Controls;

/// <summary>
/// Mini-graphique léger (une courbe), sans bibliothèque externe.
/// L'échelle s'adapte automatiquement aux valeurs affichées.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.Teal, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Valeurs, de la plus ancienne à la plus récente.</summary>
    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var values = Values;
        double w = ActualWidth, h = ActualHeight;
        // Fond transparent pour que l'info-bulle fonctionne sur toute la surface
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (values is null || values.Count < 2 || w <= 2 || h <= 2) return;

        double min = values.Min(), max = values.Max();
        if (max - min < 1e-6) { max += 0.5; min -= 0.5; }

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            for (int i = 0; i < values.Count; i++)
            {
                double x = w * i / (values.Count - 1);
                double y = h - 1 - (h - 2) * (values[i] - min) / (max - min);
                if (i == 0) ctx.BeginFigure(new Point(x, y), false, false);
                else ctx.LineTo(new Point(x, y), true, false);
            }
        }
        geometry.Freeze();

        var pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}
