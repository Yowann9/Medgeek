using Medgeek.Core.Maintenance;

using System.Text.Json;

namespace Medgeek.Core.Debloat;

/// <summary>Profil de debloat : une liste de réglages à cocher d'un coup (façon Winhance).</summary>
public sealed class DebloatProfile
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> TweakIds { get; set; } = [];
    /// <summary>Profil fourni par Medgeek (non modifiable, non supprimable).</summary>
    public bool BuiltIn { get; set; }
}

/// <summary>Profils intégrés + profils personnels enregistrés sur la clé (data\profils-debloat).</summary>
public sealed class DebloatProfileStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public DebloatProfileStore(string directory) => Directory = directory;

    public string Directory { get; }

    /// <summary>Profils prêts à l'emploi, calculés depuis le catalogue.</summary>
    public static IReadOnlyList<DebloatProfile> BuiltIns(IReadOnlyList<TweakDefinition> catalog)
    {
        static bool Safe(TweakDefinition t) => t.Risk == RiskLevel.Faible && t.Warning is null;
        return
        [
            new()
            {
                Name = "Recommandé", BuiltIn = true,
                Description = "Le réglage conseillé pour tout PC de particulier.",
                TweakIds = catalog.Where(t => t.Recommended).Select(t => t.Id).ToList(),
            },
            new()
            {
                Name = "Minimal", BuiltIn = true,
                Description = "Uniquement publicités, suggestions et applis promotionnelles : rien qui change les habitudes du client.",
                TweakIds = catalog.Where(t => t.Recommended && Safe(t)
                        && (t.Id.StartsWith("app.promos") || t.Id is "priv.adid" or "priv.suggestions" or "priv.tailored" or "priv.lockscreen" or "priv.edge" or "wu.noreboot"))
                    .Select(t => t.Id).ToList(),
            },
            new()
            {
                Name = "Confidentialité maximale", BuiltIn = true,
                Description = "Recommandé + tous les réglages de confidentialité.",
                TweakIds = catalog.Where(t => t.Recommended || t.Category == DebloatCategory.Confidentialite).Select(t => t.Id).ToList(),
            },
            new()
            {
                Name = "Joueur", BuiltIn = true,
                Description = "Recommandé + réglages pour le jeu (souris brute, planification GPU, pas d'enregistrement en fond). Garde les services Xbox.",
                TweakIds = catalog.Where(t => t.Recommended || t.Id is "ui.mouseaccel" or "perf.gpusched" or "perf.gamedvr" or "perf.throttling" or "wu.nodrivers")
                    .Where(t => t.Id != "perf.xbox").Select(t => t.Id).ToList(),
            },
        ];
    }

    public IReadOnlyList<DebloatProfile> LoadCustom()
    {
        var list = new List<DebloatProfile>();
        if (!System.IO.Directory.Exists(Directory)) return list;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var p = JsonSerializer.Deserialize<DebloatProfile>(File.ReadAllText(file));
                if (p is null || string.IsNullOrWhiteSpace(p.Name)) continue;
                p.BuiltIn = false;
                list.Add(p);
            }
            catch { /* fichier abîmé : ignoré */ }
        }
        return list;
    }

    public string Save(DebloatProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Name)) throw new ArgumentException("Nom de profil vide.");
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathFor(profile.Name);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(profile, Json));
        File.Move(tmp, path, true);
        return path;
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public string PathFor(string name) => Path.Combine(Directory, SafeFileName(name) + ".json");

    /// <summary>Nom de fichier sûr : lettres, chiffres, espaces, - et _.</summary>
    public static string SafeFileName(string name)
    {
        var chars = name.Trim().Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '_').ToArray();
        var s = new string(chars).Trim();
        return s.Length == 0 ? "profil" : s.Length > 60 ? s[..60] : s;
    }
}
