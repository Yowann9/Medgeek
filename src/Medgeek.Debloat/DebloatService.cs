using System.Diagnostics;
using Medgeek.Core.Debloat;
using Medgeek.Core.Logging;

namespace Medgeek.Debloat;

/// <summary>Résultat d'une application de réglages.</summary>
public sealed record ApplyResult(UndoSession Session, int Changes, IReadOnlyList<string> Errors);

/// <summary>Résultat d'une annulation.</summary>
public sealed record RestoreResult(int Restored, IReadOnlyList<string> Errors);

/// <summary>
/// Moteur du debloat : analyse (lecture seule), application avec enregistrement de l'état
/// d'origine AVANT chaque modification suivante, annulation complète d'une séance.
/// </summary>
public sealed class DebloatService
{
    private readonly UndoStore _store;
    private readonly Func<string, CancellationToken, Task<bool>>? _storeInstaller;
    private List<AppxPackageInfo>? _apps;

    /// <param name="undoDirectory">Dossier des séances (sur le PC du client).</param>
    /// <param name="storeInstaller">Réinstallation depuis le Microsoft Store (winget), en secours de l'annulation.</param>
    public DebloatService(string undoDirectory, Func<string, CancellationToken, Task<bool>>? storeInstaller = null)
    {
        _store = new UndoStore(undoDirectory);
        _storeInstaller = storeInstaller;
    }

    public static int WindowsBuild => Environment.OSVersion.Version.Build;

    /// <summary>Réglages qui concernent cette version de Windows.</summary>
    public IReadOnlyList<TweakDefinition> Catalog { get; } =
        DebloatCatalog.Default().Where(t => DebloatRules.AppliesTo(t, WindowsBuild)).ToList();

    public List<UndoSession> Sessions() => _store.LoadAll();

    public string UndoDirectory => _store.Root;

    // =====================================================================================
    // Analyse (lecture seule)
    // =====================================================================================

    public async Task<Dictionary<string, TweakState>> ScanAsync(IEnumerable<TweakDefinition> tweaks, CancellationToken ct)
    {
        var list = tweaks.ToList();
        if (list.Any(t => t.Actions.OfType<AppxRemoveAction>().Any()))
        {
            try { _apps = await AppxTweaks.ListAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLog.Warn("Liste des applications du Store", ex);
                _apps = null;
            }
        }

        return await Task.Run(() =>
        {
            var result = new Dictionary<string, TweakState>();
            foreach (var t in list)
            {
                ct.ThrowIfCancellationRequested();
                try { result[t.Id] = DebloatRules.Combine(t.Actions.Select(StateOf)); }
                catch (Exception ex)
                {
                    AppLog.Warn($"Analyse du réglage {t.Id}", ex);
                    result[t.Id] = TweakState.Inconnu;
                }
            }
            return result;
        }, ct);
    }

    /// <summary>Vrai = déjà en place, faux = à faire, null = sans objet sur ce PC.</summary>
    private bool? StateOf(TweakAction action) => action switch
    {
        RegistryValueAction r => (bool?)RegistryTweaks.IsApplied(r),
        ServiceStartAction s => ServiceTweaks.IsApplied(s),
        ScheduledTaskAction t => TaskTweaks.IsApplied(t),
        // Application : à retirer si présente, sinon rien à faire
        AppxRemoveAction a => _apps is null ? null : AppxTweaks.Matches(a, _apps).Count > 0 ? (bool?)false : null,
        _ => null,
    };

    /// <summary>Applications installées qui seraient retirées par ce réglage (pour l'affichage).</summary>
    public IReadOnlyList<string> AppsFor(TweakDefinition tweak) =>
        _apps is null
            ? []
            : tweak.Actions.OfType<AppxRemoveAction>().SelectMany(a => AppxTweaks.Matches(a, _apps)).Select(p => p.Name).Distinct().ToList();

    // =====================================================================================
    // Application
    // =====================================================================================

    public async Task<ApplyResult> ApplyAsync(IReadOnlyList<TweakDefinition> tweaks, IProgress<string>? progress, CancellationToken ct)
    {
        var now = DateTime.Now;
        var session = new UndoSession
        {
            Id = DebloatRules.SessionId(now), Date = now,
            Machine = Environment.MachineName, User = Environment.UserName,
        };
        var errors = new List<string>();
        int changes = 0;

        // Liste fraîche des applications : l'analyse a pu être faite il y a longtemps
        if (tweaks.Any(t => t.Actions.OfType<AppxRemoveAction>().Any()))
        {
            try { _apps = await AppxTweaks.ListAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add(ex.Message); _apps = []; }
        }

        foreach (var tweak in tweaks)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(tweak.Title);
            int before = session.Entries.Count;

            foreach (var action in tweak.Actions)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var undos = await ApplyActionAsync(tweak, action, ct);
                    foreach (var u in undos)
                    {
                        session.Entries.Add(u);
                        changes++;
                        _store.Save(session); // enregistré tout de suite : rien n'est perdu si le PC plante
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    var msg = $"{tweak.Title} : " + (ex is UnauthorizedAccessException or System.Security.SecurityException
                        ? "accès refusé par Windows (élément verrouillé sur ce PC)"
                        : ex.Message);
                    errors.Add(msg);
                    AppLog.Warn($"Debloat — {action.Describe()}", ex);
                }
            }

