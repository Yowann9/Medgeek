using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;
using Medgeek.Core.Processes;
using Microsoft.Win32;

namespace Medgeek.Debloat;

/// <summary>État d'origine de l'alimentation, enregistré avant la première modification.</summary>
public sealed class PowerOrigin
{
    public DateTime Date { get; set; } = DateTime.Now;
    public Guid ActivePlan { get; set; }
    public bool? Hibernate { get; set; }
    /// <summary>Modes créés par Medgeek (supprimés lors du retour à l'origine).</summary>
    public List<Guid> Created { get; set; } = [];
}

/// <summary>Modes d'alimentation et veille prolongée (façon Winhance), avec retour à l'état d'origine.</summary>
public sealed class PowerService
{
    private const string Schemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
    private const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";
    private static readonly string PowerCfg = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public PowerService(string backupDirectory) => OriginFile = Path.Combine(backupDirectory, "origine.json");

    public string OriginFile { get; }

    public PowerOrigin? Origin
    {
        get
        {
            try { return File.Exists(OriginFile) ? JsonSerializer.Deserialize<PowerOrigin>(File.ReadAllText(OriginFile)) : null; }
            catch (Exception ex) { AppLog.Warn("Alimentation : lecture de l'état d'origine", ex); return null; }
        }
    }

    /// <summary>Liste les modes depuis le registre (noms dans la langue de Windows, sans souci d'encodage).</summary>
    public IReadOnlyList<PowerPlan> List()
    {
        var list = new List<PowerPlan>();
        using var key = Registry.LocalMachine.OpenSubKey(Schemes);
        if (key is null) return list;
        var active = key.GetValue("ActivePowerScheme") as string;
        foreach (var sub in key.GetSubKeyNames())
        {
            if (!Guid.TryParse(sub, out var id) || PowerPlans.Overlays.Contains(id)) continue;
            using var k = key.OpenSubKey(sub);
            var name = ResolveName(k?.GetValue("FriendlyName") as string) ?? id.ToString();
            list.Add(new PowerPlan(id, name, string.Equals(active, sub, StringComparison.OrdinalIgnoreCase)));
        }
        if (list.Count == 0)
        {
            // Repli : sortie de powercfg.
            var r = ProcessRunner.Run(PowerCfg, "/list", Timeout);
            list.AddRange(PowerPlans.ParseList(r.Output));
        }
        return list.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Veille prolongée activée ? (null si inconnu)</summary>
    public bool? HibernateEnabled()
    {
        using var key = Registry.LocalMachine.OpenSubKey(PowerKey);
        var v = key?.GetValue("HibernateEnabled") ?? key?.GetValue("HibernateEnabledDefault");
        return v is int i ? i != 0 : null;
    }

    public async Task SetActiveAsync(Guid plan, CancellationToken ct)
    {
        SaveOriginOnce();
        await Run($"/setactive {plan}", ct);
    }

    /// <summary>Ajoute (ou réactive) un mode Windows masqué : Performances optimales ou Hautes performances.</summary>
    public async Task<Guid> AddAndActivateAsync(Guid template, string name, CancellationToken ct)
    {
        SaveOriginOnce();
        var existing = List().FirstOrDefault(p => p.Id == template || p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (existing is not null)
        {
            try
            {
                await Run($"/setactive {existing.Id}", ct);
                return existing.Id;
            }
            catch (InvalidOperationException) when (existing.Id == template)
            {
                // Modèle masqué non activable directement : on en crée une copie.
            }
        }
        var r = await Run($"-duplicatescheme {template}", ct);
        var id = PowerPlans.ParseDuplicated(r.Output) ?? throw new InvalidOperationException("Windows n'a pas créé le mode d'alimentation.");
        await Run($"/changename {id} \"{name}\"", ct);
        await Run($"/setactive {id}", ct);
        var origin = Origin ?? new PowerOrigin();
        if (!origin.Created.Contains(id)) origin.Created.Add(id);
        SaveOrigin(origin);
        return id;
    }

    public async Task SetHibernateAsync(bool enabled, CancellationToken ct)
    {
        SaveOriginOnce();
        await Run(enabled ? "/hibernate on" : "/hibernate off", ct);
    }

    /// <summary>Remet le mode et la veille prolongée d'origine, supprime les modes créés par Medgeek.</summary>
    public async Task<List<string>> RestoreOriginAsync(CancellationToken ct)
    {
        var errors = new List<string>();
        var origin = Origin;
        if (origin is null) return errors;
        try { await Run($"/setactive {origin.ActivePlan}", ct); }
        catch (Exception ex) { errors.Add("mode d'origine : " + ex.Message); }
        if (origin.Hibernate is bool h)
        {
            try { await Run(h ? "/hibernate on" : "/hibernate off", ct); }
            catch (Exception ex) { errors.Add("veille prolongée : " + ex.Message); }
        }
        foreach (var id in origin.Created.Where(id => id != origin.ActivePlan))
        {
            try { await Run($"/delete {id}", ct); }
            catch (Exception ex) { errors.Add($"suppression du mode {id} : " + ex.Message); }
        }
        if (errors.Count == 0)
        {
            try { File.Move(OriginFile, OriginFile + $".retabli-{DateTime.Now:yyyyMMdd-HHmmss}", true); }
            catch (Exception ex) { AppLog.Warn("Alimentation : archivage de l'état d'origine", ex); }
        }
        return errors;
    }

    private void SaveOriginOnce()
    {
        if (File.Exists(OriginFile)) return;
        var active = List().FirstOrDefault(p => p.Active)?.Id ?? PowerPlans.Balanced;
        SaveOrigin(new PowerOrigin { ActivePlan = active, Hibernate = HibernateEnabled() });
    }

    private void SaveOrigin(PowerOrigin origin)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OriginFile)!);
        var tmp = OriginFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(origin, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, OriginFile, true);
    }

    private static async Task<ProcessRunner.Result> Run(string args, CancellationToken ct)
    {
        var r = await ProcessRunner.RunAsync(PowerCfg, args, ct, Timeout);
        if (r.ExitCode != 0)
            throw new InvalidOperationException($"powercfg {args.Split(' ')[0]} : {ProcessRunner.CleanError(r.Error + r.Output)}");
        return r;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);

    /// <summary>Les modes de Windows ont un nom « @%SystemRoot%\system32\powrprof.dll,-12,Utilisation normale ».</summary>
    private static string? ResolveName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!raw.StartsWith('@')) return raw;
        var sb = new StringBuilder(512);
        var indirect = raw;
        // Le dernier élément après la 2e virgule est un nom de secours, pas accepté par SHLoadIndirectString.
        var parts = raw.Split(',');
        if (parts.Length >= 3) indirect = parts[0] + "," + parts[1];
        if (SHLoadIndirectString(Environment.ExpandEnvironmentVariables(indirect), sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
            return sb.ToString();
        return parts.Length >= 3 ? string.Join(",", parts.Skip(2)) : raw;
    }
}
