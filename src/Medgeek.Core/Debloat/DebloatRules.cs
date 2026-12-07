using System.Globalization;
using System.Text.RegularExpressions;

namespace Medgeek.Core.Debloat;

/// <summary>Règles pures du module Debloat (testables sans Windows).</summary>
public static class DebloatRules
{
    /// <summary>
    /// Services que Medgeek ne touche jamais, même si un catalogue modifié le demande :
    /// sécurité, mises à jour, réseau, audio, démarrage de Windows.
    /// </summary>
    public static readonly IReadOnlySet<string> ProtectedServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "WdNisSvc", "SecurityHealthService", "Sense", "mpssvc", "BFE",
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "TrustedInstaller", "CryptSvc",
        "RpcSs", "RpcEptMapper", "DcomLaunch", "EventLog", "Schedule", "Winmgmt", "PlugPlay", "Power",
        "Dhcp", "Dnscache", "NlaSvc", "nsi", "LanmanWorkstation", "WlanSvc", "Wcmsvc",
        "Audiosrv", "AudioEndpointBuilder", "ProfSvc", "UserManager", "gpsvc", "SamSs", "LSM",
        "AppXSvc", "ClipSVC", "StateRepository", "wscsvc", "VaultSvc", "KeyIso", "EFS",
    };

    public static bool IsProtectedService(string name) => ProtectedServices.Contains(name.Trim());

    public static string StartText(ServiceStart start) => start switch
    {
        ServiceStart.Automatique => "automatique",
        ServiceStart.Manuel => "manuel",
        ServiceStart.Desactive => "désactivé",
        _ => start.ToString(),
    };

    public static string StartText(int start, bool delayed = false) => start switch
    {
        0 => "démarrage du système (boot)",
        1 => "système",
        2 => delayed ? "automatique (différé)" : "automatique",
        3 => "manuel",
        4 => "désactivé",
        _ => $"inconnu ({start})",
    };

    /// <summary>Nom de paquet correspondant à un motif avec jokers « * » (insensible à la casse).</summary>
    public static bool MatchesPattern(string packageName, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        var regex = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*") + "$";
        return Regex.IsMatch(packageName ?? "", regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>La valeur lue dans le registre correspond-elle à la valeur visée par le réglage ?</summary>
    public static bool ValueMatches(RegKind kind, string data, object? current)
    {
        if (current is null) return false;
        return kind switch
        {
            RegKind.DWord => current is int i && TryParseDWord(data, out var want) && i == want,
            RegKind.String => current is string s && string.Equals(s, data, StringComparison.Ordinal),
            _ => false,
        };
    }

    /// <summary>Lit un DWORD écrit en décimal ou en 0x… (les valeurs au-delà de int.MaxValue sont acceptées).</summary>
    public static bool TryParseDWord(string? text, out int value)
    {
        value = 0;
        var t = (text ?? "").Trim();
        long l;
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out l)) return false;
        }
        else if (!long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return false;
        if (l < int.MinValue || l > uint.MaxValue) return false;
        value = unchecked((int)l);
        return true;
    }

    /// <summary>
    /// État global d'un réglage à partir de l'état de chacune de ses actions
    /// (vrai = déjà en place, faux = à faire, null = sans objet sur ce PC).
    /// </summary>
    public static TweakState Combine(IEnumerable<bool?> actionStates)
    {
        var relevant = actionStates.Where(s => s.HasValue).Select(s => s!.Value).ToList();
        if (relevant.Count == 0) return TweakState.NonConcerne;
        if (relevant.All(s => s)) return TweakState.Applique;
        if (relevant.All(s => !s)) return TweakState.NonApplique;
        return TweakState.Partiel;
    }

    public static string StateText(TweakState state) => state switch
    {
        TweakState.NonApplique => "À appliquer",
        TweakState.Partiel => "Partiellement appliqué",
        TweakState.Applique => "Déjà appliqué",
        TweakState.NonConcerne => "Non concerné",
        _ => "",
    };

    /// <summary>Windows 11 = build 22000 ou plus.</summary>
    public static bool IsWindows11(int build) => build >= 22000;

    /// <summary>Le réglage s'applique-t-il à cette version de Windows ?</summary>
    public static bool AppliesTo(TweakDefinition tweak, int build) => !tweak.Windows11Only || IsWindows11(build);

    /// <summary>Identifiant de séance, triable par date (ex. 20261207-203015).</summary>
    public static string SessionId(DateTime date) => date.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    // -------------------------------------------------------------------------------------
    // Sauvegarde des valeurs de registre d'origine, quel que soit leur type
    // -------------------------------------------------------------------------------------

    /// <summary>Convertit une valeur lue dans le registre en texte pour le fichier d'annulation.</summary>
    public static string EncodeValue(object value) => value switch
    {
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        byte[] b => Convert.ToHexString(b),
        string[] m => string.Join("\n", m),
        string s => s,
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>
    /// Opération inverse de <see cref="EncodeValue"/>. <paramref name="kind"/> est le nom du type
    /// Windows (DWord, QWord, Binary, MultiString, String, ExpandString).
    /// </summary>
    public static object DecodeValue(string kind, string data) => kind switch
    {
        "DWord" => TryParseDWord(data, out var i) ? i : throw new FormatException($"DWORD invalide : {data}"),
        "QWord" => long.Parse(data, CultureInfo.InvariantCulture),
        "Binary" => Convert.FromHexString(data),
        "MultiString" => data.Length == 0 ? Array.Empty<string>() : data.Split('\n'),
        _ => data,
    };

    /// <summary>Contrôle d'un chemin de clé : relatif à la ruche, sans « HKEY_… » ni « \ » au début.</summary>
    public static bool IsValidKeyPath(string key) =>
        !string.IsNullOrWhiteSpace(key)
        && !key.StartsWith('\\') && !key.EndsWith('\\')
        && !key.StartsWith("HK", StringComparison.OrdinalIgnoreCase)
        && !key.Contains(@"\\", StringComparison.Ordinal);
}
