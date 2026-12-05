using System.Globalization;
using System.Management;

namespace Medgeek.Hardware.Inventory;

/// <summary>Petits utilitaires pour lire WMI sans faire planter l'appli sur une propriété absente.</summary>
internal static class Wmi
{
    public const string Cimv2 = @"root\cimv2";
    public const string RootWmi = @"root\wmi";
    public const string Storage = @"root\Microsoft\Windows\Storage";

    /// <summary>Exécute une requête et renvoie les objets (liste vide en cas d'échec).</summary>
    public static List<ManagementBaseObject> Query(string scope, string wql, List<string>? errors = null)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            searcher.Options.Timeout = TimeSpan.FromSeconds(20);
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (Exception ex)
        {
            errors?.Add($"WMI « {wql} » : {ex.Message}");
            return [];
        }
    }

    public static object? Get(this ManagementBaseObject o, string name)
    {
        try { return o[name]; }
        catch { return null; }
    }

    public static string Str(this ManagementBaseObject o, string name) =>
        (o.Get(name)?.ToString() ?? "").Trim();

    public static long Long(this ManagementBaseObject o, string name)
    {
        var v = o.Get(name);
        if (v is null) return 0;
        try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
        catch { return 0; }
    }

    public static int Int(this ManagementBaseObject o, string name) => (int)Math.Clamp(o.Long(name), int.MinValue, int.MaxValue);

    /// <summary>Date WMI au format DMTF ("20240301000000.000000+000").</summary>
    public static DateTime? Date(this ManagementBaseObject o, string name)
    {
        var s = o.Str(name);
        if (s.Length < 14) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s); }
        catch
        {
            return DateTime.TryParseExact(s[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d : null;
        }
    }

    /// <summary>Décode les tableaux de codes de caractères de WmiMonitorID.</summary>
    public static string DecodeChars(this ManagementBaseObject o, string name)
    {
        if (o.Get(name) is not Array arr) return "";
        var chars = arr.Cast<object>()
            .Select(x => Convert.ToInt32(x, CultureInfo.InvariantCulture))
            .TakeWhile(c => c != 0)
            .Select(c => (char)c);
        return new string(chars.ToArray()).Trim();
    }
}