            if (session.Entries.Count > before)
            {
                session.Tweaks.Add(tweak.Title);
                _store.Save(session);
            }
        }

        AppLog.Info($"Debloat : {changes} modification(s), {errors.Count} erreur(s), séance {session.Id}.");
        return new ApplyResult(session, changes, errors);
    }

    private async Task<List<UndoEntry>> ApplyActionAsync(TweakDefinition tweak, TweakAction action, CancellationToken ct)
    {
        switch (action)
        {
            case RegistryValueAction r:
                if (RegistryTweaks.IsApplied(r)) return [];
                return [await Task.Run(() => RegistryTweaks.Apply(r, tweak.Id), ct)];

            case ServiceStartAction s:
                if (ServiceTweaks.IsApplied(s) != false) return []; // déjà fait ou service absent
                return [await Task.Run(() => ServiceTweaks.Apply(s, tweak.Id), ct)];

            case ScheduledTaskAction t:
                if (await Task.Run(() => TaskTweaks.IsApplied(t), ct) != false) return [];
                return [await Task.Run(() => TaskTweaks.Apply(t, tweak.Id), ct)];

            case AppxRemoveAction a:
                var result = new List<UndoEntry>();
                foreach (var package in AppxTweaks.Matches(a, _apps ?? []))
                {
                    result.Add(await AppxTweaks.RemoveAsync(a, package, tweak.Id, ct));
                    AppLog.Info($"Application retirée : {package.FullName}");
                }
                return result;

            default:
                return [];
        }
    }

    // =====================================================================================
    // Annulation
    // =====================================================================================

    /// <summary>Rétablit tout ce que la séance a modifié, dans l'ordre inverse.</summary>
    public async Task<RestoreResult> RestoreAsync(UndoSession session, IProgress<string>? progress, CancellationToken ct)
    {
        var errors = new List<string>();
        int restored = 0;

        for (int i = session.Entries.Count - 1; i >= 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var entry = session.Entries[i];
            if (entry.Restored) continue;
            progress?.Report(entry.Describe());
            try
            {
                await RestoreEntryAsync(entry, ct);
                entry.Restored = true;
                restored++;
                _store.Save(session);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors.Add($"{entry.Describe()} : {ex.Message}");
                AppLog.Warn($"Annulation debloat — {entry.Describe()}", ex);
            }
        }

        AppLog.Info($"Annulation de la séance {session.Id} : {restored} élément(s) rétabli(s), {errors.Count} erreur(s).");
        return new RestoreResult(restored, errors);
    }

    private async Task RestoreEntryAsync(UndoEntry entry, CancellationToken ct)
    {
        switch (entry)
        {
            case RegistryUndo r: await Task.Run(() => RegistryTweaks.Restore(r), ct); break;
            case ServiceUndo s: await Task.Run(() => ServiceTweaks.Restore(s), ct); break;
            case TaskUndo t: await Task.Run(() => TaskTweaks.Restore(t), ct); break;
            case AppxUndo a:
                if (await AppxTweaks.IsInstalledAsync(a.PackageName, ct)) return; // déjà réinstallée
                if (await AppxTweaks.ReRegisterAsync(a, ct)) return;
                if (a.StoreId is not null && _storeInstaller is not null && await _storeInstaller(a.StoreId, ct)) return;
                throw new InvalidOperationException(
                    $"réinstallation automatique impossible : la réinstaller depuis le Microsoft Store (« {a.DisplayName} »).");
        }
    }

    /// <summary>
    /// Relance l'Explorateur pour appliquer les réglages d'interface. On le ferme seulement :
    /// Windows le relance tout seul avec les droits de l'utilisateur (pas ceux de Medgeek).
    /// </summary>
    public static async Task RestartExplorerAsync()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { p.Kill(); } catch (Exception ex) { AppLog.Warn("Fermeture de l'Explorateur", ex); }
            finally { p.Dispose(); }
        }
        // Filet de sécurité : si Windows ne l'a pas relancé, on le relance nous-mêmes
        await Task.Delay(4000);
        if (Process.GetProcessesByName("explorer").Length == 0)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Warn("Relance de l'Explorateur", ex); }
        }
    }
}
