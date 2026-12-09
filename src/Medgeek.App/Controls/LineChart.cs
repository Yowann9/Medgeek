using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Medgeek.App.Controls;

/// <summary>
/// Graphique en courbes (une ou deux séries) avec grille, échelle automatique, légende et valeurs
/// actuelles / maximales. Les valeurs NaN coupent la courbe (capteur momentanément muet).
/// </summary>
public sealed class LineChart : FrameworkElement
{
    private static FrameworkPropertyMetadata Meta(object? def = null) =>
        new(def, FrameworkPropertyMetadataOptions.AffectsRender);

    public static readonly DependencyProperty Series1Property = DependencyProperty.Register(nameof(Series1), typeof(IReadOnlyList<double>), typeof(LineChart), Meta());
    public static readonly DependencyProperty Series2Property = DependencyProperty.Register(nameof(Series2), typeof(IReadOnlyList<double>), typeof(LineChart), Meta());
    public static readonly DependencyProperty Stroke1Property = DependencyProperty.Register(nameof(Stroke1), typeof(Brush), typeof(LineChart), Meta(Brushes.DeepSkyBlue));
    public static readonly DependencyProperty Stroke2Property = DependencyProperty.Register(nameof(Stroke2), typeof(Brush), typeof(LineChart), Meta(Brushes.Orange));
    public static readonly DependencyProperty Label1Property = DependencyProperty.Register(nameof(Label1), typeof(string), typeof(LineChart), Meta(""));
    public static readonly DependencyProperty Label2Property = DependencyProperty.Register(nameof(Label2), typeof(string), typeof(LineChart), Meta(""));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(LineChart), Meta(""));
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(LineChart), Meta(""));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum), typeof(double), typeof(LineChart), Meta(double.NaN));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(LineChart), Meta(double.NaN));
    /// <summary>Ligne de seuil (ex. limite de température), NaN = aucune.</summary>
    public static readonly DependencyProperty LimitProperty = DependencyProperty.Register(nameof(Limit), typeof(double), typeof(LineChart), Meta(double.NaN));

    public IReadOnlyList<double>? Series1 { get => (IReadOnlyList<double>?)GetValue(Series1Property); set => SetValue(Series1Property, value); }
    public IReadOnlyList<double>? Series2 { get => (IReadOnlyList<double>?)GetValue(Series2Property); set => SetValue(Series2Property, value); }
    public Brush Stroke1 { get => (Brush)GetValue(Stroke1Property); set => SetValue(Stroke1Property, value); }
    public Brush Stroke2 { get => (Brush)GetValue(Stroke2Property); set => SetValue(Stroke2Property, value); }
    public string Label1 { get => (string)GetValue(Label1Property); set => SetValue(Label1Property, value); }
    public string Label2 { get => (string)GetValue(Label2Property); set => SetValue(Label2Property, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Limit { get => (double)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }

    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)));
    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0xA4, 0xB2)));
    private static readonly Brush TitleBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xED, 0xF3)));
    private static readonly Brush LimitBrush = Freeze(new SolidColorBrush(Color.FromArgb(160, 0xF8, 0x51, 0x49)));
    private static readonly Typeface Face = new("Segoe UI");

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    private FormattedText Text(string s, double size, Brush brush) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 60 || h < 50) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        const double left = 44, top = 28, right = 8, bottom = 16;
        var plot = new Rect(left, top, Math.Max(1, w - left - right), Math.Max(1, h - top - bottom));

        // Titre et légende avec la valeur actuelle et le maximum
        dc.DrawText(Text(Title, 13, TitleBrush), new Point(0, 2));
        double lx = Text(Title, 13, TitleBrush).Width + 16;
        foreach (var (series, brush, label) in new[] { (Series1, Stroke1, Label1), (Series2, Stroke2, Label2) })
        {
            if (series is null || series.Count == 0 || string.IsNullOrEmpty(label)) continue;
            var valid = series.Where(v => !double.IsNaN(v)).ToList();
            var cur = valid.Count > 0 ? valid[^1] : double.NaN;
            var max = valid.Count > 0 ? valid.Max() : double.NaN;
            var legend = Text($"{label} {Fmt(cur)} (max {Fmt(max)})", 11.5, brush);
            dc.DrawRectangle(brush, null, new Rect(lx, 9, 8, 8));
            dc.DrawText(legend, new Point(lx + 12, 4));
            lx += legend.Width + 28;
        }

        // Échelle
        var all = (Series1 ?? []).Concat(Series2 ?? []).Where(v => !double.IsNaN(v)).ToList();
        if (all.Count == 0)
        {
            var wait = Text("Les courbes s'affichent pendant le test.", 12, TextBrush);
            dc.DrawText(wait, new Point(plot.Left + (plot.Width - wait.Width) / 2, plot.Top + (plot.Height - wait.Height) / 2));
            return;
        }
        double min = double.IsNaN(Minimum) ? (all.Count > 0 ? all.Min() : 0) : Minimum;
        double max2 = double.IsNaN(Maximum) ? (all.Count > 0 ? all.Max() : 1) : Maximum;
        if (!double.IsNaN(Limit)) max2 = Math.Max(max2, Limit + 2);
        if (max2 - min < 1) { max2 += 1; min -= 1; }
        var pad = (max2 - min) * 0.08;
        if (double.IsNaN(Minimum)) min = Math.Max(0, min - pad);
        if (double.IsNaN(Maximum)) max2 += pad;

        double Y(double v) => plot.Bottom - (v - min) / (max2 - min) * plot.Height;

        var pen = new Pen(GridBrush, 1);
        for (int i = 0; i <= 4; i++)
        {
            var v = min + (max2 - min) * i / 4;
            var y = Y(v);
            dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
            var t = Text(Fmt(v), 10.5, TextBrush);
            dc.DrawText(t, new Point(plot.Left - t.Width - 6, y - t.Height / 2));
        }
        if (!double.IsNaN(Limit))
        {
            var y = Y(Limit);
            dc.DrawLine(new Pen(LimitBrush, 1) { DashStyle = DashStyles.Dash }, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        Draw(dc, Series2, Stroke2, plot, Y);
        Draw(dc, Series1, Stroke1, plot, Y);
    }

    private string Fmt(double v) => double.IsNaN(v) ? "—" : v.ToString(Math.Abs(v) >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + (Unit.Length > 0 ? " " + Unit : "");

    private static void Draw(DrawingContext dc, IReadOnlyList<double>? s, Brush brush, Rect plot, Func<double, double> y)
    {
        if (s is null || s.Count < 2) return;
        var n = s.Count;
        var step = Math.Max(1, n / (int)Math.Max(1, plot.Width)); // au plus un point par pixel
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            bool open = false;
            for (int i = 0; i < n; i += step)
            {
                var v = s[i];
                if (double.IsNaN(v)) { open = false; continue; }
                var p = new Point(plot.Left + (double)i / (n - 1) * plot.Width, y(v));
                if (!open) { g.BeginFigure(p, false, false); open = true; }
                else g.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(brush, 1.6), geo);
    }
}
