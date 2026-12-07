using System.Text.Json;
using System.Text.Json.Serialization;
using Medgeek.Core.Logging;

namespace Medgeek.Core.Debloat;

/// <summary>
/// Fichiers d'annulation du debloat : un dossier par séance, sur le PC du client
/// (C:\ProgramData\Medgeek\Backups\Debloat\&lt;séance&gt;\annulation.json), pour pouvoir
/// tout rétablir même après le retrait de la clé.
/// </summary>
public sealed class UndoStore
{
    public const string FileName = "annulation.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public UndoStore(string directory) => Root = directory;

    /// <summary>Dossier racine des séances.</summary>
    public string Root { get; }

    public string PathOf(UndoSession session) => Path.Combine(Root, session.Id, FileName);

    /// <summary>Écriture atomique (fichier temporaire puis remplacement) : appelée après CHAQUE modification.</summary>
    public void Save(UndoSession session)
    {
        var path = PathOf(session);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(session));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Toutes les séances, la plus récente en premier. Les fichiers illisibles sont ignorés.</summary>
    public List<UndoSession> LoadAll()
    {
        var result = new List<UndoSession>();
        if (!Directory.Exists(Root)) return result;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var file = Path.Combine(dir, FileName);
            if (!File.Exists(file)) continue;
            try
            {
                if (Deserialize(File.ReadAllText(file)) is { } s) result.Add(s);
            }
            catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
            {
                AppLog.Warn($"Fichier d'annulation illisible : {file}", ex);
            }
        }
        return result.OrderByDescending(s => s.Date).ToList();
    }

    public static string Serialize(UndoSession session) => JsonSerializer.Serialize(session, Options);

    public static UndoSession? Deserialize(string json) => JsonSerializer.Deserialize<UndoSession>(json, Options);
}
