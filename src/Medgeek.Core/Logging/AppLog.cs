namespace Medgeek.Core.Logging;

/// <summary>
/// Journal technique de l'application (pas le journal d'intervention client).
/// Écrit dans un fichier texte, une ligne par événement. Ne lève jamais d'exception.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _path;

    /// <summary>Fichier de destination. Tant qu'il n'est pas défini, rien n'est écrit.</summary>
    public static void Initialize(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _path = path;
        }
        catch { _path = null; }
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("WARN", message, ex);
    public static void Error(string message, Exception? ex = null) => Write("ERREUR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        var path = _path;
        if (path is null) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        if (ex is not null) line += Environment.NewLine + "    " + ex.ToString().Replace(Environment.NewLine, Environment.NewLine + "    ");
        try
        {
            lock (Gate) File.AppendAllText(path, line + Environment.NewLine);
        }
        catch { /* le journal ne doit jamais faire planter l'appli */ }
    }
}
