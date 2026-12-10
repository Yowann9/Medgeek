using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Medgeek.Core;

namespace Medgeek.App.Converters;

/// <summary>
/// Gravité → couleur du voyant. Paramètre « text » : un texte « tout va bien » reste blanc
/// (seuls les problèmes sont colorés, comme dans les applis Apple) ; « muted » : gris.
/// </summary>
public sealed class SeverityToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is Severity.Ok or Severity.Unknown or Severity.Info && parameter is "text" or "muted")
            return Application.Current.TryFindResource(parameter is "text" ? "TextBrush" : "MutedBrush") as Brush ?? Brushes.White;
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

/// <summary>Problème du diagnostic → texte du bouton « Résoudre ».</summary>
public sealed class FixLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string id ? Medgeek.App.Services.FixService.For(id)?.Label ?? "" : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Problème du diagnostic → bouton « Résoudre » visible s'il existe une correction.</summary>
public sealed class FixVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Medgeek.Core.Finding f && Medgeek.App.Services.FixService.HasFix(f) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Objet non nul → Visible ; avec le paramètre « invert », visible si nul.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var visible = value is not null;
        if (parameter as string == "invert") visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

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
