using Medgeek.Core.Debloat;
using Microsoft.Win32;

namespace Medgeek.Debloat;

/// <summary>Lecture, écriture et remise en état des valeurs de registre des réglages.</summary>
internal static class RegistryTweaks
{
    private static RegistryKey Base(RegHive hive) => RegistryKey.OpenBaseKey(
        hive == RegHive.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, RegistryView.Registry64);

    /// <summary>La valeur est-elle déjà celle visée ?</summary>
    public static bool IsApplied(RegistryValueAction a)
    {
        using var root = Base(a.Hive);
        using var key = root.OpenSubKey(a.Key);
        var current = key?.GetValue(a.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return DebloatRules.ValueMatches(a.Kind, a.Data, current);
    }

    /// <summary>Écrit la valeur et renvoie de quoi revenir en arrière.</summary>
    public static RegistryUndo Apply(RegistryValueAction a, string tweakId)
    {
        if (!DebloatRules.IsValidKeyPath(a.Key)) throw new ArgumentException($"Chemin de clé invalide : {a.Key}");
        using var root = Base(a.Hive);

        // Première clé manquante du chemin : c'est elle que l'annulation supprimera
        string? created = null;
        var parts = a.Key.Split('\\');
        for (int i = 1; i <= parts.Length; i++)
        {
            var prefix = string.Join('\\', parts.Take(i));
            using var k = root.OpenSubKey(prefix);
            if (k is null) { created = prefix; break; }
        }

        bool existed = false;
        string? kind = null, data = null;
        if (created is null)
        {
            using var existing = root.OpenSubKey(a.Key);
            var value = existing?.GetValue(a.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (existing is not null && value is not null)
            {
                existed = true;
                kind = existing.GetValueKind(a.Name).ToString();
                data = DebloatRules.EncodeValue(value);
            }
        }

        using (var key = root.CreateSubKey(a.Key, writable: true))
        {
            if (a.Kind == RegKind.DWord)
            {
                if (!DebloatRules.TryParseDWord(a.Data, out var dw)) throw new FormatException($"DWORD invalide : {a.Data}");
                key.SetValue(a.Name, dw, RegistryValueKind.DWord);
            }
            else key.SetValue(a.Name, a.Data, RegistryValueKind.String);
        }

        return new RegistryUndo
        {
            TweakId = tweakId, Hive = a.Hive, Key = a.Key, Name = a.Name,
            Existed = existed, OriginalKind = kind, OriginalData = data, CreatedKey = created,
        };
    }

    /// <summary>Remet la valeur d'origine, ou supprime ce que Medgeek a créé.</summary>
    public static void Restore(RegistryUndo u)
    {
        using var root = Base(u.Hive);
        if (u.Existed && u.OriginalKind is not null)
        {
            using var key = root.CreateSubKey(u.Key, writable: true);
            var kind = Enum.Parse<RegistryValueKind>(u.OriginalKind);
            key.SetValue(u.Name, DebloatRules.DecodeValue(u.OriginalKind, u.OriginalData ?? ""), kind);
            return;
        }

        using (var key = root.OpenSubKey(u.Key, writable: true))
            key?.DeleteValue(u.Name, throwOnMissingValue: false);

        // Clés créées par Medgeek : supprimées seulement si elles sont restées vides
        // (une autre valeur ajoutée depuis, par Windows ou une autre séance, est conservée)
        if (u.CreatedKey is null) return;
        var path = u.Key;
        while (path.Length >= u.CreatedKey.Length)
        {
            using (var k = root.OpenSubKey(path))
            {
                if (k is null) { /* déjà absente */ }
                else if (k.ValueCount > 0 || k.SubKeyCount > 0) return;
            }
            root.DeleteSubKey(path, throwOnMissingSubKey: false);
            var cut = path.LastIndexOf('\\');
            if (cut < 0 || path.Equals(u.CreatedKey, StringComparison.OrdinalIgnoreCase)) break;
            path = path[..cut];
        }
    }
}
