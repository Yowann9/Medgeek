using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Medgeek.Core;

namespace Medgeek.App.Converters;

/// <summary>Gravité → couleur du voyant.</summary>
public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value is Severity s
            ? s switch
            {
                Severity.Ok => "OkBrush",
                Severity.Warning => "WarnBrush",
                Severity.Critical => "CritBrush",
                Severity.Info => "InfoBrush",
                _ => "UnknownBrush",
            }
            : "UnknownBrush";
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool → Visible / Collapsed (paramètre "invert" pour inverser).</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var b = value is bool v && v;
        if (parameter as string == "invert") b = !b;
        return b ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Chaîne vide ou null → Collapsed.</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Nombre > 0 → Visible, sinon Collapsed.</summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    /// <summary>Visible si le nombre est &gt; 0 ; avec le paramètre « empty », visible si 0.</summary>
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var hasItems = value is int n && n > 0;
        if (parameter as string == "empty") hasItems = !hasItems;
        return hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Inverse un booléen (ex. désactiver les choix pendant un test).</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}
